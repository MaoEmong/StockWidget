using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using StockWidget.Core;
using Brush = System.Windows.Media.Brush;
using Binding = System.Windows.Data.Binding;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Control = System.Windows.Controls.Control;
using ListBox = System.Windows.Controls.ListBox;

namespace StockWidget;

internal sealed class HoldingReview(Holding holding, Stock? existing) : INotifyPropertyChanged
{
    private bool selected;
    private bool replace;
    private ReferenceRate? rate;
    public Holding Holding { get; } = holding;
    public Stock? Existing { get; } = existing;
    public decimal? OriginalAverage { get; } = existing?.Average;
    public AlertThresholds? OriginalThresholds { get; } = existing?.Thresholds;
    public string Title => $"{Holding.Name} ({Holding.Market} {Holding.Symbol})";
    public bool New => Existing is null;
    public bool Conflict => !New && OriginalAverage.HasValue && Holding.Average.HasValue && OriginalAverage != Holding.Average;
    public bool Actionable => New || Holding.Average.HasValue && OriginalAverage != Holding.Average;
    public Visibility ConflictVisibility => Conflict ? Visibility.Visible : Visibility.Collapsed;
    public bool Selected { get => selected; set { if (!value) Replace = false; Change(ref selected, value); } }
    public bool Replace { get => replace; set => Change(ref replace, value); }
    public string Details
    {
        get
        {
            var state = New ? "신규" : Conflict ? "평단 다름" : OriginalAverage is null && Holding.Average.HasValue ? "기존 · 평단 채우기" : "기존 · 변경 없음";
            var current = New ? "" : $" · 현재 평단 {Money(OriginalAverage)} · 알림 상승 {Threshold(OriginalThresholds?.RisePercent)} / 하락 {Threshold(OriginalThresholds?.FallPercent)}";
            return $"{state} · 수량 {Price(Holding.Quantity)} · 보유 평단 {Money(Holding.Average)}{current}";
        }
    }

    public string AlertImpact
    {
        get
        {
            if (!Conflict || OriginalAverage is not { } before || Holding.Average is not { } after) return "";
            var changes = new List<string>();
            if (OriginalThresholds?.RisePercent is > 0 and var rise)
                changes.Add($"상승 기준 {Boundary(before, rise, AlertDirection.Up)} → {Boundary(after, rise, AlertDirection.Up)}");
            if (OriginalThresholds?.FallPercent is > 0 and var fall)
                changes.Add($"하락 기준 {Boundary(before, fall, AlertDirection.Down)} → {Boundary(after, fall, AlertDirection.Down)}");
            return changes.Count > 0 ? string.Join(" · ", changes) : "설정된 평단 알림이 없습니다.";
        }
    }

    internal void SetReferenceRate(ReferenceRate? value)
    {
        if (Holding.Currency != "USD" || rate == value) return;
        rate = value;
        PropertyChanged?.Invoke(this, new(nameof(Details)));
        PropertyChanged?.Invoke(this, new(nameof(AlertImpact)));
    }

    private string Money(decimal? value) => MoneyDisplay.Both(value, Holding.Currency, rate);
    private string Boundary(decimal average, decimal percent, AlertDirection direction) =>
        PriceAlert.Boundary(average, percent, direction) is { } price ? Money(price) : "도달 불가";

    private static string Price(decimal? value) => value?.ToString("#,##0.############################") ?? "—";
    private static string Threshold(decimal? value) => value is > 0 ? $"{value}%" : "꺼짐";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Change(ref bool field, bool value, [CallerMemberName] string? property = null)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new(property));
    }
}

internal sealed class HoldingsWindow : WidgetPopup
{
    private readonly HoldingsClient client;
    private readonly HoldingsSession session;
    private readonly Func<HoldingsSession, bool> isCurrent;
    private readonly Func<IReadOnlyList<Stock>> stocks;
    private readonly Func<HoldingsSession, IReadOnlyList<HoldingReview>, string?> applySelection;
    private readonly ComboBox accounts = new() { MinWidth = 230, DisplayMemberPath = nameof(HoldingsAccount.Label), Margin = new Thickness(0, 0, 8, 4) };
    private readonly Button retry = new() { Content = "다시 조회", IsEnabled = false };
    private readonly Button apply = new() { Content = "선택 적용", IsEnabled = false };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 8) };
    private readonly TextBlock capacity = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
    private readonly TextBlock reference = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11, Visibility = Visibility.Collapsed };
    private readonly ListBox results = new();
    private readonly DispatcherTimer sessionTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private CancellationTokenSource? request;
    private HoldingsAccount? previewAccount;
    private IReadOnlyList<HoldingReview> review = [];
    private bool populateAccounts;
    private bool invalid;
    private ReferenceRate? rate;

    internal bool HasUsdPreview => review.Any(row => row.Holding.Currency == "USD");

    public HoldingsWindow(Brush background, HoldingsClient client, HoldingsSession session,
        Func<HoldingsSession, bool> isCurrent, Func<IReadOnlyList<Stock>> stocks,
        Func<HoldingsSession, IReadOnlyList<HoldingReview>, string?> applySelection)
        : base("보유 종목 가져오기", 730, 535, background)
    {
        this.client = client;
        this.session = session;
        this.isCurrent = isCurrent;
        this.stocks = stocks;
        this.applySelection = applySelection;
        var root = new DockPanel();
        var header = new StackPanel();
        header.Children.Add(Describe(new TextBlock { Text = "토스 계좌 선택 · 관심종목에 넣을 항목만 체크하세요.", Margin = new Thickness(0, 0, 0, 6) }, "HoldingsPrompt"));
        var accountRow = new WrapPanel();
        AutomationProperties.SetName(accounts, "조회할 토스 계좌");
        accountRow.Children.Add(Describe(accounts, "HoldingsAccounts"));
        accountRow.Children.Add(Describe(retry, "HoldingsRetry"));
        header.Children.Add(accountRow);
        header.Children.Add(Describe(capacity, "HoldingsCapacity"));
        header.Children.Add(Describe(status, "HoldingsStatus"));
        header.Children.Add(Describe(reference, "HoldingsReferenceRate"));
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var actions = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
        var cancel = new Button { Content = "닫기" };
        cancel.Click += (_, _) => Close();
        actions.Children.Add(Describe(apply, "HoldingsApply"));
        actions.Children.Add(Describe(cancel, "HoldingsCancel"));
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);

        results.Background = System.Windows.Media.Brushes.Transparent;
        results.SetResourceReference(ForegroundProperty, "PrimaryText");
        results.SetResourceReference(BorderBrushProperty, "OutlineBrush");
        ScrollViewer.SetHorizontalScrollBarVisibility(results, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetVirtualizationMode(results, VirtualizationMode.Recycling);
        results.ItemTemplate = RowTemplate();
        root.Children.Add(Describe(results, "HoldingsRows"));
        SetBody(root);

        accounts.SelectionChanged += async (_, _) =>
        {
            if (!populateAccounts && accounts.SelectedItem is HoldingsAccount selected) await LoadHoldings(selected);
        };
        retry.Click += async (_, _) =>
        {
            if (accounts.SelectedItem is HoldingsAccount selected) await LoadHoldings(selected);
            else await LoadAccounts();
        };
        apply.Click += (_, _) => Apply();
        sessionTimer.Tick += (_, _) => CheckConnection();
        Loaded += async (_, _) => { sessionTimer.Start(); await LoadAccounts(); };
        Closed += (_, _) => { invalid = true; sessionTimer.Stop(); CancelRequest(); ClearReview(); accounts.ItemsSource = null; };
        UpdateCapacity();
    }

    internal void SetReferenceRate(ReferenceRate? value, string description)
    {
        rate = value;
        if (reference.Text != description) reference.Text = description;
        reference.Visibility = HasUsdPreview ? Visibility.Visible : Visibility.Collapsed;
        foreach (var row in review) row.SetReferenceRate(value);
    }

    private static T Describe<T>(T element, string id) where T : FrameworkElement
    {
        AutomationProperties.SetAutomationId(element, id);
        return element;
    }

    private static DataTemplate RowTemplate()
    {
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetResourceReference(Border.BorderBrushProperty, "OutlineBrush");
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 0.5));
        frame.SetValue(Border.PaddingProperty, new Thickness(8, 6, 8, 7));
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        frame.AppendChild(panel);
        var choose = new FrameworkElementFactory(typeof(CheckBox));
        choose.SetBinding(ContentControl.ContentProperty, new Binding(nameof(HoldingReview.Title)));
        choose.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(HoldingReview.Selected)) { Mode = BindingMode.TwoWay });
        choose.SetBinding(IsEnabledProperty, new Binding(nameof(HoldingReview.Actionable)));
        choose.SetResourceReference(Control.ForegroundProperty, "PrimaryText");
        choose.SetValue(AutomationProperties.AutomationIdProperty, "HoldingSelect");
        panel.AppendChild(choose);
        var details = new FrameworkElementFactory(typeof(TextBlock));
        details.SetBinding(TextBlock.TextProperty, new Binding(nameof(HoldingReview.Details)));
        details.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        details.SetValue(TextBlock.MarginProperty, new Thickness(20, 3, 0, 3));
        panel.AppendChild(details);
        var replace = new FrameworkElementFactory(typeof(CheckBox));
        replace.SetValue(ContentControl.ContentProperty, "이 종목 평단을 교체합니다 (알림 기준 가격도 변경)");
        replace.SetBinding(VisibilityProperty, new Binding(nameof(HoldingReview.ConflictVisibility)));
        replace.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(HoldingReview.Replace)) { Mode = BindingMode.TwoWay });
        replace.SetBinding(IsEnabledProperty, new Binding(nameof(HoldingReview.Selected)));
        replace.SetValue(CheckBox.MarginProperty, new Thickness(20, 3, 0, 0));
        replace.SetResourceReference(Control.ForegroundProperty, "PrimaryText");
        replace.SetValue(AutomationProperties.AutomationIdProperty, "HoldingReplace");
        panel.AppendChild(replace);
        var impact = new FrameworkElementFactory(typeof(TextBlock));
        impact.SetBinding(TextBlock.TextProperty, new Binding(nameof(HoldingReview.AlertImpact)));
        impact.SetBinding(VisibilityProperty, new Binding(nameof(HoldingReview.ConflictVisibility)));
        impact.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        impact.SetValue(TextBlock.MarginProperty, new Thickness(40, 3, 0, 0));
        panel.AppendChild(impact);
        return new DataTemplate { VisualTree = frame };
    }

    public void CheckConnection()
    {
        if (invalid || isCurrent(session)) return;
        invalid = true;
        sessionTimer.Stop();
        CancelRequest();
        ClearReview();
        accounts.ItemsSource = null;
        accounts.IsEnabled = retry.IsEnabled = false;
        status.Text = "연결이 바뀌거나 만료됐습니다. 연결을 확인한 뒤 이 창을 다시 여세요.";
    }

    public bool IsFor(HoldingsSession current) => !invalid && current.Generation == session.Generation &&
        current.Token == session.Token && current.Expires == session.Expires;

    private void CancelRequest()
    {
        var pending = request;
        request = null;
        pending?.Cancel();
    }

    private void ClearReview()
    {
        previewAccount = null;
        results.ItemsSource = null;
        review = [];
        UpdateCapacity();
    }

    private void UpdateCapacity()
    {
        var slots = Math.Max(0, MainWindow.MaximumWatchlist - stocks().Count);
        var added = review.Count(row => row.Selected && row.New);
        var over = added > slots ? " · 한도 초과. 선택을 줄이세요." : "";
        capacity.Text = $"신규 종목 {added}개 선택 · 남은 자리 {slots}개 / 최대 {MainWindow.MaximumWatchlist}개{over}";
        apply.IsEnabled = !invalid && previewAccount is not null && review.Any(row => row.Selected && row.Actionable && (!row.Conflict || row.Replace));
    }

    private async Task LoadAccounts()
    {
        await Load<HoldingsAccount>("계좌를 불러오는 중…", token => client.Accounts(session, token), result =>
        {
            populateAccounts = true;
            accounts.ItemsSource = result.Items;
            accounts.SelectedItem = result.Items.Count == 1 ? result.Items[0] : null;
            populateAccounts = false;
            status.Text = result.Items.Count == 0 ? "가져올 수 있는 종합매매 계좌가 없습니다." : "조회할 계좌를 선택하세요.";
        });
        if (!invalid && accounts.SelectedItem is HoldingsAccount selected && accounts.Items.Count == 1) await LoadHoldings(selected);
    }

    private Task LoadHoldings(HoldingsAccount account) => Load<Holding>("선택한 계좌의 보유 종목을 불러오는 중…",
        token => client.Holdings(session, account, token), result =>
        {
            if (!ReferenceEquals(accounts.SelectedItem, account)) return;
            var current = stocks().ToLookup(stock => (stock.Market, stock.Symbol.ToUpperInvariant()));
            review = result.Items.Select(holding => new HoldingReview(holding, current[(holding.Market, holding.Symbol)].FirstOrDefault())).ToArray();
            SetReferenceRate(rate, reference.Text);
            foreach (var row in review) row.PropertyChanged += (_, _) => UpdateCapacity();
            previewAccount = account;
            results.ItemsSource = review;
            status.Text = result.Items.Count == 0 ? "가져올 수 있는 보유 주식이 없습니다." : "기존 종목·순서·알림은 유지됩니다. 충돌하는 평단은 교체 항목을 따로 선택하세요.";
            if (result.Skipped > 0) status.Text += $" 중복되거나 검증에 실패한 항목 {result.Skipped}개를 제외했습니다.";
            UpdateCapacity();
        });

    private async Task Load<T>(string loading, Func<CancellationToken, Task<HoldingsResult<T>>> fetch, Action<HoldingsResult<T>> show)
    {
        CheckConnection();
        if (invalid) return;
        CancelRequest();
        ClearReview();
        var current = new CancellationTokenSource();
        request = current;
        retry.IsEnabled = false;
        status.Text = loading;
        try
        {
            var result = await fetch(current.Token);
            CheckConnection();
            if (!ReferenceEquals(request, current)) return;
            if (result.Error is { } error) status.Text = error;
            else show(result);
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(request, current)) { request = null; retry.IsEnabled = true; }
            current.Dispose();
        }
    }

    private void Apply()
    {
        CheckConnection();
        if (invalid || request is not null || previewAccount is null || !ReferenceEquals(accounts.SelectedItem, previewAccount)) return;
        var chosen = review.Where(row => row.Selected && row.Actionable && (!row.Conflict || row.Replace)).ToArray();
        if (chosen.Length == 0) return;
        if (applySelection(session, chosen) is { } error)
        {
            status.Text = error;
            UpdateCapacity();
            return;
        }
        Close();
    }
}
