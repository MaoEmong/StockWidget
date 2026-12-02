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
using System.Windows.Media.Imaging;
using StockWidget;
using StockWidget.Core;

internal static class WonPriceChecks
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request);
    }

    private static HttpClient Http(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) =>
        new(new Handler(send)) { BaseAddress = new("https://won-fixture.invalid/") };

    private static HttpResponseMessage Reply(string json = "{}", HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string Fx(DateTimeOffset from, DateTimeOffset until, string rate = "1380.5", string quoteCurrency = "KRW") =>
        JsonSerializer.Serialize(new { result = new { baseCurrency = "USD", quoteCurrency, rate, midRate = "1375", validFrom = from, validUntil = until } });

    public static int Run(string output)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/StockWidget;component/WidgetTheme.xaml") });
        app.Startup += async (_, _) =>
        {
            try { await ExchangeContract(); await SnapshotContract(); await WindowsFlow(Path.GetFullPath(output)); app.Shutdown(); }
            catch (Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); }
        };
        return app.Run();
    }

    private static async Task ExchangeContract()
    {
        var clock = new Clock(DateTimeOffset.UtcNow);
        var delayed = new TaskCompletionSource<HttpResponseMessage>();
        Task<HttpResponseMessage>? hold = delayed.Task;
        string payload = Fx(clock.Now.AddSeconds(-5), clock.Now.AddSeconds(30));
        HttpStatusCode code = HttpStatusCode.OK;
        int calls = 0;
        using var feed = new ExchangeFeed(Http(request =>
        {
            Must(request.Method == HttpMethod.Get && request.RequestUri!.PathAndQuery ==
                "/api/v1/exchange-rate?baseCurrency=USD&quoteCurrency=KRW" &&
                request.Headers.Authorization?.Parameter is "fixture-before" or "fixture-after", "FX method, currency pair or reused token");
            calls++;
            var response = Reply(payload, code);
            if (code == HttpStatusCode.TooManyRequests) response.Headers.RetryAfter = new(TimeSpan.FromSeconds(45));
            return hold ?? Task.FromResult(response);
        }), clock);
        await feed.RefreshAsync();
        Must(calls == 0, "no token must do no HTTP");
        feed.SetAccess(new("fixture-before", clock.Now.AddHours(1)));
        var slow = feed.RefreshAsync();
        await feed.RefreshAsync();
        Must(calls == 1, "concurrent refresh emitted a second request");
        feed.SetAccess(new("fixture-after", clock.Now.AddHours(1)));
        hold = null;
        delayed.SetResult(Reply(Fx(clock.Now, clock.Now.AddMinutes(1), "1000")));
        await slow;
        Must(feed.Rate is null, "previous token response accepted");
        await feed.RefreshAsync();
        Must(feed.Rate is { Rate: 1380.5m } && calls == 2 &&
            MoneyDisplay.Both(100, "USD", feed.Rate) == "138,050원 (100.00 USD)" &&
            MoneyDisplay.Both(100, "KRW", feed.Rate) == "100원", "official rate must be used and domestic must not be converted");
        var expires = feed.Rate!.Until;
        clock.Now = expires;
        Must(feed.Rate is null, "expired rate should disappear even before next HTTP");
        foreach (var invalid in new Func<string>[] {
            () => Fx(clock.Now, clock.Now.AddMinutes(1), "0"),
            () => Fx(clock.Now, clock.Now.AddMinutes(1), quoteCurrency: "USD"),
            () => Fx(clock.Now.AddSeconds(1), clock.Now.AddMinutes(1)),
            () => Fx(clock.Now.AddMinutes(-1), clock.Now),
            () => Fx(clock.Now, clock.Now.AddMinutes(1)).Replace("+00:00", "", StringComparison.Ordinal)
        })
        {
            payload = invalid();
            await feed.RefreshAsync();
            Must(feed.Rate is null && MoneyDisplay.Primary(100, "USD", feed.Rate) == "100.00 USD", "invalid FX must use USD");
            clock.Now = clock.Now.AddSeconds(15);
        }
        code = HttpStatusCode.TooManyRequests;
        await feed.RefreshAsync();
        var limited = calls;
        clock.Now = clock.Now.AddSeconds(44);
        await feed.RefreshAsync();
        Must(calls == limited && feed.Description.Contains("제한"), "FX Retry-After ignored");
        clock.Now = clock.Now.AddSeconds(1);
        code = HttpStatusCode.ServiceUnavailable;
        await feed.RefreshAsync();
        Must(calls == limited + 1 && feed.Description.Contains("실패"), "HTTP 503 should use fallback");
        clock.Now = clock.Now.AddSeconds(15);
        code = HttpStatusCode.Unauthorized;
        await feed.RefreshAsync();
        clock.Now = clock.Now.AddMinutes(1);
        await feed.RefreshAsync();
        Must(calls == limited + 2 && feed.Description.Contains("인증"), "blocked token retried");
        Console.WriteLine("FX HTTP: shared GET, token change, expiry, malformed pair/rate/window, USD fallback, 429/Retry-After, 503, 401.");
    }

    private static async Task SnapshotContract()
    {
        var now = DateTimeOffset.UtcNow;
        var updates = new List<QuoteUpdate>();
        var onlyUs = new Stock { Market = "US", Symbol = "AAPL", Average = 100 };
        var quote = new QuoteAccumulator();
        var noMetadata = new TaskCompletionSource<HttpResponseMessage>();
        string Price(string symbol, object? time, string value, string currency) =>
            JsonSerializer.Serialize(new { symbol, timestamp = time, lastPrice = value, currency });
        string Envelope(params string[] items) => "{\"result\":[" + string.Join(",", items) + "]}";
        string prices = Envelope(Price("WRONG", now, "200", "USD"), Price("AAPL", now, "500", "KRW"),
            Price("AAPL", now.AddMinutes(1), "250", "USD"), Price("AAPL", null, "99", "USD"),
            Price("AAPL", now.AddSeconds(-10), "101", "USD"), Price("AAPL", now, "0", "USD"));
        using var client = new TossClient("", "", [onlyUs], _ => { }, update =>
        {
            updates.Add(update);
            if (update.Price is { } price) quote.Price(price, update.Time, update.Fresh);
            if (update.Bid.HasValue || update.Ask.HasValue) quote.Book(update.Bid, update.Ask, update.Time, update.Fresh);
        }, fixtureHttp: Http(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/prices" => Task.FromResult(Reply(prices)),
            "/api/v1/stocks" => noMetadata.Task,
            "/api/v1/orderbook" => Task.FromResult(Reply(JsonSerializer.Serialize(new { result = new
            {
                timestamp = now, currency = "USD",
                bids = new[] { new { price = "99" }, new { price = "100" }, new { price = "bad" } },
                asks = new[] { new { price = "105" }, new { price = "102" } }
            } }))),
            _ => throw new InvalidOperationException("Unknown snapshot endpoint")
        }));
        var read = client.Snapshots(default);
        Must(!read.IsCompleted && quote.Drain() is { Price: 101, Bid: 100, Ask: 102, SnapshotPrice: true }, "US-only valid price/book blocked behind metadata");
        var live = Trade("US", "AAPL", "USD", now, "105");
        Must(live is { Price: 105 } && Trade("US", "AAPL", "KRW", now, "110") is null &&
            Trade("US", "AAPL", "USD", now, "0") is null, "WS trade validation");
        quote.Price(live!.Price!.Value, live.Time, live.Fresh);
        noMetadata.SetResult(Reply(code: HttpStatusCode.BadGateway));
        await read;
        await client.Snapshots(default);
        Must(quote.Drain() is { Price: 105, SnapshotPrice: false }, "slow REST overwrote a newer trade");
        quote.Disconnect();
        quote.Book(10, 11, now.AddSeconds(-1), false);
        Must(quote.Drain() is { Bid: 100, Ask: 102 }, "older book overwrote after reconnect");
        prices = Envelope(Price("AAPL", now.ToString("yyyy-MM-ddTHH:mm:ss"), "103", "USD"));
        await client.Snapshots(default);
        Must(updates[^2].InitialPriceStatus?.Contains("검증 실패") == true, "missing offset accepted by REST");
        Console.WriteLine("Market HTTP and WS payloads: US-only snapshot independent of metadata failure, bid/ask, symbol/currency/time/price validation, current live price precedence.");
    }

    private static QuoteUpdate? Trade(string market, string symbol, string currency, DateTimeOffset time, string price)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new { timestamp = time, currency, price }));
        return TossClient.ReadTrade(market, symbol, document.RootElement, time);
    }

    private static async Task WindowsFlow(string output)
    {
        var store = Path.GetFullPath(Path.Combine(output, "../live-ui-verification/won-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(store);
        Environment.SetEnvironmentVariable("STOCK_WIDGET_DATA_DIR", store);
        File.WriteAllText(Path.Combine(store, "settings.json"), """{"UseLiveQuotes":false,"Pinned":false,"Stocks":[{"Market":"US","Symbol":"AAPL","Name":"애플","Average":100,"Thresholds":{"RisePercent":5,"FallPercent":7}},{"Market":"KR","Symbol":"005930","Name":"삼성전자","Average":64000}]}""");
        int opens = 0, calls = 0;
        var clock = new Clock(DateTimeOffset.UtcNow);
        var candleTime = LiveCandleSeries.MinuteOf(clock.Now).AddMinutes(-2);
        using var exchange = new ExchangeFeed(Http(_ =>
        {
            calls++;
            return Task.FromResult(calls == 1 ? Reply(Fx(clock.Now.AddSeconds(-3), clock.Now.AddMinutes(1))) : Reply(code: HttpStatusCode.ServiceUnavailable));
        }), clock);
        using var ranking = new RankingFeed(Http(_ => Task.FromResult(Reply("""{"result":{"rankedAt":null,"rankings":[]}}"""))), clock);
        using var candles = new CandleClient(Http(request =>
        {
            bool daily = request.RequestUri!.Query.Contains("interval=1d");
            string Number(decimal value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            decimal Close(int index) => 97 + index * .09m + (decimal)Math.Sin(index * (daily ? .19 : .25)) * 1.7m;
            var rows = Enumerable.Range(0, 80).Select(i =>
            {
                decimal open = Close(i - 1);
                decimal close = Close(i);
                return new
                {
                    timestamp = daily ? new DateTimeOffset(clock.Now.UtcDateTime.Date, TimeSpan.Zero).AddDays(i - 80) : candleTime.AddMinutes(i - 78),
                    currency = "USD", openPrice = Number(open), highPrice = Number(Math.Max(open, close) + .2m + i % 5 * .1m),
                    lowPrice = Number(Math.Min(open, close) - .2m - i % 4 * .1m), closePrice = Number(close), volume = Number(130 + i % 7 * 8)
                };
            });
            return Task.FromResult(Reply(JsonSerializer.Serialize(new { result = new { candles = rows } })));
        }), clock);
        using var holdings = new HoldingsClient(Http(request => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("accounts")
            ? Reply("""{"result":[{"accountSeq":9,"accountType":"BROKERAGE","accountNo":"0000000009876"}]}""")
            : Reply("""{"result":{"items":[{"marketCountry":"US","symbol":"AAPL","name":"애플","quantity":"1.25","currency":"USD","averagePurchasePrice":"110"}]}}"""))));

        Action<QuoteUpdate>? stream = null;
        var widget = new MainWindow(async (_, setStatus, publish, token) =>
        {
            opens++;
            stream = publish;
            setStatus("연결됨");
            publish(new("US", "AAPL", 101m, null, null, clock.Now.AddSeconds(-5), false));
            publish(new("US", "AAPL", null, 104m, 106m, clock.Now, true));
            publish(new("KR", "005930", 72100m, null, null, clock.Now, true));
            await Task.Delay(Timeout.Infinite, token);
        }, ranking, candles, holdings, exchange);
        widget.Show();
        var auth = new TossAuthorization("fixture", "fixture") { Token = "fixture-ui", Expiry = DateTimeOffset.UtcNow.AddHours(4) };
        Invoke(widget, "BeginLive", auth, false);
        var cards = (ListBox)widget.FindName("Stocks");
        var us = (Stock)cards.Items[0];
        var kr = (Stock)cards.Items[1];
        await Until(() => us.PriceText == "139,431원" && kr.PriceText == "72,100원", "KRW primary in both markets");
        Must(us.PriceNative.Contains("101.00 USD") && us.BidText == "매수 143,572원" && us.AskText == "매도 146,333원" &&
            us.PriceSource.Contains("첫 체결 대기") && kr.PriceNative == "" && us.BookText.Contains("참고 환율"), "card book, source or USD secondary");
        Directory.CreateDirectory(output);
        HoldingsChecks.Capture(widget, Path.Combine(output, "won-compact.png"));

        var chart = OpenChart(widget, cards, us);
        var plot = ChartChecks.Surface(chart);
        await ChartChecks.WaitForPaint(chart);
        await Until(() => plot.DisplayedFrame is { Price: 101, RisePrice: 105, FallPrice: 93, ExchangeRate: 1380.5m }, "initial native levels and FX");
        Must((await Text(plot, "levels")).Contains("상승 알림가 144,953원 (105.00 USD)") &&
            (await Text(plot, "levels")).Contains("하락 알림가 128,387원 (93.00 USD)") &&
            (await Text(plot, "ohlc")).Contains("USD"), "WebView legend/OHLC is missing won or native prices");
        stream!(Trade("US", "AAPL", "USD", clock.Now, "103")!);
        await Until(() => us.Price is 103 && plot.DisplayedFrame is { Price: 103 } frame && frame.Bars[^1].Close == 103,
            "new USD trade didn't update the KRW card and running bar together");
        await CaptureChart(chart, output, "won-chart-minute.png");
        stream(Trade("US", "AAPL", "USD", clock.Now.AddMilliseconds(1), "101")!);
        await Until(() => us.Price is 101 && plot.DisplayedFrame?.Price == 101, "fixture price didn't return to the overlapping level");
        await chart.Choose(CandleInterval.Day);
        await ChartChecks.WaitForPaint(chart);
        Must(plot.DisplayedFrame is { Daily: true, Bars.Count: 80, RisePrice: 105 }, "daily price levels not populated");
        Invoke(widget, "SaveAlert", us, "100", "5", "");
        await Until(() => plot.DisplayedFrame is { Daily: true, RisePrice: 105, FallPrice: null }, "disabled direction in opened day chart");
        Invoke(widget, "SaveAlert", us, "100", "5", "110");
        await Until(() => us.Thresholds?.FallPercent == 110, "fall settings were not saved");
        Must(PriceAlert.Boundary(100, 110, AlertDirection.Down) is null, "nonpositive alert price");
        Invoke(widget, "SaveAlert", us, "101", "5", "7");
        await Until(() => plot.DisplayedFrame is { Average: 101, RisePrice: 106.05m, FallPrice: 93.93m }, "saved amount was not applied immediately");
        Must((await Text(plot, "levels")).Contains("현재가") && (await Text(plot, "levels")).Contains("내 평단"), "overlapping values lost their legend");
        Invoke(widget, "ShowHoldings", cards);
        var import = widget.OwnedWindows.OfType<HoldingsWindow>().Single();
        var rows = Find<ListBox>(import, "HoldingsRows");
        await Until(() => rows.Items.Count == 1, "holdings mock didn't load");
        var row = (HoldingReview)rows.Items[0];
        Must(row.Details.Contains("151,855원 (110.00 USD)") && row.Details.Contains("1.25"), "holdings reference display or quantity");
        HoldingsChecks.Capture(import, Path.Combine(output, "won-holdings.png"));
        row.Selected = row.Replace = true;
        Must(widget.ApplyHoldings(new(Field<long>(widget, "chartEpoch"), auth.Token!, auth.Expiry), [row]) is null, "holdings save");
        await Until(() => plot.DisplayedFrame is { Daily: true, Average: 110, RisePrice: 115.5m, FallPrice: 102.3m }, "holdings update did not reach running chart");
        Must(us.Thresholds == new AlertThresholds(5, 7) && opens == 1, "holdings FX changed alert thresholds or restarted socket");
        import.Close();
        Invoke(widget, "ClearAverage", us);
        await Until(() => plot.DisplayedFrame is { Average: null, RisePrice: null, FallPrice: null }, "clearing average left old chart lines");
        Invoke(widget, "SaveAlert", us, "100", "5", "7");
        chart.Close();

        Invoke(widget, "ToggleMode", null, new RoutedEventArgs());
        await Task.Delay(120);
        Must(us.PriceText == "139,431원" && calls == 1, "second mode created another FX request");
        HoldingsChecks.Capture(widget, Path.Combine(output, "won-ticker.png"));
        chart = OpenChart(widget, cards, us);
        await chart.Choose(CandleInterval.Day);
        await ChartChecks.WaitForPaint(chart);
        await CaptureChart(chart, output, "won-chart-day.png");
        var fallbackPlot = ChartChecks.Surface(chart);
        clock.Now = clock.Now.AddMinutes(1);
        await Until(() => us.PriceText == "101.00 USD" && fallbackPlot.DisplayedFrame is { ExchangeRate: null, RisePrice: 105, FallPrice: 93 }, "expired/failed FX didn't restore native prices");
        await ChartChecks.WaitForPaint(chart);
        Must((await Text(fallbackPlot, "levels")).Contains("상승 알림가 105.00 USD") && kr.PriceText == "72,100원", "axis legend fallback or domestic conversion");
        await CaptureChart(chart, output, "usd-fallback.png");
        widget.Close();
        Console.WriteLine("Windows UI: two modes, USD secondary, expiry/fallback, intraday/day, 105/93, disabled/invalid targets, prices sharing a level, settings and holdings update, cleared average, shared FX with one quote stream.");
        Console.WriteLine($"Isolated settings: {store}");
    }

    private static ChartWindow OpenChart(MainWindow widget, ListBox cards, Stock stock)
    {
        Invoke(widget, "ShowChart", stock, cards);
        return widget.OwnedWindows.OfType<ChartWindow>().Single();
    }

    internal static async Task CaptureChart(ChartWindow window, string output, string file)
    {
        await ChartChecks.WaitForPaint(window);
        window.UpdateLayout();
        var shell = (FrameworkElement)window.Content;
        var plot = ChartChecks.Surface(window);
        var shape = new RenderTargetBitmap((int)shell.ActualWidth, (int)shell.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        using var preview = new MemoryStream();
        await plot.Browser!.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, preview);
        preview.Position = 0;
        var screenshot = BitmapFrame.Create(preview, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        plot.Visibility = Visibility.Hidden;
        try { shape.Render(shell); }
        finally { plot.Visibility = Visibility.Visible; }
        var composite = new DrawingVisual();
        using (var draw = composite.RenderOpen())
        {
            var bounds = new Rect(0, 0, shell.ActualWidth, shell.ActualHeight);
            draw.DrawRectangle(new SolidColorBrush(Color.FromRgb(36, 43, 50)), null, bounds);
            draw.DrawImage(shape, bounds);
            draw.DrawImage(screenshot, new Rect(plot.TranslatePoint(new Point(0, 0), shell), new Size(plot.ActualWidth, plot.ActualHeight)));
        }
        var image = new RenderTargetBitmap(shape.PixelWidth, shape.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(composite);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(Path.Combine(output, file));
        encoder.Save(stream);
    }

    private static async Task<string> Text(ChartSurface canvas, string id) =>
        JsonSerializer.Deserialize<string>(await canvas.Browser!.ExecuteScriptAsync($"document.getElementById('{id}').textContent")) ?? "";

    private static async Task Until(Func<bool> condition, string message)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            if (condition()) return;
            await Task.Delay(30);
        }
        throw new InvalidOperationException(message);
    }

    private static T Find<T>(DependencyObject element, string id) where T : DependencyObject =>
        Descendants(element).OfType<T>().First(child => AutomationProperties.GetAutomationId(child) == id);
    private static IEnumerable<DependencyObject> Descendants(DependencyObject element)
    {
        yield return element;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            foreach (var child in Descendants(VisualTreeHelper.GetChild(element, i))) yield return child;
    }
    private static object? Invoke(object value, string method, params object?[] args) =>
        value.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(value, args);
    private static T Field<T>(object value, string field) =>
        (T)value.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(value)!;
    private static void Must(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
