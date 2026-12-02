using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StockWidget.Core;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using Control = System.Windows.Controls.Control;

namespace StockWidget;

sealed class StockSearchWindow : WidgetPopup
{
    private readonly string directory;
    private readonly Func<TossClient?> currentClient;
    private readonly Func<string, string, string, string?> add;
    private readonly ComboBox market = new() { Width = 85, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBox query = new() { Width = 240, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button search = new() { Content = "검색", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button refresh = new() { Content = "목록 새로고침", Padding = new Thickness(10, 5, 10, 5) };
    private readonly Button choose = new() { Content = "선택 종목 추가", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly ListBox results = new() { DisplayMemberPath = nameof(CatalogItem.Display) };
    private readonly Button direct = new() { Content = "코드 직접 추가", Visibility = Visibility.Collapsed };
    private readonly StackPanel confirmation = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock confirmationText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
    private readonly Button confirm = new() { Content = "코드 확인 후 추가" };
    private readonly CancellationTokenSource closing = new();
    private string? unavailableMarket;
    private (string Market, string Code)? pending;

    public StockSearchWindow(string directory, string country, Func<TossClient?> client,
        Func<string, string, string, string?> add, System.Windows.Media.Brush background)
        : base("종목 검색", 650, 460, background)
    {
        this.directory = directory; currentClient = client; this.add = add;
        results.Background = System.Windows.Media.Brushes.Transparent;
        results.SetResourceReference(ForegroundProperty, "PrimaryText");
        results.SetResourceReference(BorderBrushProperty, "OutlineBrush");
        var rowStyle = new Style(typeof(ListBoxItem), System.Windows.Application.Current?.TryFindResource(typeof(ListBoxItem)) as Style);
        rowStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(7, 5, 7, 5)));
        results.ItemContainerStyle = rowStyle;
        System.Windows.Automation.AutomationProperties.SetAutomationId(market, "SearchMarket");
        System.Windows.Automation.AutomationProperties.SetAutomationId(query, "SearchQuery");
        System.Windows.Automation.AutomationProperties.SetAutomationId(results, "SearchResults");
        System.Windows.Automation.AutomationProperties.SetAutomationId(message, "SearchStatus");
        market.Items.Add("KR"); market.Items.Add("US"); market.SelectedItem = country;
        var root = new DockPanel(); var top = new StackPanel(); var row = new WrapPanel();
        row.Children.Add(market); row.Children.Add(query); row.Children.Add(search); row.Children.Add(refresh);
        top.Children.Add(row);
        top.Children.Add(new TextBlock { Text = "토스 종목명(한글) 또는 코드·티커의 일부를 입력하세요.", Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
        top.Children.Add(new TextBlock
        {
            Text = "첫 검색, 오래된 목록 갱신 또는 수동 새로고침 때는 토스에서 선택한 시장의 종목 목록을 받아오느라 시간이 걸릴 수 있습니다. 국내·미국 목록은 PC에 각각 저장해 다음 검색에 사용합니다.",
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });
        top.Children.Add(message);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        var actions = new StackPanel { Margin = new Thickness(0, 9, 0, 0) };
        var buttons = new WrapPanel();
        buttons.Children.Add(choose);
        buttons.Children.Add(direct);
        actions.Children.Add(buttons);
        var cancel = new Button { Content = "직접 추가 취소" };
        var confirmButtons = new WrapPanel();
        confirmButtons.Children.Add(confirm);
        confirmButtons.Children.Add(cancel);
        confirmation.Children.Add(confirmationText);
        confirmation.Children.Add(confirmButtons);
        actions.Children.Add(confirmation);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        root.Children.Add(results);
        SetBody(root);
        message.Text = "검색어를 입력하세요. 최초 목록 조회에는 토스 연결이 필요합니다.";
        search.Click += async (_, _) => await SearchAsync(false);
        refresh.Click += async (_, _) => await SearchAsync(true);
        query.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await SearchAsync(false); } };
        choose.Click += (_, _) => Choose();
        direct.Click += (_, _) => PrepareDirectAdd();
        confirm.Click += (_, _) => ConfirmDirectAdd();
        cancel.Click += (_, _) => { ClearConfirmation(); direct.Focus(); };
        results.MouseDoubleClick += (_, _) => Choose();
        results.SelectionChanged += (_, _) => choose.IsEnabled = results.SelectedItem is CatalogItem;
        choose.IsEnabled = false;
        market.SelectionChanged += (_, _) =>
        {
            SetUnavailable(null);
            results.ItemsSource = null;
            message.Text = "선택한 시장에서 이름이나 코드로 검색하세요.";
        };
        query.TextChanged += (_, _) =>
        {
            ClearConfirmation();
            results.ItemsSource = null;
            if (unavailableMarket is null) message.Text = "검색을 눌러 새 검색어를 확인하세요.";
        };
        Loaded += (_, _) => query.Focus();
        Closed += (_, _) => closing.Cancel();
    }
    private void Choose()
    {
        if (!choose.IsEnabled) return;
        if (results.SelectedItem is not CatalogItem item) { message.Text = "추가할 종목을 선택하세요."; return; }
        Submit(item.Country, item.Symbol, item.Name);
    }

    private void SetUnavailable(string? country)
    {
        unavailableMarket = country;
        direct.Visibility = country is null ? Visibility.Collapsed : Visibility.Visible;
        ClearConfirmation();
    }

    private void ClearConfirmation()
    {
        pending = null;
        confirmation.Visibility = Visibility.Collapsed;
    }

    private void PrepareDirectAdd()
    {
        if (unavailableMarket is not { } country || !Equals(market.SelectedItem, country)) return;
        var code = query.Text.Trim().ToUpperInvariant();
        if (!IsValidSymbol(country, code))
        {
            message.Text = country == "KR"
                ? "국내 코드는 숫자를 포함한 영문·숫자 6자리로 입력하세요."
                : "미국 티커는 영문으로 시작하고 영문·숫자와 구분 기호(. 또는 -)를 사용하세요.";
            return;
        }

        pending = (country, code);
        confirmationText.Text = $"{(country == "KR" ? "국내" : "미국")} ({country}) · {code}를 관심종목에 추가할까요? 종목 목록으로 이름을 확인할 수 없으니 시장과 코드를 확인하세요.";
        confirmation.Visibility = Visibility.Visible;
        confirm.Focus();
    }

    internal static bool IsValidSymbol(string country, string code) => country == "KR"
        ? Regex.IsMatch(code, @"\A[A-Z0-9]{6}\z") && code.Any(char.IsAsciiDigit)
        : country == "US" && code.Length <= 20 && Regex.IsMatch(code, @"\A[A-Z][A-Z0-9]*(?:[.-][A-Z0-9]+)*\z");

    private void ConfirmDirectAdd()
    {
        if (pending is not { } entry || unavailableMarket != entry.Market ||
            !Equals(market.SelectedItem, entry.Market) || !query.Text.Trim().Equals(entry.Code, StringComparison.OrdinalIgnoreCase)) return;
        Submit(entry.Market, entry.Code, "");
    }

    private void Submit(string country, string symbol, string name)
    {
        var error = add(country, symbol, name);
        if (error is null) { Close(); return; }
        message.Text = error;
        ClearConfirmation();
    }
    private CatalogSnapshot? ReadCache(string country)
    {
        try {
            var path = Path.Combine(directory, $"stock-catalog-{country}.json"); if (!File.Exists(path)) return null;
            var cached = JsonSerializer.Deserialize<CatalogSnapshot>(File.ReadAllText(path));
            return cached is not null && cached.Country == country && cached.Items is not null && cached.Exchanges is not null && StockCatalog.ExchangesFor(country).SequenceEqual(cached.Exchanges) ? cached : null;
        } catch (Exception) { return null; }
    }
    private void SaveCache(CatalogSnapshot catalog)
    {
        Directory.CreateDirectory(directory); var path = Path.Combine(directory, $"stock-catalog-{catalog.Country}.json"); var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(catalog)); File.Move(temp, path, true);
    }
    private async Task SearchAsync(bool force)
    {
        var country = (string)market.SelectedItem; var term = query.Text.Trim();
        SetUnavailable(null);
        results.ItemsSource = null;
        if (!force && term.Length == 0) { results.ItemsSource = null; message.Text = "종목명이나 코드를 입력하세요."; return; }
        search.IsEnabled = refresh.IsEnabled = choose.IsEnabled = market.IsEnabled = query.IsEnabled = false;
        try {
            var catalog = ReadCache(country); var stale = catalog is null || DateTimeOffset.UtcNow - catalog.FetchedAt >= TimeSpan.FromDays(1) || catalog.FetchedAt > DateTimeOffset.UtcNow.AddMinutes(5);
            string? warning = null;
            bool cacheSaved = true;
            if (force || stale) {
                var client = currentClient();
                if (client is null) warning = "토스 연결이 없어 목록을 갱신하지 못했습니다.";
                else {
                    message.Text = $"{(country == "KR" ? "국내" : "미국")} 거래소의 종목 목록을 불러오는 중입니다. 잠시 기다려 주세요…";
                    try { var updated = await client.GetCatalogAsync(country, closing.Token); catalog = updated; try { SaveCache(updated); } catch (Exception) { cacheSaved = false; warning = "목록을 불러왔지만 저장하지 못했습니다."; } }
                    catch (OperationCanceledException) { return; }
                    catch (Exception) { warning = "종목 목록 조회에 실패했습니다. 토스 연결과 허용 IP를 확인하세요."; }
                }
            }
            if (catalog is null) {
                message.Text = (warning ?? "목록이 없습니다.") + " 다시 연결하거나 정확한 코드를 입력해 직접 추가할 수 있습니다.";
                SetUnavailable(country);
                return;
            }
            var found = StockCatalog.Search(catalog.Items, term); results.ItemsSource = found;
            var age = !cacheSaved ? "이번에 받은 목록" : DateTimeOffset.UtcNow - catalog.FetchedAt >= TimeSpan.FromDays(1) ? "오래된 저장 목록" : "저장 목록";
            message.Text = $"{age} · {catalog.FetchedAt.ToLocalTime():yyyy-MM-dd HH:mm} · {string.Join(", ", catalog.Exchanges)} · {(term.Length == 0 ? "검색어를 입력하세요" : found.Length == 0 ? "검색 결과가 없습니다" : $"{found.Length}개 결과")}" + (warning is null ? "" : $"\n{warning}");
        } finally
        {
            search.IsEnabled = refresh.IsEnabled = market.IsEnabled = query.IsEnabled = true;
            choose.IsEnabled = results.SelectedItem is CatalogItem;
        }
    }
}
