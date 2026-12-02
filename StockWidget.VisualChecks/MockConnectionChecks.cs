using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using StockWidget;
using StockWidget.Core;

internal static class MockConnectionChecks
{
    public static int Run(string root)
    {
        var output = Path.Combine(Path.GetFullPath(root), "mock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/StockWidget;component/WidgetTheme.xaml") });
        app.Startup += async (_, _) =>
        {
            try { await CheckAsync(output); app.Shutdown(); }
            catch (Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); }
        };
        return app.Run();
    }

    private static async Task CheckAsync(string output)
    {
        CheckNotification();
        int attempts = 0;
        int active = 0;
        int peak = 0;
        bool reject = false;
        var code = "005930";
        async Task Mock(TossClient _, Action<string> status, Action<QuoteUpdate> update, CancellationToken ct)
        {
            attempts++;
            active++;
            peak = Math.Max(peak, active);
            try
            {
                status("토스 연결 중");
                await Task.Delay(120, ct);
                if (reject) { status("연결 실패 · 모의 인증 거부"); return; }
                status("연결됨");
                update(new("KR", code, 105, null, null, DateTimeOffset.UtcNow, true));
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally { active--; }
        }

        var settingsPath = Path.Combine(output, "settings.json");
        File.WriteAllText(settingsPath, """{"Pinned":false,"BarMode":false,"Stocks":[{"Market":"KR","Symbol":"005930","Name":"삼성전자","Average":110,"Percent":50}]}""");
        Environment.SetEnvironmentVariable("STOCK_WIDGET_DATA_DIR", output);
        var window = await Open();
        Require(Status(window).Contains("저장된 토스 키가 없습니다"), "missing-key demo guidance");
        Require(attempts == 0, "new installation attempted live authentication");
        await Close(window);
        Require(Read().UseLiveQuotes is null, "automatic demo was saved as explicit demo");

        SecretStore.Write(output, "fixture-client-id", "fixture-client-secret");
        var credentialsPath = Path.Combine(output, "credentials.dat");
        var before = File.ReadAllBytes(credentialsPath);
        window = await Open();
        Require(Status(window).Contains("토스 연결 중"), "legacy connection did not start");
        Invoke(window, "ToggleSettings", window, new RoutedEventArgs());
        await Settle();
        var settings = window.OwnedWindows.OfType<SettingsWindow>().Single();
        Click(ButtonFor(settings, "토스 연결 설정"));
        await Settle();
        var credentials = window.OwnedWindows.OfType<CredentialsWindow>().Single();
        Click(ButtonFor(credentials, "저장 키로 연결"));
        Click(ButtonFor(credentials, "저장 키로 연결"));
        await Task.Delay(260);
        Require(Status(window) == "연결됨" && attempts == 1, "duplicate live session");
        Require(Texts(credentials).Any(block => block.Text.Contains("저장된 토스 키가 있습니다")), "saved-key status missing");
        var stock = (Stock)((ListBox)window.FindName("Stocks")).Items[0];
        Require(stock is { Price: 105, ChangeRate: null, AverageReturnDirection: "Down" }, "mock live quote and average-cost direction");
        CheckText(window, "PriorReturn", "—", "#FFF5F8FF");
        CheckText(window, "AverageReturn", "-4.55", "#FF83B5FF");
        stock.Render(new QuoteView(105, 104, 106, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, false, 5));
        await Settle();
        CheckText(window, "PriorReturn", "+5.00", "#FFFF777C");
        CheckText(window, "AverageReturn", "-4.55", "#FF83B5FF");
        var average = Descendants(settings).OfType<TextBox>().Single(box => AutomationProperties.GetAutomationId(box) == "Average");
        using (File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            average.Text = "90";
            Click(ButtonFor(settings, "알림 저장"));
            await Settle();
            Require(stock.Average == 110 && stock.Thresholds == new AlertThresholds(50, 50) &&
                Read().Stocks[0].Average == 110, "write failure partially applied new settings");
        }
        average.Text = "100";
        Click(ButtonFor(settings, "알림 저장"));
        await Settle();
        CheckText(window, "AverageReturn", "+5.00", "#FFFF777C");
        Require(stock.Price == 105 && attempts == 1 && stock.Thresholds == new AlertThresholds(50, 50), "average edit needed another quote or overwrote the alert thresholds");
        average.Text = "105";
        Click(ButtonFor(settings, "알림 저장"));
        await Settle();
        CheckText(window, "AverageReturn", "0.00", "#FFF5F8FF");
        Click(ButtonFor(settings, "알림 해제"));
        await Settle();
        CheckText(window, "AverageReturn", "0.00", "#FFF5F8FF");
        Click(ButtonFor(settings, "평단 지우기"));
        await Settle();
        CheckText(window, "AverageReturn", "—", "#FFF5F8FF");
        average.Text = "110";
        foreach (string id in new[] { "RisePercent", "FallPercent" })
            Descendants(settings).OfType<TextBox>().Single(box => AutomationProperties.GetAutomationId(box) == id).Text = "50";
        Click(ButtonFor(settings, "알림 저장"));
        Require(before.SequenceEqual(File.ReadAllBytes(credentialsPath)), "saved credential unexpectedly rewritten");
        Require(Read().UseLiveQuotes == true && Read().Stocks[0] is { Average: 110, Thresholds: { RisePercent: 50, FallPercent: 50 } }, "live preference or existing alert lost");
        await Close(window);

        window = await Open();
        await Task.Delay(250);
        Require(attempts == 2 && Status(window) == "연결됨", "explicit live preference did not restore");
        Invoke(window, "ChooseDemo");
        await Close(window);
        window = await Open();
        Require(attempts == 2 && Status(window).Contains("실제 가격이 아닙니다"), "explicit demo attempted authentication");
        Require(Read().UseLiveQuotes == false, "explicit demo preference not saved");

        reject = true;
        Invoke(window, "ToggleSettings", window, new RoutedEventArgs());
        await Settle();
        settings = window.OwnedWindows.OfType<SettingsWindow>().Single();
        Click(ButtonFor(settings, "토스 연결 설정"));
        await Settle();
        credentials = window.OwnedWindows.OfType<CredentialsWindow>().Single();
        Click(ButtonFor(credentials, "새 키 저장 후 연결"));
        Require(Texts(credentials).Any(block => block.Text.Contains("모두 입력")), "empty pair was accepted");
        Descendants(credentials).OfType<TextBox>().Single().Text = "replacement-id";
        Descendants(credentials).OfType<PasswordBox>().Single().Password = "replacement-secret";
        Click(ButtonFor(credentials, "새 키 저장 후 연결"));
        await Task.Delay(210);
        Require(Status(window).StartsWith("연결 실패") && attempts == 3, "simulated failure not exposed");
        Require(Texts(credentials).Any(block => block.Text.Contains("보호하여 저장했습니다")), "save and connection states not independent");
        Require(!before.SequenceEqual(File.ReadAllBytes(credentialsPath)) &&
            Descendants(credentials).OfType<PasswordBox>().Single().Password.Length == 0, "key was not replaced or input left populated");
        Require(!File.ReadAllText(settingsPath).Contains("replacement") &&
            !Texts(credentials).Any(block => block.Text.Contains("replacement")), "credential leaked into settings or status");
        Require(peak == 1, "connection attempts overlapped");
        await Close(window);
        Console.WriteLine("Isolated mock: DPAPI, mode restore, duplicate guard and rejection; independent red/blue/neutral return colors, missing returns and average edits without a new quote passed.");

        Settings Read() => JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsPath))!;
        async Task<MainWindow> Open()
        {
            var main = new MainWindow(Mock);
            main.Show();
            await Settle();
            return main;
        }
        async Task Close(MainWindow main) { main.Close(); await Settle(); }
    }

    private static void CheckNotification()
    {
        var quotes = new StockWidget.Core.QuoteAccumulator();
        var now = DateTimeOffset.UtcNow;
        quotes.SetAlert(100, 4, 7);
        var rise = quotes.Price(104, now, true)!;
        var fall = quotes.Price(93, now.AddSeconds(1), true)!;
        quotes.SetAlert(110, 8, 9);
        var riseMessage = AlertNotification.From("삼성전자", "KRW", rise, false);
        var fallMessage = AlertNotification.From("삼성전자", "KRW", fall, true);
        Require(riseMessage.Title == "평단가 상승 알림" && riseMessage.Body.Contains("+4% 기준") &&
            riseMessage.Body.Contains($"평단 {100m:N2} KRW") && fallMessage.Title == "예시 시세 평단가 하락 알림" &&
            fallMessage.Body.Contains("−7% 기준") && fallMessage.Body.Contains($"현재가 {93m:N2}"),
            "notification text did not retain the captured thresholds, direction or price after edits");
        Console.WriteLine("Notification titles and bodies retain the evaluated direction, average and thresholds across setting changes.");
    }

    private static DispatcherOperation Settle() => Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    private static string Status(MainWindow window) => ((TextBlock)window.FindName("Status")).Text;
    private static void Invoke(MainWindow window, string method, params object[] args) =>
        typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject element)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
    private static IEnumerable<TextBlock> Texts(Window window) => Descendants(window).OfType<TextBlock>();
    private static Button ButtonFor(Window window, string label) => Descendants(window).OfType<Button>().Single(button => Equals(button.Content, label));
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject element)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            var child = VisualTreeHelper.GetChild(element, index);
            yield return child;
            foreach (var nested in VisualDescendants(child)) yield return nested;
        }
    }

    private static void CheckText(MainWindow window, string id, string text, string brush)
    {
        var value = VisualDescendants(window).OfType<TextBlock>().Single(block => AutomationProperties.GetAutomationId(block) == id);
        text = text.Replace(".", System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator);
        Require(value.Text.StartsWith(text) && value.Foreground.ToString() == brush, $"Return value or brush mismatch for {id}");
    }
}
