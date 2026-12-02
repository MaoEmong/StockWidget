using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Orientation = System.Windows.Controls.Orientation;

using StockWidget.Core;

namespace StockWidget;

internal sealed class ChartWindow : WidgetPopup
{
    private readonly Stock stock;
    private readonly CandleClient candles;
    private readonly ChartSurface plot;
    private readonly LiveCandleSeries series;
    private readonly DispatcherTimer chartTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly TextBlock source = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock period = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock receipt = new() { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
    private readonly TextBlock currentPrice = new() { FontSize = 22, FontWeight = FontWeights.Bold };
    private readonly TextBlock nativePrice = new() { Margin = new Thickness(2, 0, 0, 3), VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock exchangeText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly TextBlock lastReceipt = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly TextBlock viewport = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock cost = new();
    private readonly TextBlock feed = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) };
    private readonly ComboBox minutes = new() { MinWidth = 94, Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button daily = new() { Content = "일봉", Margin = new Thickness(0, 0, 6, 0) };
    private readonly string currency;
    private bool demo;
    private ChartAccess? access;
    private CandleInterval interval = CandleInterval.Minute;
    private CancellationTokenSource? request;
    private CandleResult? minuteResult;
    private CandleResult? dayResult;
    private IReadOnlyList<Candle> dayHistory = [];
    private CalendarResult? calendar;
    private DateOnly? calendarDate;
    private DateTimeOffset demoOrigin;
    private DateTimeOffset lastRenderedMinute;
    private long connectionEpoch;
    private bool connected;
    private bool receivedTrade;
    private bool wasConnected;
    private bool needsMinuteRepair;
    private bool dirty;
    private long viewNumber;
    private long revision;
    private (decimal? Average, decimal? Rise, decimal? Fall, ReferenceRate? Rate) priceLevels;
    private (decimal Value, DateTimeOffset Time, DateTimeOffset Received)? latestTrade;
    internal long PresentedRevision { get; private set; }

    public ChartWindow(Stock stock, CandleClient candles, string dataDirectory, System.Windows.Media.Brush background)
        : base($"{stock.NameText} 차트", 800, 580, background)
    {
        this.stock = stock;
        this.candles = candles;
        currency = stock.Market == "KR" ? "KRW" : "USD";
        series = new(currency);
        plot = new(dataDirectory);
        plot.Painted += revision =>
        {
            PresentedRevision = revision;
            ChartTrace.Log.Quote("presented", stock.Market, stock.Symbol, latestTrade?.Time ?? default,
                revision.ToString(System.Globalization.CultureInfo.InvariantCulture));
        };
        plot.Escape += Close;
        plot.RangeChanged += (following, count, first, last) => viewport.Text =
            $"{(following ? "최신" : "과거 탐색")} · {count}개 · {first:MM/dd HH:mm} ~ {last:MM/dd HH:mm}";
        MinWidth = 475;
        MinHeight = 405;

        var body = new DockPanel();
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };
        var choices = new WrapPanel { Orientation = Orientation.Horizontal };
        minutes.Items.Add(new ComboBoxItem { Content = "분봉 선택", IsEnabled = false });
        foreach (var unit in Enum.GetValues<CandleInterval>().Where(value => value != CandleInterval.Day))
        {
            var choice = new ComboBoxItem { Content = Label(unit), Tag = unit };
            minutes.Items.Add(choice);
        }
        AutomationProperties.SetAutomationId(minutes, "ChartIntervals");
        AutomationProperties.SetName(minutes, "분봉 단위");
        AutomationProperties.SetAutomationId(daily, "ChartDay");
        minutes.SelectedIndex = 1;
        minutes.SelectionChanged += async (_, _) =>
        {
            if (minutes.SelectedItem is ComboBoxItem { Tag: CandleInterval value }) await Choose(value);
        };
        daily.Click += async (_, _) => await Choose(CandleInterval.Day);
        choices.Children.Add(minutes);
        choices.Children.Add(daily);
        var refresh = new Button { Content = "다시 조회" };
        refresh.Click += async (_, _) => await Load();
        choices.Children.Add(refresh);
        var latest = new Button { Content = "최신으로" };
        latest.Click += (_, _) => plot.Latest();
        choices.Children.Add(latest);
        header.Children.Add(choices);
        source.Margin = new Thickness(0, 6, 0, 3);
        AutomationProperties.SetAutomationId(source, "ChartSource");
        AutomationProperties.SetAutomationId(period, "ChartPeriod");
        AutomationProperties.SetAutomationId(receipt, "ChartReceipt");
        AutomationProperties.SetAutomationId(feed, "ChartFeed");
        AutomationProperties.SetAutomationId(currentPrice, "ChartCurrentPrice");
        AutomationProperties.SetAutomationId(nativePrice, "ChartCurrentNative");
        AutomationProperties.SetAutomationId(exchangeText, "ChartReferenceRate");
        AutomationProperties.SetAutomationId(lastReceipt, "ChartLastTrade");
        AutomationProperties.SetAutomationId(viewport, "ChartViewport");
        source.ToolTip = "당시 거래 가격은 주식분할 등 이후의 변화를 과거 가격에 반영하지 않은 가격입니다.";
        header.Children.Add(source);
        var prices = new WrapPanel();
        prices.Children.Add(currentPrice);
        prices.Children.Add(nativePrice);
        header.Children.Add(prices);
        header.Children.Add(lastReceipt);
        if (currency == "USD") header.Children.Add(exchangeText);
        header.Children.Add(period);
        header.Children.Add(receipt);
        header.Children.Add(feed);
        header.Children.Add(viewport);
        header.Children.Add(message);
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);

        var bottom = new DockPanel { Margin = new Thickness(0, 9, 0, 0) };
        var grip = new Thumb { Width = 28, Height = 21, Cursor = System.Windows.Input.Cursors.SizeNWSE, Focusable = false, ToolTip = "끌어서 차트 크기 조절" };
        AutomationProperties.SetAutomationId(grip, "ChartResize");
        AutomationProperties.SetName(grip, "차트 크기 조절");
        var gripIcon = new FrameworkElementFactory(typeof(TextBlock));
        gripIcon.SetValue(TextBlock.TextProperty, "◢");
        gripIcon.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
        gripIcon.SetResourceReference(TextBlock.ForegroundProperty, "OutlineBrush");
        gripIcon.SetValue(TextBlock.BackgroundProperty, System.Windows.Media.Brushes.Transparent);
        grip.Template = new ControlTemplate(typeof(Thumb)) { VisualTree = gripIcon };
        System.Windows.Point origin = default;
        System.Windows.Size initial = default;
        System.Windows.Point Pointer()
        {
            var screen = PointToScreen(Mouse.GetPosition(this));
            return PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice.Transform(screen) ?? screen;
        }
        grip.DragStarted += (_, _) => { origin = Pointer(); initial = new(Width, Height); };
        grip.DragDelta += (_, _) =>
        {
            var delta = Pointer() - origin;
            Width = Math.Max(MinWidth, initial.Width + delta.X);
            Height = Math.Max(MinHeight, initial.Height + delta.Y);
        };
        DockPanel.SetDock(grip, Dock.Right);
        bottom.Children.Add(grip);
        var attribution = new TextBlock { Margin = new Thickness(10, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        var link = new Hyperlink(new Run("TradingView Lightweight Charts"))
        { Foreground = System.Windows.Media.Brushes.LightSteelBlue, ToolTip = "외부 브라우저에서 TradingView 열기" };
        link.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("https://www.tradingview.com/") { UseShellExecute = true }); }
            catch (Win32Exception) { }
        };
        attribution.Inlines.Add(link);
        DockPanel.SetDock(attribution, Dock.Right);
        bottom.Children.Add(attribution);
        cost.Foreground = System.Windows.Media.Brushes.Khaki;
        AutomationProperties.SetAutomationId(cost, "ChartAverage");
        bottom.Children.Add(cost);
        DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.Add(bottom);

        AutomationProperties.SetName(plot, "가격과 거래량 차트");
        AutomationProperties.SetAutomationId(plot, "ChartPlot");
        AutomationProperties.SetAutomationId(message, "ChartStatus");
        body.Children.Add(plot);
        SetBody(body);
        UpdateAverage();
        stock.PropertyChanged += StockChanged;
        chartTimer.Tick += (_, _) => RenderTick();
        chartTimer.Start();
        Closed += (_, _) =>
        {
            stock.PropertyChanged -= StockChanged;
            chartTimer.Stop();
            request?.Cancel();
            request = null;
            plot.Dispose();
        };
    }

    public void SetSource(bool example, ChartAccess? credentials, bool initial = false)
    {
        if (!initial && example == demo && Equals(access, credentials)) return;
        bool switched = initial || demo != example;
        if (switched)
        {
            series.Clear();
            latestTrade = null;
            viewNumber++;
            minuteResult = dayResult = null;
            dayHistory = [];
            calendar = null;
            calendarDate = null;
            wasConnected = needsMinuteRepair = connected = receivedTrade = false;
            if (example)
            {
                demoOrigin = LiveCandleSeries.MinuteOf(candles.UtcNow).AddMinutes(-199);
                series.SetConnection(-1, true, candles.UtcNow);
            }
            plot.Latest();
        }
        demo = example;
        access = credentials;
        if (!switched && !demo && wasConnected && !connected) { dirty = true; return; }
        _ = Load(force: true);
    }

    public void SetConnection(long generation, bool ready)
    {
        if (demo || (generation == connectionEpoch && ready == connected)) return;
        bool repair = ready && wasConnected && !connected;
        if (!ready && wasConnected)
        {
            request?.Cancel();
            request = null;
        }
        connectionEpoch = generation;
        connected = ready;
        receivedTrade = false;
        wasConnected |= ready;
        series.SetConnection(generation, ready, candles.UtcNow);
        dirty = true;
        if (repair)
        {
            needsMinuteRepair = true;
            if (interval != CandleInterval.Day) _ = Load(force: true);
        }
    }

    public void ObserveTrade(long generation, DateTimeOffset timestamp, decimal value, string? tradeCurrency, DateTimeOffset? receivedAt = null)
    {
        var now = receivedAt ?? candles.UtcNow;
        var issue = series.RejectTrade(demo ? -1 : generation, timestamp, value, tradeCurrency, now);
        ChartTrace.Log.Quote(demo ? "example" : "candle", stock.Market, stock.Symbol, timestamp, issue ?? "accepted");
        if (issue is not null) return;
        latestTrade = (value, timestamp, now);
        receivedTrade = true;
        dirty = true;
    }

    private void RenderTick()
    {
        var minute = LiveCandleSeries.MinuteOf(candles.UtcNow);
        if (!dirty && minute == lastRenderedMinute) return;
        dirty = false;
        lastRenderedMinute = minute;
        if (!demo && IsAggregate(interval) && access is not null && request is null && calendarDate != MarketCalendarClient.DateFor(stock.Market, candles.UtcNow))
            _ = Load(reuse: true);
        RenderChart();
    }

    internal async Task Choose(CandleInterval value)
    {
        if (interval == value) return;
        interval = value;
        viewNumber++;
        daily.FontWeight = value == CandleInterval.Day ? FontWeights.Bold : FontWeights.Normal;
        daily.BorderThickness = new Thickness(value == CandleInterval.Day ? 2 : 1);
        if (value == CandleInterval.Day) minutes.SelectedIndex = 0;
        else minutes.SelectedItem = minutes.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, value));
        await Load(force: true, reuse: true);
    }

    private async Task Load(bool force = false, bool reuse = false)
    {
        if (!force && request is not null) return;
        request?.Cancel();
        var current = new CancellationTokenSource();
        request = current;
        var unit = interval;
        bool isDay = unit == CandleInterval.Day;
        bool repair = !isDay && needsMinuteRepair && access is not null;
        if (repair) needsMinuteRepair = false;
        var saved = isDay ? dayResult : minuteResult;
        source.Text = $"{stock.Market} {stock.Symbol}  ·  {currency}  ·  {(demo ? "예시 시세" : "토스 시세 · 당시 거래 가격")}";
        RenderChart();
        try
        {
            var result = demo ? (saved ?? Example(isDay)) : reuse && !repair && saved is { Message: null } ? saved
                : await candles.GetAsync(stock, unit, access, current.Token, repair);
            if (!ReferenceEquals(request, current)) return;
            if (isDay)
            {
                dayResult = result;
                if (result.Message is null) dayHistory = result.Candles;
            }
            else
            {
                minuteResult = result;
                series.MergeHistory(result.Candles);
            }
            if (!demo && result.Candles.Count > 0)
            {
                var now = candles.UtcNow;
                var tradingDate = MarketCalendarClient.DateFor(stock.Market, now);
                // A daily response can include the ongoing trading day. Minute timestamps are normalized to the start of the bar.
                var completed = result.Candles.LastOrDefault(bar => isDay
                    ? DateOnly.FromDateTime(bar.Time.DateTime) < tradingDate
                    : bar.Time.AddMinutes(1) <= now);
                if (completed is not null) stock.SetCandleReference(new(completed.Close, completed.Time, isDay));
            }
            if (IsAggregate(unit) && !demo)
            {
                var date = MarketCalendarClient.DateFor(stock.Market, candles.UtcNow);
                if (calendar is null || calendarDate != date || !reuse)
                {
                    var resultCalendar = await candles.Calendar.GetAsync(stock.Market, access, current.Token);
                    if (!ReferenceEquals(request, current)) return;
                    calendar = resultCalendar;
                    calendarDate = date;
                }
            }
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(request, current)) { request = null; RenderChart(); }
            current.Dispose();
        }
    }

    private void RenderChart()
    {
        string label = Label(interval);
        bool isDay = interval == CandleInterval.Day;
        var now = candles.UtcNow;
        var result = isDay ? dayResult : minuteResult;
        IReadOnlyList<ChartBar> bars = isDay ? dayHistory.Select(price => new ChartBar(price)).ToArray() : series.Minutes(now);
        int unclassified = 0;
        if (IsAggregate(interval))
        {
            IReadOnlyList<MarketSession> sessions = demo ? [new(DateOnly.FromDateTime(demoOrigin.DateTime), "example", demoOrigin, demoOrigin.AddHours(12))]
                : calendar?.Sessions ?? [];
            (bars, unclassified) = LiveCandleSeries.Group(bars, (int)interval, sessions, now);
        }
        var trade = latestTrade;
        decimal? price = trade?.Value ?? (stock.Price is > 0 && stock.PriceTime is not null ? stock.Price : null);
        var reference = !demo && price is null ? stock.ReferenceClose : null;
        bool recentLookup = trade is null && stock.RecentTradeLookup && price.HasValue;
        bool stale = !demo && (!connected || !receivedTrade || trade is null || now - trade.Value.Received > TimeSpan.FromSeconds(90));
        string priceLabel = reference?.Label ?? (recentLookup ? "최근 체결 조회" : "현재가");
        currentPrice.Text = $"{priceLabel}  {MoneyDisplay.Primary(price ?? reference?.Close, currency, priceLevels.Rate)}";
        nativePrice.Text = MoneyDisplay.Secondary(price ?? reference?.Close, currency, priceLevels.Rate);
        AutomationProperties.SetHelpText(currentPrice, nativePrice.Text.Trim());
        exchangeText.Text = stock.ReferenceDescription + (priceLevels.Rate is null ? "" : " · 과거 봉에도 현재 참고 환율 적용");
        lastReceipt.Text = trade is { } last
            ? $"{(stale ? "마지막 수신" : "체결 수신")} {last.Received.LocalDateTime:MM/dd HH:mm:ss} · 체결 {last.Time.LocalDateTime:HH:mm:ss} (PC 시간)"
            : price.HasValue ? $"{stock.PriceSource} · {(recentLookup ? "체결" : "시세")} {stock.PriceTime?.LocalDateTime:MM/dd HH:mm:ss} · 수신 {stock.PriceReceived?.LocalDateTime:HH:mm:ss} (PC 시간)"
            : reference is not null ? $"{reference.TimeLabel} · {stock.MissingPriceStatus} · 체결 수신 대기"
            : $"{stock.MissingPriceStatus} · 체결 수신 대기";
        plot.SetFrame(new(++revision, viewNumber, currency, isDay, demo, stale, price,
            priceLevels.Average, ChartDisplay.Build(bars, interval), priceLevels.Rise, priceLevels.Fall, priceLevels.Rate?.Rate,
            reference?.Close, recentLookup));
        ChartTrace.Log.Frame(stock.Market, stock.Symbol, label, revision, trade?.Time.ToUnixTimeMilliseconds() ?? 0,
            bars.Count > 0 ? bars[^1].Price.Time.ToUnixTimeMilliseconds() : 0, bars.Count);
        string PeriodTime(Candle price) => isDay ? price.Time.ToString("yyyy-MM-dd") : price.Time.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
        string zone = isDay ? "현지 거래일 기준" : "PC 현지 시간";
        period.Text = bars.Count == 0 ? $"{label}  ·  {zone}"
            : $"{label}  ·  {PeriodTime(bars[0].Price)} ~ {PeriodTime(bars[^1].Price)}  ·  {bars.Count}개  ·  {zone}";
        receipt.Visibility = result?.Receipt is null ? Visibility.Collapsed : Visibility.Visible;
        if (result?.Receipt is { } response)
        {
            receipt.Text = response.Describe(IsAggregate(interval) ? "1분봉 원본" : label, result.Candles.Count);
            receipt.ToolTip = response.Rejected > 0 ? response.RejectionDetails : null;
            AutomationProperties.SetHelpText(receipt, response.RejectionDetails);
        }
        string status = isDay ? "일봉 · 조회 기준" : demo ? "예시 체결 갱신"
            : connected ? receivedTrade && !stale ? "실시간 체결 갱신" : receivedTrade ? "연결됨 · 최근 90초 새 체결 없음" : "실시간 연결됨 · 첫 체결 대기"
            : wasConnected ? "연결 끊김 · 이전 봉 표시" : "실시간 체결 연결 대기";
        if (!isDay && request is not null && connected) status += " · 이력 조회 중";
        if (bars.Any(bar => bar.InProgress || bar.Partial)) status += " · 빈 몸통은 진행/미완성";
        if (unclassified > 0) status += $" · 세션 미확인 {unclassified}분 제외";
        if (bars.Count > 0 && result?.Message is { } issue) status += $" · {issue}";
        if (bars.Count > 0 && result is { Message: null, Candles.Count: 0 }) status += " · 조회 결과 0개, 기존 봉 표시";
        feed.Text = status;
        message.Text = bars.Count > 0 ? "" : request is not null ? $"{label} · 가격을 불러오는 중…" :
            result?.Message is { } problem ? $"{label} · {problem}" :
            IsAggregate(interval) && calendar?.Message is { } scheduleError ? $"{label} · {scheduleError}" :
            unclassified > 0 ? $"{label} · 확인된 세션에 속한 봉이 없습니다." : $"{label} · API에서 반환한 봉이 없습니다.";
        message.Visibility = string.IsNullOrEmpty(message.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static bool IsAggregate(CandleInterval unit) => unit != CandleInterval.Minute && unit != CandleInterval.Day;
    private static string Label(CandleInterval unit) => unit == CandleInterval.Day ? "일봉" : $"{(int)unit}분봉";

    private CandleResult Example(bool isDay)
    {
        var now = candles.UtcNow;
        var end = isDay ? new DateTimeOffset(MarketCalendarClient.DateFor(stock.Market, now).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
            : LiveCandleSeries.MinuteOf(now);
        const int count = 200;
        decimal marketBasis = stock.Market == "KR" ? 70_000 : 180;
        decimal basis = (stock.Price ?? marketBasis) / ExampleFactor(count - 1);
        var days = new DateTimeOffset[count];
        if (isDay)
        {
            for (int index = count - 1; index >= 0; index--)
            {
                while (end.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) end = end.AddDays(-1);
                days[index] = end;
                end = end.AddDays(-1);
            }
        }
        var data = new List<Candle>(count);
        decimal previous = basis;
        for (int index = 0; index < count; index++)
        {
            var time = isDay ? days[index] : end.AddMinutes(index - count + 1);
            decimal close = Math.Round(basis * ExampleFactor(index), 2);
            decimal spread = basis * (.001m + index % 5 * .00035m);
            data.Add(new(time, previous, Math.Round(Math.Max(previous, close) + spread, 2), Math.Round(Math.Min(previous, close) - spread, 2), close,
                9000 + (index * 8719 % 42000) + (index % 17 == 0 ? 55_000 : 0)));
            previous = close;
        }
        return new(data);
    }

    private static decimal ExampleFactor(int index) => 1 + (decimal)Math.Sin(index * .32) * .007m + index * .00028m;

    private void StockChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Stock.AlertText) or nameof(Stock.ReferenceDescription)) UpdateAverage();
        if (e.PropertyName == nameof(Stock.NameText)) Title = $"{stock.NameText} 차트";
        if ((e.PropertyName is nameof(Stock.PriceText) or nameof(Stock.TimeText)) && latestTrade is null) dirty = true;
    }

    private void UpdateAverage()
    {
        var next = (Average: stock.Average is > 0 ? stock.Average : null,
            Rise: PriceAlert.Boundary(stock.Average, stock.Thresholds?.RisePercent, AlertDirection.Up),
            Fall: PriceAlert.Boundary(stock.Average, stock.Thresholds?.FallPercent, AlertDirection.Down),
            Rate: stock.ReferenceRate);
        string text = next.Average.HasValue ? $"내 평단 {MoneyDisplay.Both(next.Average, currency, next.Rate)}" : "내 평단 미설정";
        if (next == priceLevels && text == cost.Text && exchangeText.Text.StartsWith(stock.ReferenceDescription, StringComparison.Ordinal)) return;
        priceLevels = next;
        cost.Text = text;
        dirty = true;
    }
}
