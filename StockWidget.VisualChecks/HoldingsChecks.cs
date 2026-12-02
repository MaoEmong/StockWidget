using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StockWidget;

internal static class HoldingsChecks
{
    private const string AccountsJson = """
        {"result":[{"accountSeq":17,"accountType":"BROKERAGE","accountNo":"9876543211111"},{"accountSeq":28,"accountType":"BROKERAGE","accountNo":"9876543222222"}]}
        """;
    private const string Mixed = """
        {"result":{"items":[
            {"marketCountry":"KR","symbol":"005930","name":"삼성전자","quantity":"1.25","currency":"KRW","averagePurchasePrice":"72000"},
            {"marketCountry":"US","symbol":"aapl","name":"애플","quantity":"0.1875","currency":"USD","averagePurchasePrice":"115.75"},
            {"marketCountry":"US","symbol":"aapl","name":"애플","quantity":"0.1875","currency":"USD","averagePurchasePrice":"115.75"},
            {"marketCountry":"US","symbol":"MSFT","name":"마이크로소프트","quantity":"0.4","currency":"USD","averagePurchasePrice":"0"},
            {"marketCountry":"US","symbol":"NVDA","name":"엔비디아","quantity":"1.5","currency":"USD","averagePurchasePrice":"80.45"},
            {"marketCountry":"US","symbol":"WRONG","quantity":"1.5","currency":"KRW","averagePurchasePrice":"20"},
            {"marketCountry":"US","symbol":"NEG","quantity":"-1.5","currency":"USD","averagePurchasePrice":"5"}]}}
        """;

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }

    public static int Run(string output)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/StockWidget;component/WidgetTheme.xaml") });
        app.Startup += async (_, _) =>
        {
            try { await HttpContract(); await WindowFlow(Path.GetFullPath(output)); app.Shutdown(); }
            catch (Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); }
        };
        return app.Run();
    }

    private static async Task HttpContract()
    {
        string body = AccountsJson;
        var status = HttpStatusCode.OK;
        int calls = 0;
        using var client = new HoldingsClient(Http(request =>
        {
            Require(request.Method == HttpMethod.Get && request.Headers.Authorization?.Parameter == "mock-token", "wrong method or token");
            Require(request.RequestUri!.AbsolutePath is "/api/v1/accounts" or "/api/v1/holdings" && request.RequestUri.Query == "", "unexpected endpoint");
            Require(request.RequestUri.AbsolutePath.EndsWith("holdings")
                ? request.Headers.GetValues("X-Tossinvest-Account").Single() == "28"
                : !request.Headers.Contains("X-Tossinvest-Account"), "wrong account header");
            calls++;
            var response = Respond(body, status);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(15));
            return Task.FromResult(response);
        }));
        var session = new HoldingsSession(3, "mock-token", DateTimeOffset.UtcNow.AddMinutes(10));
        var accounts = await client.Accounts(session, default);
        Require(accounts.Items.Count == 2 && accounts.Items[1].Label.EndsWith("••••2222") && !accounts.Items[1].Label.Contains("9876543"), "account masking or list failed");
        var account = accounts.Items[1];
        body = Mixed;
        var holdings = await client.Holdings(session, account, default);
        Require(holdings is { Items.Count: 4, Skipped: 3 } && holdings.Items.Single(x => x.Symbol == "AAPL") is { Quantity: 0.1875m, Average: 115.75m } &&
            holdings.Items.Single(x => x.Symbol == "MSFT").Average is null, "fractional, duplicate, invalid average or currency policy");
        body = """{"result":{"items":[]}}""";
        Require((await client.Holdings(session, account, default)) is { Items.Count: 0, Error: null }, "empty holdings error");
        body = """{"result":[]}""";
        Require((await client.Accounts(session, default)) is { Items.Count: 0, Error: null }, "empty accounts error");
        body = """{"result":[{"accountSeq":28,"accountType":"BROKERAGE","accountNo":"9876543222222"}]}""";
        Require((await client.Accounts(session, default)).Items.Single().Sequence == 28, "single account missing");
        body = "{}";
        Require((await client.Holdings(session, account, default)).Error?.Contains("형식") == true, "malformed payload accepted");
        foreach (var pair in new[] { (HttpStatusCode.Unauthorized, "인증"), (HttpStatusCode.Forbidden, "허용 IP"), (HttpStatusCode.TooManyRequests, "15초") })
        {
            status = pair.Item1;
            Require((await client.Holdings(session, account, default)).Error?.Contains(pair.Item2) == true, "failure status not classified");
        }
        int beforeExpiry = calls;
        Require((await client.Accounts(new(3, session.Token, DateTimeOffset.UtcNow.AddSeconds(-1)), default)).Error?.Contains("만료") == true && calls == beforeExpiry,
            "expired token emitted a request");
        Console.WriteLine("Holdings HTTP mock passed: official GET and account header, token validity, masking, single/multiple/empty accounts, empty holdings, fractional quantity, market/currency and duplicate validation, 401/403/429.");
    }

    private static async Task WindowFlow(string output)
    {
        var store = Path.Combine(output, "../live-ui-verification/holdings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(store);
        var path = Path.Combine(store, "settings.json");
        var original = new List<Stock> {
            new() { Market = "KR", Symbol = "005930", Name = "삼성전자", Average = 64000, Thresholds = new(5, 7) },
            new() { Market = "US", Symbol = "AAPL", Name = "애플" },
            new() { Market = "US", Symbol = "TSLA", Name = "테슬라", Average = 200, Thresholds = new(null, 4) }
        };
        original.AddRange(Enumerable.Range(0, 46).Select(i => new Stock { Market = "US", Symbol = $"MOCK{i}" }));
        File.WriteAllText(path, JsonSerializer.Serialize(new Settings { UseLiveQuotes = false, Pinned = false, Stocks = original }));
        Environment.SetEnvironmentVariable("STOCK_WIDGET_DATA_DIR", store);
        var slow = new TaskCompletionSource<HttpResponseMessage>();
        int opened = 0, fetched = 0, oldAccount = 0, connections = 0;
        using var client = new HoldingsClient(Http(request =>
        {
            Require(request.Method == HttpMethod.Get && request.Headers.Authorization?.Parameter == "mock-token", "unsafe request from WPF");
            if (request.RequestUri!.AbsolutePath == "/api/v1/accounts") { opened++; return Task.FromResult(Respond(AccountsJson)); }
            Require(request.RequestUri.AbsolutePath == "/api/v1/holdings", "unexpected WPF endpoint");
            fetched++;
            if (request.Headers.GetValues("X-Tossinvest-Account").Single() == "17") { oldAccount++; return slow.Task; }
            return Task.FromResult(Respond(Mixed));
        }));
        using var ranking = new RankingFeed(Http(_ => Task.FromResult(Respond("""{"result":{"rankedAt":null,"rankings":[]}}"""))), TimeProvider.System);
        using var candles = new CandleClient(Http(_ => Task.FromResult(Respond("""{"result":{"candles":[]}}"""))), TimeProvider.System);
        Action<string>? ready = null;
        Action<QuoteUpdate>? quote = null;
        var window = new MainWindow(async (_, onStatus, onQuote, ct) =>
        {
            ready = onStatus;
            quote = onQuote;
            connections++;
            await Task.Delay(Timeout.Infinite, ct);
        }, ranking, candles, client);
        window.Show();
        await Settled();
        Invoke(window, "ToggleSettings", window, new RoutedEventArgs());
        var settings = window.OwnedWindows.OfType<SettingsWindow>().Single();
        var settingsEntry = ById<Button>(settings, "HoldingsFromSettings");
        Require(!settingsEntry.IsEnabled && opened == 0, "demo can query holdings");
        Click(Named(settings, "토스 연결 설정"));
        var credentials = window.OwnedWindows.OfType<CredentialsWindow>().Single();
        var connectedEntry = ById<Button>(credentials, "HoldingsAfterConnect");
        Elements(credentials).OfType<TextBox>().Single().Text = "fixture-id";
        Elements(credentials).OfType<PasswordBox>().Single().Password = "fixture-password";
        Click(Named(credentials, "새 키 저장 후 연결"));
        Require(connectedEntry.Visibility == Visibility.Collapsed && !settingsEntry.IsEnabled && opened == 0, "account lookup before readiness");
        var authorization = Field<TossAuthorization>(window, "authorization");
        authorization.Token = "mock-token";
        authorization.Expiry = DateTimeOffset.UtcNow.AddMinutes(10);
        ready!("연결됨");
        Require(connectedEntry.IsVisible && settingsEntry.IsEnabled && opened == 0, "success path did not expose choice or auto-queried");
        Click(connectedEntry);
        var view = window.OwnedWindows.OfType<HoldingsWindow>().Single();
        var accounts = ById<ComboBox>(view, "HoldingsAccounts");
        await Until(() => accounts.Items.Count == 2);
        Click(settingsEntry);
        Require(opened == 1 && view == window.OwnedWindows.OfType<HoldingsWindow>().Single() && fetched == 0, "two UI entry points did not share one window");
        accounts.SelectedIndex = 0;
        await Until(() => oldAccount == 1);
        accounts.SelectedIndex = 1;
        await Until(() => Rows(view).Count == 4);
        slow.SetResult(Respond("""{"result":{"items":[]}}"""));
        await Settled();
        Require(Rows(view).Count == 4, "late account response replaced the preview");
        var rows = Rows(view);
        Require(rows.Single(row => row.Holding.Symbol == "005930").AlertImpact.Contains("75,600"), "replacement alert boundary was not previewed");
        SelectCheck(view, rows[0], "HoldingSelect");
        Require(rows[0].Selected, "selection checkbox did not bind to review");
        Choose(rows, "005930", "AAPL", "MSFT", "NVDA");
        await Settled();
        Directory.CreateDirectory(output);
        Capture(view, Path.Combine(output, "holdings-preview.png"));
        Click(ById<Button>(view, "HoldingsApply"));
        Require(Read(path).Stocks.Count == 49 && ById<TextBlock>(view, "HoldingsStatus").Text.Contains("최대 50"), "slot check wrote settings");
        rows.Single(row => row.Holding.Symbol == "NVDA").Selected = false;
        Click(ById<Button>(view, "HoldingsApply"));
        var result = Read(path).Stocks;
        Require(result.Count == 50 && result[0].Average == 64000 && result[0].Thresholds == new AlertThresholds(5, 7) &&
            result[1].Average == 115.75m && result[2].Symbol == "TSLA" && result[^1] is { Symbol: "MSFT", Average: null }, "ordered merge or blank average policy failed");
        await Until(() => connections == 2);
        ready!("연결됨");
        quote!(new("KR", "005930", 71000, null, null, DateTimeOffset.Now, true, "KRW"));
        Invoke(window, "ShowChart", ((ListBox)window.FindName("Stocks")).Items[0], settingsEntry);
        var chart = window.OwnedWindows.OfType<ChartWindow>().Single();
        Require(ById<TextBlock>(chart, "ChartAverage").Text.Contains("64,000"), "original manual average missing in chart");

        Click(settingsEntry);
        view = window.OwnedWindows.OfType<HoldingsWindow>().Single();
        accounts = ById<ComboBox>(view, "HoldingsAccounts");
        await Until(() => accounts.Items.Count == 2);
        accounts.SelectedIndex = 1;
        await Until(() => Rows(view).Count == 4);
        rows = Rows(view);
        Choose(rows, "005930");
        var changedRow = rows.Single(row => row.Holding.Symbol == "005930");
        SelectCheck(view, changedRow, "HoldingReplace");
        Require(changedRow.Replace, "explicit replacement checkbox did not bind to review");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) Click(ById<Button>(view, "HoldingsApply"));
        Require(ById<TextBlock>(view, "HoldingsStatus").Text.Contains("저장하지 못했습니다") && Read(path).Stocks[0].Average == 64000 &&
            ById<TextBlock>(chart, "ChartAverage").Text.Contains("64,000") && connections == 2, "save failure changed disk, chart or stream");
        Click(ById<Button>(view, "HoldingsApply"));
        Require(Read(path).Stocks[0] is { Average: 72000, Thresholds: { RisePercent: 5, FallPercent: 7 } } &&
            ById<TextBlock>(chart, "ChartAverage").Text.Contains("72,000") && connections == 2, "explicit replacement failed or restarted quote stream");
        string stored = File.ReadAllText(path);
        Require(!stored.Contains("9876543") && !stored.Contains("accountSeq") && !stored.Contains("0.1875") && !stored.Contains("quantity") &&
            !stored.Contains("mock-token"), "raw account data leaked into settings");

        Click(settingsEntry);
        view = window.OwnedWindows.OfType<HoldingsWindow>().Single();
        accounts = ById<ComboBox>(view, "HoldingsAccounts");
        await Until(() => accounts.Items.Count == 2);
        accounts.SelectedIndex = 1;
        await Until(() => Rows(view).Count == 4);
        Click(ById<Button>(view, "HoldingsCancel"));
        Require(File.ReadAllText(path) == stored && connections == 2, "cancel changed settings or stream");
        Click(settingsEntry);
        view = window.OwnedWindows.OfType<HoldingsWindow>().Single();
        accounts = ById<ComboBox>(view, "HoldingsAccounts");
        await Until(() => accounts.Items.Count == 2);
        accounts.SelectedIndex = 1;
        await Until(() => Rows(view).Count == 4);
        authorization.Token = "changed-fixture-token";
        view.CheckConnection();
        Require(Rows(view).Count == 0 && !ById<Button>(view, "HoldingsApply").IsEnabled && File.ReadAllText(path) == stored,
            "token change left preview applicable");

        authorization.Token = "mock-token";
        Click(settingsEntry);
        view = window.OwnedWindows.OfType<HoldingsWindow>().Single();
        accounts = ById<ComboBox>(view, "HoldingsAccounts");
        await Until(() => accounts.Items.Count == 2);
        slow = new TaskCompletionSource<HttpResponseMessage>();
        accounts.SelectedIndex = 0;
        await Until(() => oldAccount == 2);
        Click(ById<Button>(view, "HoldingsCancel"));
        slow.SetResult(Respond(Mixed));
        await Settled();
        Require(!window.OwnedWindows.OfType<HoldingsWindow>().Any() && File.ReadAllText(path) == stored && connections == 2,
            "late response after closing changed the widget");

        Click(settingsEntry);
        view = window.OwnedWindows.OfType<HoldingsWindow>().Single();
        accounts = ById<ComboBox>(view, "HoldingsAccounts");
        await Until(() => accounts.Items.Count == 2);
        slow = new TaskCompletionSource<HttpResponseMessage>();
        accounts.SelectedIndex = 0;
        await Until(() => oldAccount == 3);
        authorization.Expiry = DateTimeOffset.UtcNow.AddSeconds(-1);
        view.CheckConnection();
        slow.SetResult(Respond(Mixed));
        await Settled();
        Require(Rows(view).Count == 0 && !ById<Button>(view, "HoldingsApply").IsEnabled && File.ReadAllText(path) == stored,
            "late response after expiration changed the widget");
        Invoke(window, "ChooseDemo");
        Require(!settingsEntry.IsEnabled, "example mode still can query holdings");
        window.Close();

        var reopened = new MainWindow((_, _, _, _) => throw new InvalidOperationException("demo should not start real quotes"));
        reopened.Show();
        await Settled();
        var restored = ((ListBox)reopened.FindName("Stocks")).Items.OfType<Stock>().ToArray();
        Require(restored.Length == 50 && restored[0].Average == 72000 && restored[0].Thresholds == new AlertThresholds(5, 7) &&
            restored[1].Average == 115.75m && restored[^1].Symbol == "MSFT", "import did not restore after restart");
        Invoke(reopened, "ToggleMode", reopened, new RoutedEventArgs());
        await Task.Delay(250);
        Require(restored[0].Price is > 0, "quote data missing after bar mode transition");
        reopened.Close();
        Console.WriteLine($"Holdings WPF mock passed: post-connection and settings entrances, late responses after account change/closing/expiration, last slot and overflow, selected batch, locked-file rollback, manual average/alerts, live chart average update, cancel, token change and restart. Fixture {store}.");
    }

    private static HttpClient Http(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) =>
        new(new Handler(send)) { BaseAddress = new("https://fixture.invalid/") };
    private static HttpResponseMessage Respond(string value, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(value, Encoding.UTF8, "application/json") };
    private static Settings Read(string path) => JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))!;
    private static IReadOnlyList<HoldingReview> Rows(HoldingsWindow window) => ById<ListBox>(window, "HoldingsRows").Items.OfType<HoldingReview>().ToArray();
    private static void Choose(IEnumerable<HoldingReview> rows, params string[] names) { foreach (var row in rows) row.Selected = names.Contains(row.Holding.Symbol); }
    private static void SelectCheck(HoldingsWindow window, HoldingReview row, string id)
    {
        var items = ById<ListBox>(window, "HoldingsRows");
        items.ScrollIntoView(row);
        window.UpdateLayout();
        var container = items.ItemContainerGenerator.ContainerFromItem(row);
        var check = VisualChildren(container).OfType<CheckBox>().Single(item => AutomationProperties.GetAutomationId(item) == id);
        Require(check.IsEnabled, "expected enabled preview checkbox");
        check.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
    }
    private static IEnumerable<DependencyObject> VisualChildren(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var element in VisualChildren(child)) yield return element;
        }
    }
    private static Button Named(DependencyObject parent, string text) => Elements(parent).OfType<Button>().Single(button => Equals(button.Content, text));
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static T ById<T>(DependencyObject parent, string id) where T : DependencyObject =>
        Elements(parent).OfType<T>().Single(item => AutomationProperties.GetAutomationId(item) == id);
    private static object? Invoke(object target, string method, params object[] args) =>
        target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static DispatcherOperation Settled() => Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 80 && !condition(); i++) await Task.Delay(25);
        Require(condition(), "WPF mock condition timed out");
    }
    private static IEnumerable<DependencyObject> Elements(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var element in Elements(child)) yield return element;
        }
    }
    internal static void Capture(Window window, string path)
    {
        window.UpdateLayout();
        var element = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
    private static void Require(bool result, string message) { if (!result) throw new InvalidOperationException(message); }
}
