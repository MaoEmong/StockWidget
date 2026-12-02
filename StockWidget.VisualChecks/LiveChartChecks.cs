using System.IO;
using System.Diagnostics.Tracing;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using StockWidget;

internal static class LiveChartChecks
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.Parse("2026-12-02T14:43:40Z");
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class HttpFixture(Func<Uri, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Require(request.Method == HttpMethod.Get && request.Headers.Authorization?.Scheme == "Bearer", "new auth or missing existing token");
            return reply(request.RequestUri!);
        }
    }

    private sealed class ChartEvents : EventListener
    {
        private readonly List<string> seen = [];
        public bool Saw(string value) => seen.Contains(value);
        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "StockWidget-Chart") EnableEvents(source, EventLevel.LogAlways);
        }
        protected override void OnEventWritten(EventWrittenEventArgs args)
        {
            if (args.EventSource.Name == "StockWidget-Chart") seen.Add(args.EventName == "Tick" ? (string)args.Payload![0]! : args.EventName!);
        }
    }

    public static int Run(string output)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/StockWidget;component/WidgetTheme.xaml") });
        app.Startup += async (_, _) =>
        {
            try { CheckSeries(); CheckStudies(); await CheckWidget(output); app.Shutdown(); }
            catch (Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); }
        };
        return app.Run();
    }

    private static void CheckSeries()
    {
        var koreaStart = DateTimeOffset.Parse("2026-12-02T09:00:00+09:00");
        var usStart = DateTimeOffset.Parse("2026-07-10T22:30:00+09:00");
        Require(MarketCalendarClient.DateFor("US", DateTimeOffset.Parse("2026-07-11T05:20:00+09:00")) == new DateOnly(2026, 7, 10), "US summer local trading date");
        Require(MarketCalendarClient.DateFor("US", DateTimeOffset.Parse("2026-12-02T04:30:00Z")) == new DateOnly(2026, 12, 1), "US winter local trading date");
        foreach (var (market, currency, start) in new[] { ("KR", "KRW", koreaStart), ("US", "USD", usStart) })
        {
            var date = new DateOnly(start.Year, start.Month, start.Day);
            using var sample = JsonDocument.Parse(JsonSerializer.Serialize(new { timestamp = start.AddSeconds(2), currency, price = "101.25", volume = "8" }));
            Require(TossClient.ReadTrade(market, market == "US" ? "AAPL" : "005930", sample.RootElement, start.AddSeconds(2)) is { Price: 101.25m } incoming &&
                incoming.ChartCurrency == currency && incoming.Time == start.AddSeconds(2), "official WS trade shape or offset rejected");
            using var json = JsonDocument.Parse(Calendar(market, date, start, start.AddMinutes(61)));
            var schedule = MarketCalendarClient.Parse(json.RootElement.GetProperty("result"), market, date);
            Require(schedule.Sessions.Single().Start == start, "official calendar shape or offset rejected");
            var series = new LiveCandleSeries(currency);
            series.SetConnection(1, true, start);
            Require(series.Trade(1, start.AddSeconds(10), 105, currency, start.AddSeconds(20)), "first trade");
            Require(!series.Trade(1, start.AddSeconds(10), 105, currency, start.AddSeconds(20)) &&
                !series.Trade(1, start.AddSeconds(9), 199, currency, start.AddSeconds(20)) &&
                !series.Trade(1, start.AddSeconds(12), 200, "???", start.AddSeconds(20)), "duplicate, reversed or wrong currency");
            Require(series.Trade(1, start.AddSeconds(15), 108, currency, start.AddSeconds(20)) &&
                series.Trade(1, start.AddSeconds(15), 102, currency, start.AddSeconds(20)) &&
                !series.Trade(1, start.AddSeconds(15), 108, currency, start.AddSeconds(20)), "tied timestamps");
            series.MergeHistory([new(start, 100, 106, 99, 103)]);
            var pending = series.Minutes(start.AddSeconds(30)).Single();
            Require(pending is { Price: { Open: 100, High: 108, Low: 99, Close: 102 }, InProgress: true }, "late REST rolled back known trades");
            Require(series.Minutes(start.AddMinutes(1)).Count == 1, "timer created a candle without a trade");
            series.SetConnection(2, false, start.AddMinutes(1));
            series.SetConnection(3, true, start.AddMinutes(3).AddSeconds(10));
            Require(!series.Trade(1, start.AddMinutes(3), 500, currency, start.AddMinutes(4)) &&
                series.Trade(3, start.AddMinutes(3).AddSeconds(12), 112, currency, start.AddMinutes(4)), "old session or recovery");
            var recovered = series.Minutes(start.AddMinutes(4));
            Require(recovered.Count == 2 && recovered[^1].Partial, "gap was filled synthetically or lost missed-start marker");

            var minutes = Enumerable.Range(0, 62).Where(i => i != 2).Select(i => new ChartBar(
                new(start.AddMinutes(i), 100 + i, 102 + i, 99 + i, 101 + i))).ToArray();
            foreach (int width in new[] { 3, 5, 10, 15, 30 })
            {
                var combined = LiveCandleSeries.Group(minutes, width, schedule.Sessions, start.AddHours(2));
                Require(combined is { Unclassified: 1 } && combined.Bars[0] is { Partial: true, Price: { Open: 100, Low: 99 } } &&
                    combined.Bars[0].Price.Close == 100 + (width == 3 ? 2 : width) && combined.Bars[^1].Partial,
                    $"{market} {width}m aggregation, missing bar or shortened session boundary");
            }
            using var holiday = JsonDocument.Parse(JsonSerializer.Serialize(new { today = new { date = date.ToString("yyyy-MM-dd"), integrated = (object?)null } }));
            Require(MarketCalendarClient.Parse(holiday.RootElement, market, date).Sessions.Count == 0, "holiday fabricated a session");
            var overlap = new[] { schedule.Sessions[0], schedule.Sessions[0] with { Name = "conflicting" } };
            Require(LiveCandleSeries.Group(minutes, 5, overlap, start.AddHours(2)).Bars.Count == 0, "ambiguous session was selected");
        }
        Console.WriteLine("Live bars passed: KR/US clocks, DST, interval OHLC, gaps/holidays, partial/overlap, REST vs ticks, ties, currency and old stream epochs.");
    }

    private static async Task CheckWidget(string output)
    {
        using var events = new ChartEvents();
        var clock = new Clock();
        var store = Path.Combine(Path.GetFullPath(output), "../live-ui-verification/live-chart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(store);
        File.WriteAllText(Path.Combine(store, "settings.json"), """{"Pinned":false,"UseLiveQuotes":true,"Stocks":[{"Market":"US","Symbol":"AAPL","Name":"애플","Average":100}]}""");
        Environment.SetEnvironmentVariable("STOCK_WIDGET_DATA_DIR", store);
        SecretStore.Write(store, "fixture-id", "fixture-key");
        var initial = new TaskCompletionSource<HttpResponseMessage>();
        int minutes = 0, daily = 0, calendars = 0, sockets = 0;
        var fixture = new HttpFixture(uri =>
        {
            if (uri.AbsolutePath.EndsWith("/market-calendar/US"))
            {
                calendars++;
                Require(uri.Query == "?date=2026-12-02", "calendar date parameter");
                return Task.FromResult(Raw(Calendar("US", new(2026, 12, 2), new DateTimeOffset(clock.Now.UtcDateTime.Date.AddHours(14).AddMinutes(30)),
                    new DateTimeOffset(clock.Now.UtcDateTime.Date.AddHours(21)), envelope: true)));
            }
            Require(uri.AbsolutePath == "/api/v1/candles" && uri.Query.Contains("symbol=AAPL") && uri.Query.Contains("adjusted=false"), "chart made an unexpected request");
            if (uri.Query.Contains("interval=1d"))
            {
                daily++;
                return Task.FromResult(Candles([new(new DateTimeOffset(clock.Now.UtcDateTime.Date), 95, 107, 94, 104)]));
            }
            minutes++;
            return minutes == 1 ? initial.Task : Task.FromResult(Candles([new(DateTimeOffset.Parse("2026-12-02T14:44:00Z"), 103, 106, 102, 103)]));
        });
        using var candleClient = new CandleClient(new HttpClient(fixture) { BaseAddress = new("https://fixture.invalid/") }, clock);
        using var ranking = new RankingFeed(new HttpClient(new HttpFixture(_ => Task.FromResult(Raw("""{"result":{"rankedAt":null,"rankings":[]}}"""))))
        { BaseAddress = new("https://fixture.invalid/") }, clock);
        Action<string>? status = null;
        Action<QuoteUpdate>? publish = null;
        var window = new MainWindow(async (_, onStatus, onQuote, token) =>
        {
            sockets++;
            status = onStatus;
            publish = onQuote;
            await Task.Delay(Timeout.Infinite, token);
        }, ranking, candleClient);
        window.Show();
        await Settle();
        var authorization = Field<TossAuthorization>(window, "authorization");
        authorization.Token = "existing-fixture-token";
        authorization.Expiry = clock.Now.AddHours(1);
        status!("연결됨");
        var stocks = (ListBox)window.FindName("Stocks");
        typeof(MainWindow).GetMethod("ShowChart", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [stocks.Items[0], stocks]);
        var chart = window.OwnedWindows.OfType<ChartWindow>().Single();
        Require(minutes == 1, "first history request not started");
        void Trade(string stamp, decimal price)
        {
            using var item = JsonDocument.Parse(JsonSerializer.Serialize(new { timestamp = stamp, price = Invariant(price), currency = "USD", volume = "8" }));
            publish!(TossClient.ReadTrade("US", "AAPL", item.RootElement, DateTimeOffset.Parse(stamp))!);
        }
        Trade("2026-12-02T14:43:25Z", 106);
        Require(Field<LiveCandleSeries>(chart, "series").Minutes(clock.Now).Single().Price.Close == 106, "initial HTTP blocked live trade");
        initial.SetResult(Candles([new(DateTimeOffset.Parse("2026-12-02T14:43:00Z"), 100, 104, 99, 101, 25)]));
        for (int attempt = 0; attempt < 20 && Field<LiveCandleSeries>(chart, "series").Minutes(clock.Now).Single().Price.Open != 100; attempt++)
            await Task.Delay(20);
        Require(Field<LiveCandleSeries>(chart, "series").Minutes(clock.Now).Single().Price is { Open: 100, Close: 106 }, "initial HTTP did not merge or replaced newer close");
        var surface = ChartChecks.Surface(chart);
        Trade("2026-12-02T14:43:30Z", 107);
        await Task.Delay(210);
        await ChartChecks.WaitForPaint(chart);
        Require(Text(chart, "ChartCurrentPrice").Contains("107.00 USD") && Text(chart, "ChartLastTrade").Contains("체결 수신") &&
            surface.DisplayedFrame is { Price: 107 } && surface.DisplayedFrame.Bars.Single() is { Close: 107, Volume: 25 },
            "same-minute trade did not move current price, receipt, and rendered candle together");
        await ChartChecks.Capture(chart, Path.GetFullPath(output), "mock-same-minute.png");
        Require(ChartChecks.HasCurrentPriceLabel(Path.GetFullPath(Path.Combine(output, "mock-same-minute.png"))), "same-minute right-axis price label did not render");
        clock.Now = clock.Now.AddMinutes(1);
        Trade("2026-12-02T14:44:04Z", 108);
        await Task.Delay(210);
        await ChartChecks.WaitForPaint(chart);
        Require(surface.DisplayedFrame is { Price: 108 } && surface.DisplayedFrame.Bars.Count == 2 && surface.DisplayedFrame.Bars[^1] is { Close: 108, Volume: null } &&
            Text(chart, "ChartCurrentPrice").Contains("108.00 USD") && minutes == 1, "first trade of the next minute required refresh or fabricated volume");
        await ChartChecks.Capture(chart, Path.GetFullPath(output), "mock-next-minute.png");
        Require(ChartChecks.HasCurrentPriceLabel(Path.GetFullPath(Path.Combine(output, "mock-next-minute.png"))), "next-minute right-axis price label did not render");

        status("재연결 중 · 검사");
        clock.Now = clock.Now.AddMinutes(2);
        await Task.Delay(200);
        Require(Text(chart, "ChartFeed").Contains("연결 끊김"), "disconnection not visible");
        Trade("2026-12-02T14:46:01Z", 999);
        status("연결됨");
        await Settle();
        Trade("2026-12-02T14:46:12Z", 109);
        var series = Field<LiveCandleSeries>(chart, "series");
        Require(minutes == 2 && series.Minutes(clock.Now).Select(bar => bar.Price.Close).SequenceEqual([107m, 108m, 109m]),
            "one repair, safe gap, and resumed latest quote");
        foreach (var unit in new[] { CandleInterval.Three, CandleInterval.Five, CandleInterval.Ten, CandleInterval.Fifteen, CandleInterval.Thirty })
        {
            await chart.Choose(unit);
            await Settle();
            Require(Text(chart, "ChartPeriod").StartsWith($"{(int)unit}분봉") && Text(chart, "ChartFeed").Contains("빈 몸통"), "aggregated mode not shown");
        }
        Require(calendars == 1 && minutes == 2, "interval switches duplicated REST or calendar requests");
        await chart.Choose(CandleInterval.Day);
        await Settle();
        Trade("2026-12-02T14:46:20Z", 120);
        await Task.Delay(190);
        Require(daily == 1 && Text(chart, "ChartFeed").Contains("조회 기준") && Field<IReadOnlyList<Candle>>(chart, "dayHistory").Single().Close == 104 &&
            Text(chart, "ChartAverage").Contains("100"), "unverified daily series was live-mutated or cost lost");
        await chart.Choose(CandleInterval.Minute);
        await Settle();
        await ChartChecks.Capture(chart, Path.GetFullPath(output), "mock-live-minute.png");
        string readout = await surface.Browser!.ExecuteScriptAsync("document.getElementById('ohlc').textContent");
        Require(JsonSerializer.Deserialize<string>(readout)?.Contains("종가 120.00") == true, "live frame browser OHLC did not update");
        string resources = await surface.Browser.ExecuteScriptAsync("performance.getEntriesByType('resource').map(entry => entry.name)");
        Require(JsonSerializer.Deserialize<string[]>(resources) is { Length: >= 3 } local &&
            local.All(url => url.StartsWith("https://stockwidget-chart.example/", StringComparison.Ordinal)), "chart requested external assets");
        Require(events.Saw("wire") && events.Saw("route") && events.Saw("candle") && events.Saw("Frame") && events.Saw("presented"),
            "trace provider did not receive the wire, routing, candle and browser stages");
        chart.Close();
        Trade("2026-12-02T14:46:30Z", 125);
        Require(sockets == 1 && minutes == 2 && window.OwnedWindows.OfType<ChartWindow>().Count() == 0,
            "chart opened a new socket, requested more history, or stayed subscribed after closing");
        window.Close();
        Console.WriteLine($"Widget HTTP/stream mock passed: official trade shape, same-minute price/OHLC/REST volume, next candle without refresh, late REST, recovery once, all seven units, daily snapshot, local-only assets, EventSource stages, average and closure. Fixture {store}.");
    }

    private static void CheckStudies()
    {
        var origin = DateTimeOffset.Parse("2026-12-02T14:00:00Z");
        ChartBar At(int minute) => new(new(origin.AddMinutes(minute), 100, 104 + minute, 99, 100 + minute, 20));
        var history = Enumerable.Range(0, 120).Select(At).ToArray();
        var rows = ChartDisplay.Build([..history, At(121), At(122) with { InProgress = true }], CandleInterval.Minute);
        Require(rows[3].Ma!.All(value => value is null) && rows[4].Ma![0] == 102 && rows[119].Ma![3] == 159.5m &&
            rows[120].Open is null && rows[121].Ma!.All(value => value is null) && rows[122].Running, "moving average spans a gap or short history");
        var sessions = new[] { new MarketSession(new(2026, 12, 2), "fixture", origin, origin.AddHours(5)) };
        var grouped = LiveCandleSeries.Group([At(0), At(1), At(2), At(3), At(5)], 3, sessions, origin.AddHours(1));
        Require(grouped.Bars[0].Price.Volume == 60 && grouped.Bars[1] is { Partial: true, Price.Volume: null }, "partial interval shows invented volume");
        Console.WriteLine("Studies passed: MA needs 5/20/60/120 valid consecutive bars; gaps reset the window; official aggregate volume requires every constituent.");
    }

    private static string Calendar(string market, DateOnly date, DateTimeOffset start, DateTimeOffset end, bool envelope = true)
    {
        object session = new { startTime = start, endTime = end };
        object today = market == "KR" ? new { date = date.ToString("yyyy-MM-dd"), integrated = new { regularMarket = session } }
            : new { date = date.ToString("yyyy-MM-dd"), regularMarket = session };
        return JsonSerializer.Serialize(envelope ? new { result = new { today } } : (object)new { today });
    }

    private static HttpResponseMessage Candles(Candle[] candles) => Raw(JsonSerializer.Serialize(new { result = new { candles = candles.Select(price => new
    {
        timestamp = price.Time.TimeOfDay == TimeSpan.Zero ? price.Time : price.Time.AddMinutes(1), currency = "USD",
        openPrice = Invariant(price.Open), highPrice = Invariant(price.High), lowPrice = Invariant(price.Low), closePrice = Invariant(price.Close),
        volume = price.Volume is { } volume ? Invariant(volume) : null
    }) } }));
    private static string Invariant(decimal x) => x.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static HttpResponseMessage Raw(string data) => new(HttpStatusCode.OK) { Content = new StringContent(data, Encoding.UTF8, "application/json") };
    private static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;
    private static DispatcherOperation Settle() => Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    private static string Text(ChartWindow chart, string id) => Elements(chart).OfType<TextBlock>().Single(block => AutomationProperties.GetAutomationId(block) == id).Text;
    private static IEnumerable<DependencyObject> Elements(DependencyObject element)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in Elements(child)) yield return descendant;
        }
    }
    private static void Require(bool condition, string context) { if (!condition) throw new InvalidOperationException(context); }
}
