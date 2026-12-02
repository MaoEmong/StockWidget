using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using StockWidget;
using StockWidget.Core;

internal static class RecentPriceChecks
{
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request);
    }

    private sealed class MarketFixture(Clock clock)
    {
        internal readonly List<string> Requests = [];
        internal Func<HttpResponseMessage> Price = () => Reply("""{"result":[]}""");
        internal Func<Task<HttpResponseMessage>> Trades = () => Task.FromResult(Reply("""{"result":[]}"""));

        internal Task<HttpResponseMessage> Send(HttpRequestMessage request)
        {
            Must(request.Method == HttpMethod.Get && request.RequestUri!.Host == "recent-fixture.invalid", "non-fixture request");
            var uri = request.RequestUri!;
            Requests.Add(uri.AbsolutePath);
            if (uri.AbsolutePath == "/api/v1/stocks") return Task.FromResult(Reply(code: HttpStatusCode.BadGateway));
            Must(request.Headers.Authorization?.Parameter is "fixture-a" or "fixture-b", "snapshot did not reuse the current fixture token");
            return uri.AbsolutePath switch
            {
                "/api/v1/prices" when uri.Query == "?symbols=GAIN" => Task.FromResult(Price()),
                "/api/v1/orderbook" when uri.Query == "?symbol=GAIN" => Task.FromResult(Reply(JsonSerializer.Serialize(new { result = new
                {
                    timestamp = clock.Now, currency = "USD", bids = new[] { new { price = "14.12" } }, asks = new[] { new { price = "14.21" } }
                } }))),
                "/api/v1/trades" when uri.Query == "?symbol=GAIN&count=5" => Trades(),
                _ => throw new InvalidOperationException("Unexpected market endpoint or symbol")
            };
        }
        internal int TradeCalls => Requests.Count(path => path == "/api/v1/trades");
    }

    public static int Run(string output)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/StockWidget;component/WidgetTheme.xaml") });
        app.Startup += async (_, _) =>
        {
            try
            {
                await HttpContract();
                await WindowsFlow(Path.GetFullPath(output));
                app.Shutdown();
            }
            catch (Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); }
        };
        return app.Run();
    }

    private static async Task HttpContract()
    {
        var clock = new Clock();
        var auth = Authorization(clock);
        var fixture = new MarketFixture(clock);
        var updates = new List<QuoteUpdate>();
        var stock = new Stock { Market = "US", Symbol = "GAIN" };
        void Update(QuoteUpdate quote)
        {
            updates.Add(quote);
            if (quote.Price is decimal price)
            {
                if (quote.RecentTradeLookup) stock.Quotes.TrySeedRecentTrade(price, quote.Time);
                else stock.Quotes.Price(price, quote.Time, quote.Fresh);
            }
        }
        using var client = new TossClient("", "", [stock], _ => { }, Update, sharedAuthorization: auth, fixtureHttp: Http(fixture.Send), fixtureClock: clock);
        fixture.Price = () => QuoteEnvelope(Initial("14.15", "USD", clock.Now));
        await client.Snapshots(default);
        Must(stock.Quotes.Drain() is { Price: 14.15m, SnapshotPrice: true, RecentTradeLookup: false } && fixture.TradeCalls == 0, "a good /prices snapshot caused another request");
        foreach (var (body, diagnostic) in new (Func<HttpResponseMessage>, string)[]
        {
            (() => QuoteEnvelope(), "미제공"),
            (() => QuoteEnvelope(Initial(null, "USD", clock.Now)), "미제공"),
            (() => QuoteEnvelope(Initial("broken", "USD", clock.Now)), "검증 실패 (가격)"),
            (() => QuoteEnvelope(Initial("14.16", "KRW", clock.Now)), "검증 실패 (통화)"),
            (() => QuoteEnvelope(Initial("14.16", "USD", null)), "검증 실패 (시각)"),
            (() => QuoteEnvelope(Initial("14.16", "USD", clock.Now.ToString("yyyy-MM-ddTHH:mm:ss"))), "검증 실패 (시각)"),
            (() => Reply(code: HttpStatusCode.BadGateway), "조회 실패 (HTTP 502)")
        })
        {
            // The valid price already held by the widget must survive any subsequent failed primary lookup.
            updates.Clear();
            fixture.Price = body;
            await client.Snapshots(default);
            Must(updates.Single(quote => quote.InitialPriceStatus is not null).InitialPriceStatus == "초기 현재가 " + diagnostic &&
                stock.Quotes.HasPrice && fixture.TradeCalls == 0, "primary failure reason, price preservation or duplicate fallback");
        }
        stock.Quotes.Disconnect(clear: true);
        stock.Quotes.SetAlert(10m, 20m, null);
        fixture.Price = () => QuoteEnvelope(Initial("0", "USD", clock.Now));
        fixture.Trades = () => Task.FromResult(QuoteEnvelope(
            Recent("15", "KRW", clock.Now), Recent("16", "USD", clock.Now.AddMinutes(1)),
            Recent("14.10", "USD", clock.Now.AddSeconds(-8)), Recent("14.16", "USD", clock.Now.AddSeconds(-2)),
            Recent("15", "USD", clock.Now, "WRONG")));
        await client.Snapshots(default);
        Must(fixture.Requests.LastIndexOf("/api/v1/orderbook") < fixture.Requests.LastIndexOf("/api/v1/trades") &&
            stock.Quotes.Drain() is { Price: 14.16m, RecentTradeLookup: true, Stale: true }, "orderbook priority or latest verified trade");
        Must(stock.Quotes.SetAlert(10m, 20m, null) is null, "setting an alert over a REST trade triggered it");
        stock.Quotes.Price(14.25m, clock.Now.AddSeconds(-3), true, out bool oldAccepted);
        var hit = stock.Quotes.Price(14.26m, clock.Now.AddSeconds(-2), true, out bool tiedAccepted);
        Must(!oldAccepted && tiedAccepted && hit is { Direction: AlertDirection.Up } &&
            stock.Quotes.Drain() is { Price: 14.26m, RecentTradeLookup: false }, "older trade or same-time socket priority");
        stock.Quotes.Disconnect();
        stock.Quotes.Price(15m, clock.Now.AddSeconds(-2), false, out bool tiedSnapshot);
        Must(!tiedSnapshot, "reconnect snapshot overwrote the same-time socket trade");

        stock.Quotes.Disconnect(clear: true);
        clock.Now = clock.Now.AddMinutes(2);
        var delayed = new TaskCompletionSource<HttpResponseMessage>();
        fixture.Trades = () => delayed.Task;
        var pending = client.Snapshots(default);
        var before = fixture.TradeCalls;
        await client.Snapshots(default);
        Must(fixture.TradeCalls == before, "two concurrent fallback requests");
        stock.Quotes.Price(14.31m, clock.Now, true);
        delayed.SetResult(QuoteEnvelope(Recent("29", "USD", clock.Now)));
        await pending;
        Must(stock.Quotes.Drain() is { Price: 14.31m, RecentTradeLookup: false }, "late REST replaced a socket value");

        stock.Quotes.Disconnect(clear: true);
        clock.Now = clock.Now.AddMinutes(2);
        delayed = new();
        fixture.Trades = () => delayed.Task;
        pending = client.Snapshots(default);
        auth.Token = "fixture-b";
        delayed.SetResult(QuoteEnvelope(Recent("29", "USD", clock.Now)));
        await pending;
        Must(!stock.Quotes.HasPrice, "previous token response seeded a price");
        using (var cancel = new CancellationTokenSource())
        {
            clock.Now = clock.Now.AddMinutes(2);
            delayed = new();
            fixture.Trades = () => delayed.Task;
            pending = client.Snapshots(cancel.Token);
            cancel.Cancel(); // The same cancellation is used for socket loss, example mode, and a changed watchlist.
            delayed.SetResult(QuoteEnvelope(Recent("30", "USD", clock.Now)));
            try { await pending; } catch (OperationCanceledException) { }
            Must(!stock.Quotes.HasPrice, "cancelled connection seeded a price");
        }

        clock.Now = clock.Now.AddMinutes(2);
        fixture.Trades = () =>
        {
            var response = Reply(code: HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(75));
            return Task.FromResult(response);
        };
        await client.Snapshots(default);
        var calls = fixture.Requests.Count(path => path != "/api/v1/stocks");
        clock.Now = clock.Now.AddSeconds(70);
        using var reconnected = new TossClient("", "", [stock], _ => { }, Update, sharedAuthorization: auth, fixtureHttp: Http(fixture.Send), fixtureClock: clock);
        await reconnected.Snapshots(default);
        Must(fixture.Requests.Count(path => path != "/api/v1/stocks") == calls &&
            updates.Any(x => x.RecentTradeStatus == "최근 체결 요청 제한 (HTTP 429)"), "Retry-After not shared across reconnect");
        clock.Now = clock.Now.AddSeconds(5);
        fixture.Trades = () => Task.FromResult(QuoteEnvelope());
        await reconnected.Snapshots(default);
        var afterRetry = fixture.TradeCalls;
        await client.Snapshots(default);
        Must(afterRetry == before + 4 && fixture.TradeCalls == afterRetry, "retry boundary or per-symbol reconnect cooldown");
        Console.WriteLine("GAIN HTTP and engine: primary price, missing/invalid fields, HTTP failure, priorities, verified latest trade, no historical alert, ties, socket-first, concurrent/late responses, token/cancellation, shared Retry-After and reconnect cooldown.");
    }

    private static async Task WindowsFlow(string output)
    {
        Directory.CreateDirectory(output);
        var store = Path.GetFullPath(Path.Combine(output, "../live-ui-verification/gain-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(store);
        Environment.SetEnvironmentVariable("STOCK_WIDGET_DATA_DIR", store);
        File.WriteAllText(Path.Combine(store, "settings.json"),
            """{"UseLiveQuotes":false,"Pinned":false,"Stocks":[{"Market":"US","Symbol":"GAIN","Name":"글래드스톤 인베스트먼트","Average":14,"Thresholds":{"RisePercent":5,"FallPercent":7}}]}""");
        var clock = new Clock { Now = DateTimeOffset.UtcNow.AddMinutes(-4) };
        var auth = Authorization(clock);
        var market = new MarketFixture(clock)
        {
            Price = () => QuoteEnvelope(Initial("14.16", "USD", null))
        };
        var minute = LiveCandleSeries.MinuteOf(clock.Now);
        var traceTime = minute.AddSeconds(-35);
        var priorDay = new DateTimeOffset(clock.Now.UtcDateTime.Date.AddDays(-1), TimeSpan.Zero);
        using var exchange = new ExchangeFeed(Http(_ =>
        {
            var response = new { result = new { baseCurrency = "USD", quoteCurrency = "KRW", rate = "1325.6", validFrom = clock.Now.AddMinutes(-2), validUntil = clock.Now.AddMinutes(2) } };
            return Task.FromResult(clock.Now < minute.AddMinutes(4) ? Reply(JsonSerializer.Serialize(response)) : Reply(code: HttpStatusCode.ServiceUnavailable));
        }), clock);
        using var ranking = new RankingFeed(Http(_ => Task.FromResult(Reply("""{"result":{"rankedAt":null,"rankings":[]}}"""))), clock);
        int candleRequests = 0;
        using var candles = new CandleClient(Http(request =>
        {
            candleRequests++;
            bool daily = request.RequestUri!.Query.Contains("interval=1d");
            var rows = Enumerable.Range(0, 80).Select(i =>
            {
                var end = daily ? priorDay.AddDays(i - 79) : minute.AddMinutes(i - 78);
                decimal basePrice = 14.16m - (79 - i) * .001m;
                var formatted = basePrice.ToString(System.Globalization.CultureInfo.InvariantCulture);
                // The last minute's end is in the future. Its price must not become a completed-bar reference.
                string close = daily ? "14.05" : i == 79 ? "14.34" : i == 78 ? "14.16" : formatted;
                return new { timestamp = end, currency = "USD", openPrice = formatted, highPrice = "14.40",
                    lowPrice = "14.02", closePrice = close, volume = "10" };
            });
            return Task.FromResult(Reply(JsonSerializer.Serialize(new { result = new { candles = rows } })));
        }), clock);
        var ownedClients = new List<TossClient>();
        Action<QuoteUpdate>? socket = null;
        Stock? stock = null;
        var main = new MainWindow(async (_, state, quote, token) =>
        {
            socket = quote;
            var fixture = new TossClient("", "", [stock!], state, quote, sharedAuthorization: auth, fixtureHttp: Http(market.Send), fixtureClock: clock);
            ownedClients.Add(fixture);
            state("연결됨");
            await fixture.Snapshots(token);
            await Task.Delay(Timeout.Infinite, token);
        }, ranking, candles, exchange: exchange);
        var cards = (ListBox)main.FindName("Stocks");
        stock = (Stock)cards.Items[0];
        main.Show();
        Invoke(main, "BeginLive", auth, false);
        await Until(() => stock.TimeText.Contains("최근 체결 미제공") && stock.ReferenceRate is not null, "missing-price status or FX not applied");
        Must(stock.Price is null && stock.PriceText == "—" && candleRequests == 0 && stock.Bid == 14.12m, "opened chart history when no chart was open, or lost book on missing quote");
        Invoke(main, "ShowChart", stock, cards);
        var chart = main.OwnedWindows.OfType<ChartWindow>().Single();
        var plot = ChartChecks.Surface(chart);
        await Until(() => stock.TimeText.Contains("1분봉 종가 참고") && plot.DisplayedFrame is { Price: null, ReferencePrice: 14.16m }, "no completed GAIN candle fallback");
        Must(stock.PriceText == "18,770원" && stock.PriceNative.Contains("14.16 USD") && stock.AverageReturn is null &&
            !stock.Quotes.HasPrice && Text(chart, "ChartCurrentPrice").StartsWith("1분봉 종가 참고") &&
            Text(chart, "ChartLastTrade").Contains("초기 현재가 검증 실패 (시각)") && candleRequests == 1,
            "reference entered quote, return or mislabeled header");
        HoldingsChecks.Capture(main, Path.Combine(output, "gain-reference-small.png"));
        await WonPriceChecks.CaptureChart(chart, output, "gain-reference-chart.png");
        await chart.Choose(CandleInterval.Day);
        await Until(() => plot.DisplayedFrame is { Daily: true, ReferencePrice: 14.16m }, "daily selection lost the cached newer minute reference");
        await chart.Choose(CandleInterval.Minute);
        Invoke(main, "ToggleMode", null, new RoutedEventArgs());
        await Task.Delay(150);
        Must(stock.PriceText == "18,770원" && stock.TimeText.Contains("종가 참고"), "ticker mode lost the reference");
        HoldingsChecks.Capture(main, Path.Combine(output, "gain-reference-ticker.png"));

        // A trade from inside the last completed bar still supersedes its display-only reference.
        clock.Now = minute.AddSeconds(18);
        Publish(traceTime, "14.25");
        await Until(() => stock.Price == 14.25m && plot.DisplayedFrame is { Price: 14.25m, ReferencePrice: null }, "a later-arriving real trade within the referenced candle was incorrectly rejected");
        Must(stock.AverageReturn > 0 && Text(chart, "ChartCurrentPrice").StartsWith("현재가"), "socket price did not replace reference");
        await WonPriceChecks.CaptureChart(chart, output, "gain-live-chart.png");

        // Simulate a fresh connection with no stored price. Then deliver a same-timestamp real trade.
        clock.Now = minute.AddMinutes(2).AddSeconds(10);
        Invoke(main, "ChooseDemo");
        await Until(() => plot.DisplayedFrame is { Demo: true, ReferencePrice: null } && stock.ReferenceClose is null,
            "reference survived the change to example mode");
        market.Trades = () => Task.FromResult(QuoteEnvelope(Recent("14.18", "USD", clock.Now.AddSeconds(-3))));
        Invoke(main, "BeginLive", auth, false);
        await Until(() => stock.RecentTradeLookup && plot.DisplayedFrame is { Price: 14.18m, RecentTradeLookup: true }, "recent REST result didn't reach ticker and chart");
        await Until(() => stock.PriceText == "18,797원" && plot.DisplayedFrame?.ExchangeRate == 1325.6m, "recent REST price lost the shared FX");
        var tradeMinute = LiveCandleSeries.MinuteOf(clock.Now);
        Must(stock.TimeText.StartsWith("최근 체결 조회") && Text(chart, "ChartCurrentPrice").StartsWith("최근 체결 조회") &&
            !plot.DisplayedFrame!.Bars.Any(bar => bar.Time >= tradeMinute.ToUnixTimeSeconds()), "lookup created a running candle");
        HoldingsChecks.Capture(main, Path.Combine(output, "gain-recent-ticker.png"));
        await WonPriceChecks.CaptureChart(chart, output, "gain-recent-chart.png");
        Publish(clock.Now.AddSeconds(-3), "14.28");
        await Until(() => plot.DisplayedFrame is { Price: 14.28m, RecentTradeLookup: false } frame && frame.Bars.Last().Close == 14.28m, "same-time socket trade did not replace the recent lookup");
        clock.Now = minute.AddMinutes(6);
        await Until(() => stock.PriceText == "14.28 USD" && plot.DisplayedFrame is { ExchangeRate: null, RisePrice: 14.70m, FallPrice: 13.02m },
            "USD fallback or alert levels changed");
        await WonPriceChecks.CaptureChart(chart, output, "gain-usd-fallback.png");
        Invoke(main, "ChooseDemo");
        await Until(() => plot.DisplayedFrame is { Demo: true, ReferencePrice: null } && stock.ReferenceClose is null,
            "reference survived the change to example mode");
        var fallbackCalls = market.TradeCalls;
        auth.Token = "fixture-b";
        market.Price = () => QuoteEnvelope(Initial("14.19", "USD", clock.Now));
        Invoke(main, "BeginLive", auth, false);
        await Until(() => stock.TimeText.StartsWith("현재가 조회") && plot.DisplayedFrame is { Price: 14.19m, RecentTradeLookup: false, ReferencePrice: null },
            "normal GAIN price did not reach the card and chart");
        Must(market.TradeCalls == fallbackCalls && Text(chart, "ChartCurrentPrice").StartsWith("현재가"),
            "valid GAIN current price triggered a fallback");
        await WonPriceChecks.CaptureChart(chart, output, "gain-snapshot-chart.png");
        main.Close();
        foreach (var client in ownedClients) client.Dispose();
        Console.WriteLine($"GAIN Windows: one stock, both modes, no forced history, completed reference only, recent lookup, live precedence within the reference bar and same-time trade, KRW and USD, alerts and example reset. Isolated settings: {store}");

        void Publish(DateTimeOffset time, string price)
        {
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(Recent(price, "USD", time)));
            socket!(TossClient.ReadTrade("US", "GAIN", json.RootElement, clock.Now)!);
        }
    }

    private static TossAuthorization Authorization(Clock clock) => new("mock", "mock") { Token = "fixture-a", Expiry = clock.Now.AddHours(1) };
    private static object Initial(string? lastPrice, string currency, object? timestamp) => new { symbol = "GAIN", lastPrice, currency, timestamp };
    private static object Recent(string price, string currency, DateTimeOffset timestamp, string? symbol = null) =>
        symbol is null ? new { price, currency, timestamp, volume = "10" } : new { price, currency, timestamp, volume = "10", symbol };
    private static HttpResponseMessage QuoteEnvelope(params object[] items) => Reply(JsonSerializer.Serialize(new { result = items }));
    private static HttpResponseMessage Reply(string json = "{}", HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private static HttpClient Http(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) =>
        new(new Handler(send)) { BaseAddress = new("https://recent-fixture.invalid/") };
    private static object? Invoke(object value, string method, params object?[] args) =>
        value.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(value, args);
    private static string Text(Window window, string id) =>
        Descendants(window).OfType<TextBlock>().First(element => AutomationProperties.GetAutomationId(element) == id).Text;
    private static IEnumerable<DependencyObject> Descendants(DependencyObject element)
    {
        yield return element;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            foreach (var child in Descendants(VisualTreeHelper.GetChild(element, i))) yield return child;
    }
    private static async Task Until(Func<bool> ready, string message)
    {
        for (int attempt = 0; attempt < 125; attempt++)
        {
            if (ready()) return;
            await Task.Delay(30);
        }
        throw new InvalidOperationException(message);
    }
    private static void Must(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
