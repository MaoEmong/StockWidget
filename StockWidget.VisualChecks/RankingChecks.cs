using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StockWidget;

internal static class RankingChecks
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.Parse("2026-12-02T14:00:00+09:00");
        public override DateTimeOffset GetUtcNow() => Now;
        public void Advance(int seconds) => Now = Now.AddSeconds(seconds);
    }

    private sealed class Handler(Func<string, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        public List<string> Markets { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = request.RequestUri!.Query;
            Require(request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/api/v1/rankings" &&
                request.Headers.Authorization?.Scheme == "Bearer" && query.Contains("type=MARKET_TRADING_AMOUNT") &&
                query.Contains("duration=realtime") && query.Contains("count=100"), "unexpected ranking request");
            string market = query.Contains("marketCountry=KR") ? "KR" : "US";
            Markets.Add(market);
            return reply(market);
        }
    }

    public static int Run(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/StockWidget;component/WidgetTheme.xaml") });
        app.Startup += async (_, _) =>
        {
            try { await CheckFeed(); await CheckWindows(output); app.Shutdown(); }
            catch (Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); }
        };
        return app.Run();
    }

    private static RankingFeed CreateFeed(Handler handler, Clock clock) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://fixture.invalid/") }, clock);

    private static async Task CheckFeed()
    {
        var clock = new Clock();
        var fixedAt = clock.Now;
        var slow = new TaskCompletionSource<HttpResponseMessage>();
        Func<string, Task<HttpResponseMessage>> reply = market => market == "KR" ? slow.Task : Task.FromResult(Us(fixedAt));
        var handler = new Handler(market => reply(market));
        using var feed = CreateFeed(handler, clock);
        feed.SetSession(new object());
        var expiry = clock.Now.AddHours(1);
        Task Poll(string? token = "fixture-token", DateTimeOffset? expires = null) =>
            feed.PollAsync(["KR", "KR", "US", "US"], token, expires ?? expiry, CancellationToken.None);
        RankingValue? Kr() => feed.Find("KR", "005930", "KRW");
        RankingValue? UsQuote() => feed.Find("US", "AAPL", "USD");

        await Poll(null);
        await Poll(expires: clock.Now);
        Require(handler.Markets.Count == 0, "missing or expired token triggered a request");
        var first = Poll();
        await Poll();
        Require(handler.Markets.SequenceEqual(["KR", "US"]) && UsQuote()?.Percent == -1.25m, "request overlap or market batching");
        slow.SetResult(Korean(fixedAt));
        await first;
        Require(Kr()?.Percent == 1.25m && feed.Find("KR", "000660", "KRW")?.Percent == 0 &&
            feed.Find("KR", "AAPL", "USD") is null && feed.Find("US", "AAPL", "KRW") is null &&
            feed.Find("KR", "999999", "KRW") is null, "official percent, zero, market, currency or symbol");

        reply = market => Task.FromResult(market == "KR" ? Korean(fixedAt) : Us(fixedAt));
        clock.Advance(60);
        await Poll();
        Require(Kr()?.RankedAt == fixedAt && Kr()?.FetchedAt > fixedAt, "timestamps not tracked separately");
        clock.Advance(121);
        Require(Kr() is null && UsQuote() is null, "new HTTP fetch extended old aggregate validity");
        await Poll();
        Require(Kr() is null, "old response became valid");

        clock.Advance(60);
        reply = market => Task.FromResult(market == "KR" ? Korean(clock.Now) : Us(clock.Now));
        await Poll();
        var fresh = Kr();
        clock.Advance(60);
        reply = market => Task.FromResult(market == "KR" ? Korean(clock.Now.AddSeconds(-61)) : Us(clock.Now));
        await Poll();
        Require(Kr() == fresh, "late aggregate overwrote a newer one");
        clock.Advance(60);
        reply = market => Task.FromResult(market == "KR" ? Korean(clock.Now.AddMinutes(-10)) : Us(clock.Now));
        await Poll();
        Require(Kr() == fresh, "late expired aggregate erased a newer one");

        clock.Advance(60);
        var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(95));
        reply = market => Task.FromResult(market == "KR" ? limited : Us(clock.Now));
        var savedUs = UsQuote();
        await Poll();
        Require(Kr() is null && UsQuote() == savedUs, "429 leaked into other market");
        var count = handler.Markets.Count;
        clock.Advance(94);
        await Poll();
        Require(handler.Markets.Count == count, "did not honor Retry-After");
        clock.Advance(1);
        reply = market => Task.FromResult(market == "KR" ? Response(clock.Now, "[]") : Us(clock.Now));
        await Poll();
        Require(handler.Markets.Count == count + 2 && Kr() is null && UsQuote() is not null, "retry or empty response");

        clock.Advance(60);
        reply = market => Task.FromResult(market == "KR" ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Us(clock.Now));
        savedUs = UsQuote();
        await Poll();
        Require(Kr() is null && UsQuote() == savedUs, "401 affected other market cache");
        count = handler.Markets.Count;
        clock.Advance(60);
        await Poll();
        Require(handler.Markets.Count == count, "rejected token attempted again");

        reply = market => Task.FromResult(market == "KR" ? Korean(clock.Now) : Us(clock.Now));
        await Poll("new-token");
        Require(Kr() is not null && UsQuote() is not null, "existing replacement token was not used");
        await Poll("new-token", clock.Now);
        Require(Kr() is null && UsQuote() is null, "token expiry kept a ranking displayed");

        clock.Advance(60);
        slow = new TaskCompletionSource<HttpResponseMessage>();
        reply = market => market == "KR" ? slow.Task : Task.FromResult(Us(clock.Now));
        var earlier = Poll("new-token");
        feed.SetSession(new object());
        await Poll("later-token");
        slow.SetResult(Korean(clock.Now));
        await earlier;
        Require(Kr() is null && UsQuote() is null, "old request updated new session");
        clock.Advance(60);
        reply = market => Task.FromResult(market == "KR" ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : Us(clock.Now));
        await Poll("later-token");
        Require(Kr() is null && UsQuote() is not null, "one market failure cleared the other");
        Console.WriteLine("Ranking HTTP mock passed: batching, decimals, markets, missing/empty, lifespan, late response, 429, 401, session switch and no/expired token.");
    }

    private static async Task CheckWindows(string output)
    {
        var directory = Path.Combine(Path.GetDirectoryName(output)!, "live-ui-verification", "ranking-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "settings.json"), """{"Pinned":false,"UseLiveQuotes":true,"BarWidth":1208,"Stocks":[{"Market":"KR","Symbol":"005930","Name":"삼성전자","Average":110,"Percent":50},{"Market":"US","Symbol":"AAPL","Name":"애플","Average":100,"Percent":50},{"Market":"KR","Symbol":"000660","Name":"SK하이닉스","Average":105,"Percent":50},{"Market":"US","Symbol":"TSLA","Name":"테슬라"}]}""");
        Environment.SetEnvironmentVariable("STOCK_WIDGET_DATA_DIR", directory);
        SecretStore.Write(directory, "fixture-id", "fixture-secret");
        var clock = new Clock();
        bool failKorean = false;
        var handler = new Handler(market => Task.FromResult(market == "KR"
            ? failKorean ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : Korean(clock.Now)
            : Us(clock.Now)));
        using var feed = CreateFeed(handler, clock);
        var main = new MainWindow(async (_, status, update, token) =>
        {
            status("연결됨 · 모의 토스 시세");
            foreach (var (market, symbol) in new[] { ("KR", "005930"), ("US", "AAPL"), ("KR", "000660"), ("US", "TSLA") })
            {
                update(new(market, symbol, 105, null, null, clock.Now, true));
                update(new(market, symbol, null, 104, 106, clock.Now, true));
            }
            await Task.Delay(Timeout.Infinite, token);
        }, feed);
        main.Show();
        await Task.Delay(250);
        var saved = (TossAuthorization)typeof(MainWindow).GetField("authorization", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
        saved.Token = "fixture-token";
        saved.Expiry = clock.Now.AddHours(1);
        await (Task)Invoke("RefreshRankings")!;
        await Settle();
        VerifyBothRates();
        Capture("ranking-small.png");

        Invoke("ToggleMode", main, new RoutedEventArgs());
        await Task.Delay(220);
        await Settle();
        VerifyBothRates();
        Capture("ranking-ticker.png");

        Invoke("ToggleSettings", main, new RoutedEventArgs());
        await Settle();
        var settings = main.OwnedWindows.OfType<SettingsWindow>().Single();
        var stocks = ((ListBox)main.FindName("Stocks")).Items.Cast<Stock>().ToDictionary(s => s.Symbol);
        settings.SelectedStock = stocks["005930"];
        var average = Descendants(settings, false).OfType<TextBox>().Single(b => AutomationProperties.GetAutomationId(b) == "Average");
        average.Text = "100";
        Descendants(settings, false).OfType<Button>().Single(b => Equals(b.Content, "알림 저장")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Settle();
        CheckRate("005930", "AverageReturn", "+5.00%", "#FFFF777C");
        Require(stocks["005930"].Price == 105 && stocks["005930"].Thresholds == new AlertThresholds(50, 50) && stocks["005930"].ChangeRate == 1.25m, "saving average affected ranking, quote or alert");
        failKorean = true;
        clock.Advance(61);
        await (Task)Invoke("RefreshRankings")!;
        await Settle();
        CheckRate("005930", "PriorReturn", "—", "#FFF5F8FF");
        CheckRate("AAPL", "PriorReturn", "-1.25%", "#FF83B5FF");
        CheckRate("005930", "AverageReturn", "+5.00%", "#FFFF777C");
        Require(stocks["005930"].Price == 105 && !stocks["005930"].Stale, "ranking failure modified live quote state");
        settings.Close();
        main.Close();
        Console.WriteLine($"Mock WPF ranking in both modes passed. Fixture {directory}. Capture {output}.");

        object? Invoke(string method, params object[] arguments) => typeof(MainWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(main, arguments);
        void VerifyBothRates()
        {
            CheckRate("005930", "PriorReturn", "+1.25%", "#FFFF777C");
            CheckRate("005930", "AverageReturn", "-4.55%", "#FF83B5FF");
            CheckRate("AAPL", "PriorReturn", "-1.25%", "#FF83B5FF");
            CheckRate("AAPL", "AverageReturn", "+5.00%", "#FFFF777C");
            CheckRate("000660", "PriorReturn", "0.00%", "#FFF5F8FF");
            CheckRate("TSLA", "PriorReturn", "—", "#FFF5F8FF");
            CheckRate("TSLA", "AverageReturn", "—", "#FFF5F8FF");
        }
        void CheckRate(string symbol, string id, string text, string color)
        {
            var field = Descendants(main, true).OfType<TextBlock>().Single(b => AutomationProperties.GetAutomationId(b) == id && b.DataContext is Stock s && s.Symbol == symbol);
            text = text.Replace(".", System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator);
            Require(field.Text == text && field.Foreground.ToString() == color, $"incorrect card value or color for {symbol} {id}");
            if (id == "PriorReturn" && text != "—")
            {
                var details = AutomationProperties.GetHelpText(field);
                Require(details.Contains("상위 100종목") && details.Contains("집계") && details.Contains("조회"), "ranked/fetched times or scope missing");
            }
        }
        void Capture(string name)
        {
            main.UpdateLayout();
            var content = (FrameworkElement)main.Content;
            var size = content.RenderSize;
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
                drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(36, 43, 54)), null, new Rect(size));
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(output, name));
            encoder.Save(file);
        }
    }

    private static DispatcherOperation Settle() => Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    private static IEnumerable<DependencyObject> Descendants(DependencyObject element, bool visual)
    {
        var children = visual ? Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(element)).Select(i => VisualTreeHelper.GetChild(element, i))
            : LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>();
        foreach (var child in children)
        {
            yield return child;
            foreach (var nested in Descendants(child, visual)) yield return nested;
        }
    }

    private static HttpResponseMessage Korean(DateTimeOffset at) => Response(at,
        """[{"symbol":"005930","currency":"KRW","price":{"changeRate":"0.0125"}},{"symbol":"000660","currency":"KRW","price":{"changeRate":"0"}},{"symbol":"AAPL","currency":"USD","price":{"changeRate":"0.23"}}]""");
    private static HttpResponseMessage Us(DateTimeOffset at) => Response(at,
        """[{"symbol":"AAPL","currency":"USD","price":{"changeRate":"-0.0125"}},{"symbol":"TSLA","currency":"KRW","price":{"changeRate":"0.23"}}]""");
    private static HttpResponseMessage Response(DateTimeOffset at, string entries) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new
        {
            result = new { rankedAt = at, rankings = System.Text.Json.Nodes.JsonNode.Parse(entries) }
        }), Encoding.UTF8, "application/json")
    };
    private static void Require(bool ok, string problem) { if (!ok) throw new InvalidOperationException(problem); }
}
