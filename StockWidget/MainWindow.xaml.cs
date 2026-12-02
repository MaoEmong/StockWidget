using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using StockWidget.Core;
using Forms = System.Windows.Forms;
using Point = System.Windows.Point;
using Button = System.Windows.Controls.Button;

namespace StockWidget;
public partial class MainWindow : Window
{
    internal const int MaximumWatchlist = 50;
    internal delegate Task RunQuotes(TossClient client, Action<string> status, Action<QuoteUpdate> update, CancellationToken token);
    private readonly string directory = Environment.GetEnvironmentVariable("STOCK_WIDGET_DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StockWidget");
    private readonly ObservableCollection<Stock> list = new();
    private readonly DispatcherTimer demo = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer renderTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer rankingTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer opacitySaveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly FrameGate frameGate = new(System.Diagnostics.Stopwatch.Frequency);
    private readonly Forms.NotifyIcon notification = new() { Icon = System.Drawing.SystemIcons.Information, Visible = true, Text = "주식 위젯" };
    private readonly RunQuotes runQuotes;
    private readonly RankingFeed ranking;
    private readonly CandleClient candles;
    private readonly HoldingsClient holdings;
    private readonly ExchangeFeed? exchange;
    private readonly Dictionary<(string Market, string Symbol), ChartWindow> charts = new();
    private int openChartCount;
    private long chartEpoch;
    private bool chartStreamReady;
    private Settings settings = new();
    private CancellationTokenSource? connection;
    private Task connectionTask = Task.CompletedTask;
    private TossAuthorization? authorization;
    private TossClient? liveClient;
    private SettingsWindow? settingsWindow;
    private StockSearchWindow? searchWindow;
    private CredentialsWindow? credentialsWindow;
    private HoldingsWindow? holdingsWindow;
    private bool demoMode;
    private bool loading = true;
    private bool settingsReadable = true;
    private BarResize? barResize;
    private Rect? compactBounds;
    private Point? panStart;
    private ScrollViewer? panViewer;
    private ListBoxItem? panItem;
    private double panOffset;
    private bool panning;

    private enum BarEdge { Top, Left, Right }
    private sealed record BarResize(BarEdge Edge, System.Windows.Point Pointer, Rect Bounds, Rect WorkArea);

    public MainWindow() : this((client, _, _, token) => client.RunAsync(token), exchange: new ExchangeFeed(
        new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri("https://openapi.tossinvest.com/"), Timeout = TimeSpan.FromSeconds(15)
        }, TimeProvider.System)) { }

    internal MainWindow(RunQuotes runQuotes, RankingFeed? ranking = null, CandleClient? candles = null, HoldingsClient? holdings = null,
        ExchangeFeed? exchange = null)
    {
        this.runQuotes = runQuotes;
        this.exchange = exchange;
        this.ranking = ranking ?? new RankingFeed(new System.Net.Http.HttpClient
        {
            BaseAddress = new Uri("https://openapi.tossinvest.com/"), Timeout = TimeSpan.FromSeconds(15)
        }, TimeProvider.System);
        this.candles = candles ?? new CandleClient(new System.Net.Http.HttpClient
        {
            BaseAddress = new Uri("https://openapi.tossinvest.com/"), Timeout = TimeSpan.FromSeconds(15)
        }, TimeProvider.System);
        this.holdings = holdings ?? new HoldingsClient(new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri("https://openapi.tossinvest.com/"), Timeout = TimeSpan.FromSeconds(20)
        });
        InitializeComponent();
        try { var path = Path.Combine(directory, "settings.json"); if (File.Exists(path)) settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new(); }
        catch (Exception) { settingsReadable = false; System.Windows.MessageBox.Show("설정을 읽지 못해 저장을 중지했습니다. 기존 설정 파일을 확인해 주세요."); }
        foreach (var s in settings.Stocks) { s.RestoreAlert(); list.Add(s); }
        Stocks.ItemsSource = list;
        Pin.IsChecked = settings.Pinned;
        Topmost = settings.Pinned;
        settings.BackgroundAlpha = Math.Clamp(settings.BackgroundAlpha, Settings.MinimumBackgroundAlpha, 255);
        ApplyBackgroundAlpha();
        MenuButton.ContextMenu.CustomPopupPlacementCallback = PlaceWidgetMenu;
        opacitySaveTimer.Tick += (_, _) => Save();
        Stocks.SelectionChanged += (_, _) =>
        {
            if (settingsWindow is { } window && Stocks.SelectedItem is Stock selected && window.SelectedStock != selected)
                window.SelectedStock = selected;
        };
        Stocks.LostMouseCapture += (_, _) => EndPan();
        demo.Tick += (_, _) => DemoTick();
        renderTimer.Tick += (_, _) => RenderQuotes();
        rankingTimer.Tick += async (_, _) => { RefreshHoldingsAvailability(); await Task.WhenAll(RefreshRankings(), RefreshExchange()); };
        Loaded += (_, _) =>
        {
            if (!loading) return;
            loading = false;
            ApplyMode();
            renderTimer.Start();
            rankingTimer.Start();
            RestoreQuoteMode();
        };
        Closed += (_, _) => { StopConnection(); demo.Stop(); renderTimer.Stop(); rankingTimer.Stop(); this.ranking.Dispose(); this.candles.Dispose(); this.holdings.Dispose(); this.exchange?.Dispose(); notification.Dispose(); Save(); };
        SystemEventsHelper.Watch(this, () => Dispatcher.Invoke(() => { if (settings.BarMode) ApplyMode(); else KeepOnScreen(); }));
    }
    private bool Save()
    {
        opacitySaveTimer.Stop();
        if (SaveStocks(list.ToList())) return true;
        if (!loading && settingsReadable) Status.Text = "설정을 저장하지 못했습니다.";
        return false;
    }

    private bool SaveStocks(List<Stock> candidate)
    {
        if (loading || !settingsReadable) return false;
        var original = settings.Stocks;
        var path = Path.Combine(directory, "settings.json");
        var temporary = Path.Combine(directory, $"settings-{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(directory);
            settings.Stocks = candidate;
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
            opacitySaveTimer.Stop();
            return true;
        }
        catch (Exception)
        {
            settings.Stocks = original;
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return false;
        }
    }
    private void ChangeBackgroundOpacity(double percent)
    {
        settings.BackgroundAlpha = (int)Math.Round(percent * 255 / 100, MidpointRounding.AwayFromZero);
        ApplyBackgroundAlpha();
        opacitySaveTimer.Stop();
        opacitySaveTimer.Start();
    }

    private void ApplyBackgroundAlpha()
    {
        WidgetBackground.Color = System.Windows.Media.Color.FromArgb((byte)settings.BackgroundAlpha, 0, 0, 0);
    }

    private void OpenWidgetMenu(object sender, RoutedEventArgs e)
    {
        var menu = MenuButton.ContextMenu;
        menu.PlacementTarget = MenuButton;
        if (menu.IsOpen) return;
        menu.IsOpen = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (menu.IsOpen) Pin.Focus();
        });
    }

    private CustomPopupPlacement[] PlaceWidgetMenu(System.Windows.Size menu, System.Windows.Size target, System.Windows.Point offset)
    {
        const double gap = 5;
        var above = new CustomPopupPlacement(new System.Windows.Point(target.Width - menu.Width, -menu.Height - gap), PopupPrimaryAxis.Horizontal);
        var below = new CustomPopupPlacement(new System.Windows.Point(target.Width - menu.Width, target.Height + gap), PopupPrimaryAxis.Horizontal);
        return settings.BarMode ? [above, below] : [below, above];
    }

    private void WidgetMenuClosed(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (IsActive && !MenuButton.ContextMenu.IsOpen &&
                (Keyboard.FocusedElement is not DependencyObject focused || GetWindow(focused) != this))
                MenuButton.Focus();
        });
    }

    private void PinChanged(object sender, RoutedEventArgs e)
    {
        settings.Pinned = Pin.IsChecked;
        Topmost = settings.Pinned;
        foreach (Window child in OwnedWindows) child.Topmost = Topmost;
        Save();
    }
    private void ToggleMode(object sender, RoutedEventArgs e)
    {
        if (!settings.BarMode) compactBounds = new Rect(Left, Top, Width, Height);
        settings.BarMode = !settings.BarMode;
        ApplyMode();
        Save();
    }
    private void ToggleSettings(object sender, RoutedEventArgs e)
    {
        if (settingsWindow is { } open) { open.Activate(); return; }
        var window = new SettingsWindow(
            WidgetBackground, settings.BackgroundAlpha, list, Stocks.SelectedItem as Stock,
            Status, ShowSearch, ChangeBackgroundOpacity, ChooseDemo, ShowCredentials, MoveStock,
            stock => Stocks.SelectedItem = stock, DeleteStock, SaveAlert, ClearAlert, ClearAverage, ShowHoldings);
        settingsWindow = window;
        RefreshHoldingsAvailability();
        window.Closed += (_, _) => settingsWindow = null;
        window.ShowFrom(this, MenuButton, settings.BarMode);
    }
    private void ShowSearch(FrameworkElement button)
    {
        if (searchWindow is { } open) { open.Activate(); return; }
        var window = new StockSearchWindow(directory, Stocks.SelectedItem is Stock selected ? selected.Market : "KR",
            () => liveClient, TryAddStock, WidgetBackground);
        searchWindow = window;
        window.Closed += (_, _) => searchWindow = null;
        window.ShowFrom(this, button, settings.BarMode, GetWindow(button));
    }
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
    private void DragHeader(object sender, System.Windows.Input.MouseButtonEventArgs e) { if (e.ChangedButton == System.Windows.Input.MouseButton.Left) DragMove(); }
    private void ApplyMode()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, settings.BarMode ? System.Windows.Controls.Orientation.Horizontal : System.Windows.Controls.Orientation.Vertical);
        Stocks.ItemsPanel = new ItemsPanelTemplate(panel);
        BarResizeHandles.Visibility = settings.BarMode ? Visibility.Visible : Visibility.Collapsed;
        ScrollViewer.SetHorizontalScrollBarVisibility(Stocks, settings.BarMode ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(Stocks, settings.BarMode ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden);
        ResizeMode = settings.BarMode ? ResizeMode.NoResize : ResizeMode.CanResizeWithGrip;
        UpdateWindowSize();
    }

    private void UpdateWindowSize()
    {
        bool slimBar = settings.BarMode;
        DockPanel.SetDock(WidgetHeader, slimBar ? Dock.Right : Dock.Top);
        WidgetHeader.Margin = slimBar ? new Thickness(8, 0, 0, 0) : new Thickness(0, 0, 0, 8);
        WidgetTitle.Visibility = slimBar ? Visibility.Collapsed : Visibility.Visible;
        TickerStatus.Visibility = slimBar ? Visibility.Visible : Visibility.Collapsed;
        UpdateEmptyMessage();
        WidgetFrame.Padding = slimBar ? new Thickness(12, 9, 12, 9) : new Thickness(14);
        var area = WorkArea();

        if (settings.BarMode)
        {
            double width = ClampBarWidth(settings.BarWidth ?? area.Width, area);
            double height = settings.BarHeight ?? MinimumBarHeight;
            ApplyBarBounds(area, width, height, area.Left + (settings.BarLeftOffset ?? 0));
            return;
        }

        MinWidth = Math.Min(300, area.Width);
        MinHeight = Math.Min(180, area.Height);
        var bounds = compactBounds;
        Width = Math.Clamp(bounds?.Width ?? 324, MinWidth, area.Width);
        Height = Math.Clamp(bounds?.Height ?? (68 + 126 * Math.Clamp(list.Count, 2, 5)), MinHeight, area.Height);
        if (bounds is { } compact)
        {
            Left = compact.Left;
            Top = compact.Top;
        }
        KeepOnScreen();
    }

    private const double MinimumBarHeight = 150;

    private static double ClampBarWidth(double width, Rect area) =>
        Math.Clamp(width, Math.Min(460, area.Width), area.Width);

    private void ApplyBarBounds(Rect area, double width, double height, double left)
    {
        MinWidth = Math.Min(460, area.Width);
        MinHeight = Math.Min(MinimumBarHeight, area.Height);
        Width = width;
        Height = Math.Clamp(height, MinHeight, area.Height);
        Left = Math.Clamp(left, area.Left, Math.Max(area.Left, area.Right - width));
        Top = area.Bottom - Height;
    }

    private System.Windows.Point PointerOnScreen()
    {
        var device = PointToScreen(Mouse.GetPosition(this));
        return PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice.Transform(device) ?? device;
    }

    private void BarResizeStarted(object sender, DragStartedEventArgs e)
    {
        if (!settings.BarMode || sender is not Thumb { Tag: string tag } || !Enum.TryParse<BarEdge>(tag, out var edge))
            return;

        barResize = new BarResize(edge, PointerOnScreen(), new Rect(Left, Top, Width, Height), WorkArea());
    }

    private void BarResizeDelta(object sender, DragDeltaEventArgs e)
    {
        if (!settings.BarMode || barResize is not { } resize) return;

        // Use screen coordinates so moving the dragged edge does not feed back into its delta.
        var delta = PointerOnScreen() - resize.Pointer;
        var area = resize.WorkArea;
        var original = resize.Bounds;
        double width = original.Width;
        double height = original.Height;
        double left = original.Left;

        switch (resize.Edge)
        {
            case BarEdge.Top:
                height -= delta.Y;
                break;
            case BarEdge.Left:
                width = Math.Clamp(original.Width - delta.X, Math.Min(460, original.Right - area.Left), original.Right - area.Left);
                left = original.Right - width;
                break;
            case BarEdge.Right:
                width = Math.Clamp(original.Width + delta.X, Math.Min(460, area.Right - original.Left), area.Right - original.Left);
                break;
        }

        ApplyBarBounds(area, width, height, left);
    }

    private void BarResizeCompleted(object sender, DragCompletedEventArgs e)
    {
        var resize = barResize;
        barResize = null;
        if (!settings.BarMode || resize is null) return;
        if (e.Canceled)
        {
            UpdateWindowSize();
            return;
        }

        if (resize.Edge == BarEdge.Top && Math.Abs(Height - resize.Bounds.Height) > 0.5)
        {
            settings.BarHeight = Height;
            Save();
        }
        else if (resize.Edge != BarEdge.Top && Math.Abs(Width - resize.Bounds.Width) > 0.5)
        {
            settings.BarWidth = Width;
            settings.BarLeftOffset = Left - resize.WorkArea.Left;
            Save();
        }
    }

    private void UpdateEmptyMessage() => Footer.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void StockPress(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(Stocks, source) is not ListBoxItem item) return;
        for (DependencyObject? element = source; element is not null && element != item;
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            if (element is Button) return;
        panViewer = FindScrollViewer(Stocks);
        if (panViewer is null) return;
        panStart = e.GetPosition(Stocks);
        panItem = item;
        panOffset = settings.BarMode ? panViewer.HorizontalOffset : panViewer.VerticalOffset;
        e.Handled = true;
    }

    private void StockMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (panStart is not { } start || panViewer is not { } viewer) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndPan(); return; }
        var delta = e.GetPosition(Stocks) - start;
        if (!panning)
        {
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            if (!Stocks.CaptureMouse()) { EndPan(); return; }
            panning = true;
        }
        if (settings.BarMode) viewer.ScrollToHorizontalOffset(panOffset - delta.X);
        else viewer.ScrollToVerticalOffset(panOffset - delta.Y);
        e.Handled = true;
    }

    private void StockRelease(object sender, MouseButtonEventArgs e)
    {
        if (panStart is null) return;
        var item = panItem;
        bool select = !panning && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Stocks, source) == item;
        EndPan();
        if (select && item is not null) { item.IsSelected = true; item.Focus(); }
        e.Handled = true;
    }

    private void StockLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!panning) EndPan();
    }

    private void StockKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is Button || Stocks.SelectedItem is not Stock stock) return;
        ShowChart(stock, Stocks.ItemContainerGenerator.ContainerFromItem(stock) as FrameworkElement ?? Stocks);
        e.Handled = true;
    }

    private void OpenChart(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Stock stock } button) ShowChart(stock, button);
    }

    private void ShowChart(Stock stock, FrameworkElement origin)
    {
        var key = (stock.Market, stock.Symbol);
        if (charts.TryGetValue(key, out var open)) { open.Activate(); return; }
        var chart = new ChartWindow(stock, candles, directory, WidgetBackground);
        charts.Add(key, chart);
        Volatile.Write(ref openChartCount, charts.Count);
        chart.Closed += (_, _) => { charts.Remove(key); Volatile.Write(ref openChartCount, charts.Count); };
        chart.SetSource(demoMode, CurrentChartAccess(), initial: true);
        chart.SetConnection(chartEpoch, chartStreamReady);
        chart.ShowFrom(this, origin, settings.BarMode);
    }

    private ChartAccess? CurrentChartAccess() => !demoMode && connection is not null &&
        authorization is { Token: { } token } current ? new(token, current.Expiry) : null;

    private void RefreshChartSources()
    {
        var access = CurrentChartAccess();
        foreach (var chart in charts.Values) chart.SetSource(demoMode, access);
    }

    private ChartAccess? ExchangeAccess() => chartStreamReady && (list.Any(stock => stock.Market == "US") || holdingsWindow?.HasUsdPreview == true) &&
        CurrentChartAccess() is { } access && access.Expires > DateTimeOffset.UtcNow ? access : null;

    private async Task RefreshExchange()
    {
        if (exchange is null) return;
        var access = ExchangeAccess();
        exchange.SetAccess(access);
        PublishExchange();
        if (access is null) return;
        await exchange.RefreshAsync();
        if (Equals(access, ExchangeAccess())) PublishExchange();
    }

    private void PublishExchange()
    {
        var rate = exchange?.Rate;
        var description = demoMode ? "예시 시세 · USD 원가격"
            : exchange?.Description ?? "참고 환율 대기 · USD 표시";
        foreach (var stock in list) stock.SetReferenceRate(rate, description);
        holdingsWindow?.SetReferenceRate(rate, description);
    }

    private void SetChartStream(bool ready)
    {
        if (chartStreamReady == ready) return;
        chartStreamReady = ready;
        long generation = Interlocked.Increment(ref chartEpoch);
        foreach (var chart in charts.Values) chart.SetConnection(generation, ready);
        exchange?.SetAccess(ExchangeAccess());
        PublishExchange();
        RefreshHoldingsAvailability();
    }

    private void ObserveChartTrade(QuoteUpdate quote, decimal price, CancellationToken token)
    {
        if (!quote.Fresh || Volatile.Read(ref openChartCount) == 0) return;
        long generation = Interlocked.Read(ref chartEpoch);
        var receivedAt = candles.UtcNow;
        void Feed()
        {
            if (!charts.TryGetValue((quote.Market, quote.Symbol), out var chart)) return;
            var active = !token.IsCancellationRequested && generation == chartEpoch && chartStreamReady;
            ChartTrace.Log.Quote("route", quote.Market, quote.Symbol, quote.Time, active ? "matched" : "inactive-stream");
            if (active) chart.ObserveTrade(generation, quote.Time, price, quote.ChartCurrency, receivedAt);
        }
        if (Dispatcher.CheckAccess()) Feed(); else Dispatcher.BeginInvoke(DispatcherPriority.Background, Feed);
    }

    private void EndPan()
    {
        panStart = null;
        panViewer = null;
        panItem = null;
        panning = false;
        if (Stocks.IsMouseCaptured) Stocks.ReleaseMouseCapture();
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject element)
    {
        if (element is ScrollViewer viewer) return viewer;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(element, index)) is { } child) return child;
        return null;
    }
    private Rect WorkArea() { var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle; var area = Forms.Screen.FromHandle(handle).WorkingArea; var matrix = System.Windows.PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity; var topLeft = matrix.Transform(new System.Windows.Point(area.Left, area.Top)); var bottomRight = matrix.Transform(new System.Windows.Point(area.Right, area.Bottom)); return new Rect(topLeft, bottomRight); }
    private void KeepOnScreen() { var a = WorkArea(); Left = Math.Clamp(Left, a.Left, Math.Max(a.Left, a.Right - Math.Min(Width, a.Width))); Top = Math.Clamp(Top, a.Top, Math.Max(a.Top, a.Bottom - Math.Min(Height, a.Height))); }
    private string? TryAddStock(string market, string symbol, string name)
    {
        if (list.Any(s => s.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && s.Market == market))
            return "이미 등록된 종목입니다.";
        if (list.Count >= MaximumWatchlist) return $"체결과 호가를 함께 구독할 수 있는 최대 {MaximumWatchlist}종목입니다.";
        var stock = new Stock { Symbol = symbol, Market = market, Name = name };
        list.Add(stock);
        Stocks.SelectedItem = stock;
        UpdateEmptyMessage();
        Save();
        RestartConnectionIfLive();
        return null;
    }
    private void DeleteStock(Stock stock)
    {
        if (!list.Remove(stock)) return;
        if (charts.TryGetValue((stock.Market, stock.Symbol), out var chart)) chart.Close();
        UpdateEmptyMessage();
        Save();
        RestartConnectionIfLive();
    }
    private void MoveStock(Stock stock, int destination)
    {
        int source = list.IndexOf(stock);
        if (source < 0 || source == destination) return;
        list.Move(source, destination);
        Stocks.SelectedItem = stock;
        Save();
    }
    private string SaveAlert(Stock stock, string average, string rise, string fall)
    {
        if (!TryOptionalPositive(rise, 1_000_000m, out var risePercent)) return "상승 %에 유효한 양수를 입력하세요.";
        if (!TryOptionalPositive(fall, 1_000_000m, out var fallPercent)) return "하락 %에 유효한 양수를 입력하세요.";
        if (!TryOptionalPositive(average, 1_000_000_000_000m, out var cost)) return "평단가에 유효한 양수를 입력하세요.";
        if (cost is null && stock.Average is not null) return "저장된 평단을 지우려면 ‘평단 지우기’를 누르세요.";
        if (cost is null && (risePercent.HasValue || fallPercent.HasValue)) return "알림을 사용하려면 평단가를 입력하세요.";
        return StoreAlert(stock, cost, new(risePercent, fallPercent), risePercent.HasValue || fallPercent.HasValue
            ? "평단가와 알림 설정을 저장했습니다." : "알림을 끈 상태로 저장했습니다.");
    }

    private static bool TryOptionalPositive(string input, decimal maximum, out decimal? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(input)) return true;
        if (!decimal.TryParse(input, NumberStyles.Number, CultureInfo.CurrentCulture, out var value) || value <= 0 || value > maximum) return false;
        result = value;
        return true;
    }

    private string ClearAlert(Stock stock) => StoreAlert(stock, stock.Average, new(), "알림을 해제했습니다. 평단은 유지됩니다.");
    private string ClearAverage(Stock stock) => StoreAlert(stock, null, new(), "평단과 양쪽 알림을 지웠습니다.");

    private string StoreAlert(Stock stock, decimal? cost, AlertThresholds thresholds, string success)
    {
        var oldCost = stock.Average;
        var oldThresholds = stock.Thresholds;
        stock.Average = cost;
        stock.Thresholds = thresholds;
        if (!Save())
        {
            stock.Average = oldCost;
            stock.Thresholds = oldThresholds;
            return "저장하지 못했습니다. 기존 평단과 알림을 유지합니다.";
        }
        var hit = stock.Quotes.SetAlert(cost, thresholds.RisePercent, thresholds.FallPercent);
        stock.Refresh();
        if (hit is not null) Notify(stock, hit, demoMode);
        return success;
    }
    private void Notify(Stock stock, AlertHit hit, bool example)
    {
        var message = AlertNotification.From(stock.Label, stock.Market == "KR" ? "KRW" : "USD", hit, example);
        void Show() { notification.BalloonTipTitle = message.Title; notification.BalloonTipText = message.Body; notification.ShowBalloonTip(10000); }
        if (Dispatcher.CheckAccess()) Show(); else Dispatcher.BeginInvoke(Show);
    }
    private void MarkStale(bool clear = false)
    {
        foreach (var stock in list)
        {
            stock.Quotes.Disconnect(clear);
            stock.SetInitialPriceStatus("첫 시세 대기");
            if (clear) stock.SetCandleReference(null);
        }
    }
    private void RenderQuotes() { if (!frameGate.TryEnter(System.Diagnostics.Stopwatch.GetTimestamp())) return; foreach (var s in list) if (s.Quotes.Drain() is { } view) s.Render(view); }

    private async Task RefreshRankings()
    {
        if (demoMode || !rankingTimer.IsEnabled || liveClient is null || connection is not { } attempt || authorization is not { } saved) return;
        var polling = ranking.PollAsync(list.Select(stock => stock.Market).ToArray(), saved.Token, saved.Expiry, attempt.Token);
        RenderRankings();
        await polling;
        if (ReferenceEquals(connection, attempt)) RenderRankings();
    }

    private void RenderRankings()
    {
        foreach (var stock in list)
            stock.SetRanking(ranking.Find(stock.Market, stock.Symbol, stock.Market == "KR" ? "KRW" : "USD"));
    }

    private void RestoreQuoteMode()
    {
        if (settings.UseLiveQuotes == false) { StartDemo(); return; }
        var saved = ReadAuthorization(out var keyStatus);
        if (saved is null) { StartDemo($"예시 시세 · {keyStatus}"); return; }
        BeginLive(saved);
    }

    private void ChooseDemo()
    {
        settings.UseLiveQuotes = false;
        StartDemo();
        Save();
    }

    private void StopConnection()
    {
        SetChartStream(false);
        var previous = connection;
        connection = null;
        liveClient = null;
        exchange?.SetAccess(null);
        PublishExchange();
        ranking.SetSession(null);
        RenderRankings();
        previous?.Cancel();
    }

    private void StartDemo(string status = "예시 시세 · 실제 가격이 아닙니다")
    {
        StopConnection();
        demoMode = true;
        PublishExchange();
        MarkStale(true);
        Status.Text = status;
        demo.Start();
        DemoTick();
        RefreshChartSources();
    }
    private void DemoTick()
    {
        var now = DateTimeOffset.Now;
        foreach (var stock in list)
        {
            decimal basis = stock.Market == "KR" ? 70_000m : 180m;
            decimal? comparison = stock.Symbol == "TSLA" ? null : basis;
            decimal movement = stock.Symbol switch { "005930" => 2.5m, "AAPL" => -1.5m, "NVDA" => 0m, _ => 0.8m };
            if (movement != 0) movement += (decimal)(Random.Shared.NextDouble() - .5) / 3;
            var value = Math.Round(basis * (1 + movement / 100), 2);
            var hit = stock.Quotes.Price(value, now, true, comparison);
            stock.Quotes.Book(Math.Round(value * .999m, 2), Math.Round(value * 1.001m, 2), now, true);
            if (hit is not null) Notify(stock, hit, true);
            if (charts.TryGetValue((stock.Market, stock.Symbol), out var chart))
                chart.ObserveTrade(-1, now, value, stock.Market == "KR" ? "KRW" : "USD");
        }
    }

    private TossAuthorization? ReadAuthorization(out string keyStatus)
    {
        try
        {
            var keys = SecretStore.Read(directory);
            if (keys.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException();
            keyStatus = "이 Windows 사용자에게 저장된 토스 키가 있습니다.";
            return authorization is { } current && current.Id == keys[0] && current.Secret == keys[1]
                ? current : new TossAuthorization(keys[0], keys[1]);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            keyStatus = "저장된 토스 키가 없습니다. 토스 연결 설정에서 입력하세요.";
        }
        catch (Exception)
        {
            keyStatus = "저장된 토스 키를 읽지 못했습니다. 이 Windows 계정에서 키를 다시 저장하세요.";
        }
        return null;
    }

    private void RestartConnectionIfLive()
    {
        if (!demoMode && connection is not null && authorization is { } active) BeginLive(active, membershipChanged: true);
    }

    private void BeginLive(TossAuthorization saved, bool membershipChanged = false)
    {
        if (!membershipChanged && connection is not null && ReferenceEquals(saved, authorization)) return;
        StopConnection();
        authorization = saved;
        demo.Stop();
        MarkStale(demoMode);
        demoMode = false;
        PublishExchange();
        Status.Text = membershipChanged ? "토스 관심종목 구독 갱신 중" : "토스 연결 중";
        var attempt = new CancellationTokenSource();
        connection = attempt;
        ranking.SetSession(attempt);
        RefreshChartSources();
        connectionTask = RunLiveAfter(connectionTask, attempt, saved, membershipChanged);
    }

    private async Task RunLiveAfter(Task previous, CancellationTokenSource attempt, TossAuthorization saved, bool membershipChanged)
    {
        var ct = attempt.Token;
        try
        {
            await previous;
            if (membershipChanged) await Task.Delay(250, ct);
            ct.ThrowIfCancellationRequested();

            var tracked = list.ToDictionary(s => (s.Market, s.Symbol));
            void SetStatus(string status) => Dispatcher.Invoke(() =>
            {
                if (ct.IsCancellationRequested) return;
                Status.Text = status;
                if (status.StartsWith("재연결") || status.StartsWith("연결 실패") || status == "토스 연결 중") SetChartStream(false);
                if (status.StartsWith("재연결") || status.StartsWith("연결 실패")) MarkStale();
                RefreshChartSources();
                if (status == "연결됨" || status.StartsWith("연결됨 · 일부 종목 구독 거부")) SetChartStream(true);
            });
            void Update(QuoteUpdate update)
            {
                if (ct.IsCancellationRequested) return;
                if (!tracked.TryGetValue((update.Market, update.Symbol), out var stock))
                {
                    if (update.Fresh && update.Price.HasValue) ChartTrace.Log.Quote("route", update.Market, update.Symbol, update.Time, "unmatched");
                    return;
                }
                if (update.InitialPriceStatus is not null || update.RecentTradeStatus is not null || update.Name is not null)
                {
                    Dispatcher.Invoke(() =>
                    {
                        if (ct.IsCancellationRequested) return;
                        if (update.InitialPriceStatus is { } initial) stock.SetInitialPriceStatus(initial);
                        if (update.RecentTradeStatus is { } recent) stock.SetRecentTradeStatus(recent);
                        if (update.Name is { } name && name != stock.Name) { stock.Name = name; stock.Refresh(); }
                    });
                    return;
                }
                if (update.Price is decimal price)
                {
                    if (update.RecentTradeLookup)
                    {
                        stock.Quotes.TrySeedRecentTrade(price, update.Time);
                        return;
                    }
                    var hit = stock.Quotes.Price(price, update.Time, update.Fresh, out bool accepted);
                    if (hit is not null) Notify(stock, hit, false);
                    if (accepted) ObserveChartTrade(update, price, ct);
                }
                else stock.Quotes.Book(update.Bid, update.Ask, update.Time, update.Fresh);
            }
            using var client = new TossClient(saved.Id, saved.Secret, tracked.Values.ToArray(), SetStatus, Update, sharedAuthorization: saved);
            liveClient = client;
            await runQuotes(client, SetStatus, Update, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested) { Status.Text = "연결 실패 · 토스 연결 설정을 확인하세요."; MarkStale(); }
        }
        finally
        {
            if (ReferenceEquals(connection, attempt)) { StopConnection(); RefreshChartSources(); }
            attempt.Dispose();
        }
    }

    private string? ConnectSaved()
    {
        var saved = ReadAuthorization(out var keyStatus);
        if (saved is null) return keyStatus;
        settings.UseLiveQuotes = true;
        Save();
        BeginLive(saved);
        return null;
    }

    private string? SaveKeysAndConnect(string id, string secret)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(secret)) return "Client ID와 Client secret을 모두 입력하세요.";
        try { SecretStore.Write(directory, id.Trim(), secret); }
        catch (Exception) { return "토스 키를 저장하지 못했습니다. 기존 키와 설정 폴더를 확인하세요."; }
        return ConnectSaved();
    }

    private void ShowCredentials(FrameworkElement button)
    {
        if (credentialsWindow is { } open) { open.Activate(); return; }
        ReadAuthorization(out var keyStatus);
        var window = new CredentialsWindow(WidgetBackground, Status, keyStatus, SaveKeysAndConnect, ConnectSaved, ShowHoldings);
        credentialsWindow = window;
        RefreshHoldingsAvailability();
        window.Closed += (_, _) => credentialsWindow = null;
        window.ShowFrom(this, button, settings.BarMode, GetWindow(button));
    }

    private HoldingsSession? CurrentHoldingsSession() => !demoMode && chartStreamReady && connection is not null && liveClient is not null &&
        authorization is { Token: { Length: > 0 } token } current && current.Expiry > DateTimeOffset.UtcNow
        ? new(chartEpoch, token, current.Expiry) : null;

    private bool IsCurrentHoldingsSession(HoldingsSession session) => CurrentHoldingsSession() is { } current &&
        current.Generation == session.Generation && current.Token == session.Token && current.Expires == session.Expires;

    private void RefreshHoldingsAvailability()
    {
        var enabled = CurrentHoldingsSession() is not null;
        settingsWindow?.SetHoldingsAvailable(enabled);
        credentialsWindow?.SetHoldingsAvailable(enabled);
        holdingsWindow?.CheckConnection();
    }

    private void ShowHoldings(FrameworkElement button)
    {
        if (CurrentHoldingsSession() is not { } session) { RefreshHoldingsAvailability(); return; }
        if (holdingsWindow is { } open && open.IsFor(session)) { open.Activate(); return; }
        holdingsWindow?.Close();
        var window = new HoldingsWindow(WidgetBackground, holdings, session, IsCurrentHoldingsSession, () => list, ApplyHoldings);
        window.SetReferenceRate(exchange?.Rate, exchange?.Description ?? "참고 환율 대기 · USD 표시");
        holdingsWindow = window;
        window.Closed += (_, _) => holdingsWindow = null;
        window.ShowFrom(this, button, settings.BarMode, GetWindow(button));
    }

    internal string? ApplyHoldings(HoldingsSession session, IReadOnlyList<HoldingReview> selected)
    {
        if (!IsCurrentHoldingsSession(session)) return "연결이 바뀌거나 만료됐습니다. 연결을 확인한 뒤 다시 가져오세요.";
        var newStocks = new List<Stock>();
        var averages = new Dictionary<Stock, decimal>();
        var found = list.ToLookup(stock => (stock.Market, stock.Symbol.ToUpperInvariant()));
        var seen = new HashSet<(string, string)>();
        foreach (var row in selected)
        {
            var item = row.Holding;
            var key = (item.Market, item.Symbol.ToUpperInvariant());
            if (!seen.Add(key)) return "같은 종목이 여러 번 선택됐습니다. 다시 조회하세요.";
            var existing = found[key].FirstOrDefault();
            if (existing != row.Existing || existing?.Average != row.OriginalAverage || existing?.Thresholds != row.OriginalThresholds)
                return "미리보기 이후 관심종목이나 평단·알림이 바뀌었습니다. 다시 조회하세요.";
            if (existing is null)
            {
                var added = new Stock { Market = item.Market, Symbol = item.Symbol, Name = item.Name, Average = item.Average };
                added.RestoreAlert();
                newStocks.Add(added);
            }
            else if (item.Average is decimal average && existing.Average != average && (!existing.Average.HasValue || row.Replace))
                averages.Add(existing, average);
        }
        if (newStocks.Count > Math.Max(0, MaximumWatchlist - list.Count)) return $"최대 {MaximumWatchlist}종목입니다. 신규 종목 선택을 줄이세요.";
        if (newStocks.Count == 0 && averages.Count == 0) return null;
        var planned = list.Select(stock => averages.TryGetValue(stock, out var average)
            ? new Stock { Market = stock.Market, Symbol = stock.Symbol, Name = stock.Name, Average = average, Thresholds = stock.Thresholds }
            : stock).Concat(newStocks).ToList();
        if (!SaveStocks(planned)) return "저장하지 못했습니다. 기존 관심종목·평단·알림은 유지됩니다.";

        foreach (var stock in newStocks) list.Add(stock);
        foreach (var (stock, average) in averages)
        {
            stock.Average = average;
            var hit = stock.Quotes.SetAlert(average, stock.Thresholds?.RisePercent, stock.Thresholds?.FallPercent);
            stock.Refresh();
            if (hit is not null) Notify(stock, hit, false);
        }
        if (settingsWindow?.SelectedStock is { } current && averages.ContainsKey(current)) settingsWindow.RefreshSelectedAlert();
        settings.Stocks = list.ToList();
        UpdateEmptyMessage();
        if (newStocks.Count > 0) RestartConnectionIfLive();
        return null;
    }
}
static class SystemEventsHelper
{
    public static void Watch(Window window, Action action) { Microsoft.Win32.UserPreferenceChangedEventHandler handler = (_, _) => action(); EventHandler displayHandler = (_, _) => action(); Microsoft.Win32.SystemEvents.DisplaySettingsChanged += displayHandler; window.Closed += (_, _) => { Microsoft.Win32.SystemEvents.UserPreferenceChanged -= handler; Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= displayHandler; }; Microsoft.Win32.SystemEvents.UserPreferenceChanged += handler; }
}
