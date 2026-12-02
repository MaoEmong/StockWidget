using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StockWidget;

internal static class ChartChecks
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Handler(Func<bool, Task<HttpResponseMessage>> reply, string symbol = "005930") : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var query = request.RequestUri!.Query;
            Require(request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/api/v1/candles" &&
                query.Contains($"symbol={symbol}") && (query.Contains("interval=1m") || query.Contains("interval=1d")) &&
                query.Contains("count=200") && query.Contains("adjusted=false") &&
                request.Headers.Authorization?.Scheme == "Bearer", "chart did not issue the official raw-price request");
            return reply(query.Contains("interval=1m"));
        }
    }

    public static int Run(string? captureFolder = null)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/StockWidget;component/WidgetTheme.xaml") });
        app.Startup += async (_, _) =>
        {
            try { await Client(); await Window(); await Diagnostics(captureFolder); app.Shutdown(); }
            catch (Exception problem) { Console.Error.WriteLine(problem); app.Shutdown(1); }
        };
        return app.Run();
    }

    private static async Task Client()
    {
        var clock = new Clock();
        var stock = new Stock { Market = "KR", Symbol = "005930" };
        var access = new ChartAccess("fixture-existing", clock.Now.AddHours(1));
        var delayed = new TaskCompletionSource<HttpResponseMessage>();
        Func<bool, Task<HttpResponseMessage>> reply = _ => delayed.Task;
        var handler = new Handler(minute => reply(minute));
        using var client = Wrap(handler, clock);
        Task<CandleResult> Load(CandleInterval interval = CandleInterval.Minute, ChartAccess? token = null, CancellationToken ct = default) =>
            client.GetAsync(stock, interval, token ?? access, ct);

        Require((await client.GetAsync(stock, CandleInterval.Minute, null, default)).Message?.Contains("연결한 뒤") == true, "no token state");
        Require((await Load(token: new ChartAccess("fixture-expired", clock.Now))).Message?.Contains("유효 시간") == true, "expired state");
        Require(handler.Calls == 0, "chart attempted authentication or a request without valid token");
        using var canceled = new CancellationTokenSource();
        var first = Load(ct: canceled.Token);
        var second = Load();
        canceled.Cancel();
        try { await first; throw new InvalidOperationException("chart consumer could not cancel"); }
        catch (OperationCanceledException) { }
        delayed.SetResult(Response("2026-12-02T09:55:00Z", "2026-12-02T09:54:00Z"));
        var result = await second;
        Require(handler.Calls == 1 && result.Candles.Count == 2 && result.Candles[0] is { Time.Minute: 53, Volume: 80 },
            "duplicate chart queries, ending timestamp normalization, or official volume");
        await Load();
        Require(handler.Calls == 1, "fresh cache missed");

        reply = _ => Task.FromResult(Response("2026-12-02T09:54:00Z", currency: "USD"));
        Require((await Load(CandleInterval.Day)).Message?.Contains("통화") == true, "currency mismatch accepted");
        reply = _ => Task.FromResult(Response("2026-12-02T09:54:00"));
        Require((await Load(CandleInterval.Day)).Message?.Contains("시각") == true, "offsetless timestamp accepted");
        reply = _ => Task.FromResult(Response("2026-12-03T09:54:00Z"));
        Require((await Load(CandleInterval.Day)).Message?.Contains("시각") == true, "future timestamp accepted");
        reply = _ => Task.FromResult(Raw("""{"result":{"candles":{}}}"""));
        Require(await Load(CandleInterval.Day) is { Receipt.Status: HttpStatusCode.OK, Message: { } invalid } && invalid.Contains("응답 형식"),
            "malformed HTTP 200 response was not separated from a server error");
        reply = _ => Task.FromResult(Series([
            Row("2026-12-02T09:54:00Z"), Row("2026-12-02T09:54:00Z", close: "102"),
            Row("2026-12-02T09:55:00Z"), Row("2026-12-02T09:55:00Z"), Row("2026-12-02T09:56:00Z", close: "106")
        ]));
        var partial = await Load(CandleInterval.Day);
        Require(partial is { Message: null, Receipt: { Received: 5, Duplicates: 3, BadPrice: 1 } } &&
            partial.Candles.Single().Time.Minute == 55, "conflicting, identical duplicate or invalid OHLC affected valid candles");
        clock.Now = clock.Now.AddSeconds(31);
        reply = _ => Task.FromResult(Response());
        Require(await Load(CandleInterval.Day) is { Message: null, Candles.Count: 0, Receipt.Received: 0 }, "empty series treated as transport error");
        clock.Now = clock.Now.AddSeconds(31);
        var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(85));
        reply = _ => Task.FromResult(limited);
        Require((await Load(CandleInterval.Day)).Message?.Contains("한도") == true, "429 status missing");
        var calls = handler.Calls;
        clock.Now = clock.Now.AddSeconds(84);
        await Load();
        Require(handler.Calls == calls, "Retry-After ignored");
        clock.Now = clock.Now.AddSeconds(1);
        reply = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        Require((await Load()).Message?.Contains("거부") == true, "401 status missing");
        await Load(CandleInterval.Day);
        Require(handler.Calls == calls + 1, "same denied token was retried");
        reply = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        Require(await Load(token: new ChartAccess("fixture-refreshed-by-other-service", clock.Now.AddHours(1))) is
            { Receipt.Status: HttpStatusCode.InternalServerError, Message: { } error } && error.Contains("조회하지 못했습니다"),
            "separate replacement token or 500 error not handled");
        Console.WriteLine("Candle HTTP mock passed: GET raw candles, deduplication and cancel, sorted time, wrong currency, offsetless/future time, empty response, expired/missing token, 401, 429 and 500.");
    }

    private static async Task Diagnostics(string? captureFolder)
    {
        foreach (var (market, symbol, name, currency, other) in new[]
        {
            ("KR", "005930", "삼성전자", "KRW", "USD"), ("US", "AAPL", "애플", "USD", "KRW")
        })
        {
            var clock = new Clock();
            int mode = 0;
            var handler = new Handler(minute => Task.FromResult(Reply(minute)), symbol);
            using var client = Wrap(handler, clock);
            var window = new ChartWindow(new Stock { Market = market, Symbol = symbol, Name = name }, client, IsolatedDirectory(), Brushes.Black);
            window.Show();
            window.SetSource(false, new ChartAccess("fixture-diagnostics", clock.Now.AddHours(1)), initial: true);
            await Settle();
            AssertNormal("1분봉");
            if (market == "KR" && captureFolder is not null) await Capture(window, captureFolder, "mock-minute-partial.png");
            await window.Choose(CandleInterval.Day);
            await Settle();
            AssertNormal("일봉");

            foreach (var (choice, unit) in new[] { ("1분봉", "1분봉"), ("일봉", "일봉") })
            {
                mode = 1;
                clock.Now = clock.Now.AddSeconds(31);
                window.SetSource(true, null);
                window.SetSource(false, new ChartAccess($"fixture-empty-{unit}", clock.Now.AddHours(1)));
                await window.Choose(choice == "일봉" ? CandleInterval.Day : CandleInterval.Minute);
                await Settle();
                Require(Read("ChartReceipt").Contains($"{unit} · HTTP 200 · 수신 0개 · 표시 0개") &&
                    Read("ChartStatus").Contains($"{unit} · API에서 반환한 봉이 없습니다") && !HasCandle(window), "empty candle display");
                mode = 2;
                clock.Now = clock.Now.AddSeconds(31);
                Click("다시 조회");
                await Settle();
                Require(Read("ChartReceipt").Contains($"{unit} · HTTP 500") &&
                    Read("ChartStatus").Contains($"{unit} · 토스 차트를 조회하지 못했습니다") && !HasCandle(window), "HTTP failure display");
                mode = 3;
                Click("다시 조회");
                await Settle();
                Require(Read("ChartReceipt").Contains($"{unit} · HTTP 200 · 수신 1개 · 표시 0개 · 제외 1개") &&
                    Read("ChartStatus").Contains($"{unit} · 봉 검증 실패 · 통화 불일치") && !HasCandle(window), "wrong currency rendered or validation failure was not shown");
                if (market == "US" && unit == "1분봉" && captureFolder is not null) await Capture(window, captureFolder, "mock-minute-invalid.png");
            }
            window.Close();

            HttpResponseMessage Reply(bool isMinute)
            {
                string first = isMinute ? "2026-12-02T09:54:00Z" : "2026-11-30T00:00:00Z";
                string second = isMinute ? "2026-12-02T09:55:00Z" : "2026-12-01T00:00:00Z";
                return mode switch
                {
                    1 => Response(),
                    2 => new(HttpStatusCode.InternalServerError),
                    3 => Series([Row(first, other)]),
                    _ => Series([Row(second, currency), Row(first, other), Row(first, currency), Row("2026-12-02T09:56:00", currency)])
                };
            }
            string Read(string id) => Elements(window).OfType<TextBlock>().Single(block => AutomationProperties.GetAutomationId(block) == id).Text;
            void Click(string label) => Elements(window).OfType<Button>().Single(button => Equals(button.Content, label))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void AssertNormal(string unit)
            {
                var receipt = Elements(window).OfType<TextBlock>().Single(block => AutomationProperties.GetAutomationId(block) == "ChartReceipt");
                Require(Read("ChartSource").Contains(currency) && Read("ChartPeriod").Contains(unit) &&
                    receipt.Text.Contains($"{unit} · HTTP 200 · 수신 4개 · 표시 2개 · 제외 2개") &&
                    AutomationProperties.GetHelpText(receipt).Contains("통화 불일치·누락 1개 · 시각 오류 1개") && HasCandle(window), "valid candles from a mixed response were not rendered");
            }
        }
        Console.WriteLine("KR/US WPF diagnostics passed for both intervals: mixed rows retained valid candles; empty, HTTP 500, and rejected currency distinguished.");
    }

    internal static ChartSurface Surface(ChartWindow window) => Elements(window).OfType<ChartSurface>().Single();
    private static bool HasCandle(ChartWindow window) => Surface(window).DisplayedFrame!.Bars.Any(bar => bar.Open.HasValue);

    internal static async Task WaitForPaint(ChartWindow window)
    {
        var surface = Surface(window);
        long expected = surface.DisplayedFrame!.Revision;
        for (int attempt = 0; attempt < 160 && window.PresentedRevision < expected; attempt++) await Task.Delay(60);
        Require(window.PresentedRevision >= expected, $"chart frame {expected} did not paint in WebView2");
    }

    internal static async Task Capture(ChartWindow window, string directory, string file)
    {
        await WaitForPaint(window);
        Directory.CreateDirectory(directory);
        using var stream = File.Create(Path.Combine(directory, file));
        await Surface(window).Browser!.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, stream);
    }

    internal static bool HasCurrentPriceLabel(string file)
    {
        var png = new PngBitmapDecoder(new Uri(file), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var bitmap = new FormatConvertedBitmap(png.Frames[0], PixelFormats.Bgra32, null, 0);
        var width = Math.Min(bitmap.PixelWidth, 80);
        var pixels = new byte[width * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(new Int32Rect(bitmap.PixelWidth - width, 0, width, bitmap.PixelHeight), pixels, width * 4, 0);
        int colored = 0;
        for (int index = 0; index < pixels.Length; index += 4)
            if (pixels[index] == 181 && pixels[index + 1] == 198 && pixels[index + 2] == 49 && pixels[index + 3] == 255) colored++;
        return colored >= 40;
    }

    private static async Task Window()
    {
        var clock = new Clock();
        var minute = new TaskCompletionSource<HttpResponseMessage>();
        var secondDay = new TaskCompletionSource<HttpResponseMessage>();
        bool nextDay = false;
        var handler = new Handler(isMinute => isMinute ? minute.Task : nextDay ? secondDay.Task :
            Task.FromResult(Response("2026-12-01T00:00:00Z", "2026-11-30T00:00:00Z")));
        using var client = Wrap(handler, clock);
        var stock = new Stock { Market = "KR", Symbol = "005930", Name = "삼성전자", Average = 101, Thresholds = new(7, 7) };
        stock.Render(new(103, 102, 104, clock.Now, clock.Now, false));
        stock.SetRanking(new(1.25m, clock.Now, clock.Now));
        var window = new ChartWindow(stock, client, IsolatedDirectory(), Brushes.Black);
        window.Show();
        window.SetSource(false, new ChartAccess("fixture-existing", clock.Now.AddHours(1)), initial: true);
        Require(Text("ChartStatus").Contains("불러오는 중"), "loading state missing");
        Click("ChartDay");
        await Settle();
        var days = Text("ChartPeriod");
        Require(window.Title.Contains("삼성전자") && Text("ChartSource").Contains("토스 시세") && Text("ChartSource").Contains("KRW") &&
            days.Contains("일봉") && days.Contains("2026-11-30") && days.Contains("현지 거래일 기준"), "market, currency or date range missing");
        minute.SetResult(Response("2026-12-02T09:50:00Z"));
        await Settle();
        Require(Text("ChartPeriod") == days, "old minute response replaced current daily chart");
        Require(Text("ChartAverage").Contains("101"), "average missing");
        stock.Average = 110;
        stock.Refresh();
        Require(Text("ChartAverage").Contains("110") && handler.Calls == 2 && stock.Thresholds == new AlertThresholds(7, 7) && stock.Price == 103 && stock.ChangeRate == 1.25m,
            "average edit fetched candles or affected quote/ranking/alert");
        stock.Average = null;
        stock.Refresh();
        Require(Text("ChartAverage").Contains("미설정"), "clearing average did not update chart");
        window.SetSource(true, null);
        Require(Text("ChartSource").Contains("예시 시세") && Text("ChartPeriod").Contains("200개"), "demo source did not switch");
        window.SetSource(false, null);
        Require(Text("ChartStatus").Contains("연결한 뒤") && stock.ChangeRate == 1.25m && !stock.Stale,
            "missing chart credentials affected the quote or ranking");
        clock.Now = clock.Now.AddSeconds(31);
        nextDay = true;
        window.SetSource(false, new ChartAccess("fixture-existing", clock.Now.AddHours(1)));
        Require(Text("ChartStatus").Contains("불러오는 중"), "live source did not start pending chart");
        window.Close();
        secondDay.SetResult(Response("2026-12-01T00:00:00Z"));
        await Settle();
        Require(Text("ChartStatus").Contains("불러오는 중"), "chart changed after close");
        Console.WriteLine("WPF chart mock passed: interval race, local time and currency, average edits and clearing, demo/live switch, and ignoring response after close.");

        string Text(string id) => Elements(window).OfType<TextBlock>().Single(block => AutomationProperties.GetAutomationId(block) == id).Text;
        void Click(string id) => Elements(window).OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == id)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static DispatcherOperation Settle() => Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    private static string IsolatedDirectory() => Path.Combine(Path.GetTempPath(), "StockWidget.ChartChecks", Guid.NewGuid().ToString("N"));
    private static CandleClient Wrap(Handler handler, Clock clock) => new(new HttpClient(handler) { BaseAddress = new Uri("https://fixture.invalid/") }, clock);
    private static HttpResponseMessage Response(string first = "", string? second = null, string currency = "KRW")
    {
        return Series(new[] { first, second }.OfType<string>().Where(value => value.Length > 0).Select(timestamp => Row(timestamp, currency)));
    }
    private static object Row(string timestamp, string currency = "KRW", string close = "103") =>
        new { timestamp, currency, openPrice = "101", highPrice = "105", lowPrice = "100", closePrice = close, volume = "80" };
    private static HttpResponseMessage Series(IEnumerable<object> candles) =>
        Raw(System.Text.Json.JsonSerializer.Serialize(new { result = new { candles } }));
    private static HttpResponseMessage Raw(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private static IEnumerable<DependencyObject> Elements(DependencyObject node)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var nested in Elements(child)) yield return nested;
        }
    }
    private static void Require(bool result, string description)
    {
        if (!result) throw new InvalidOperationException(description);
    }
}
