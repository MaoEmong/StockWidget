using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StockWidget;

internal static class Program
{
    [STAThread] private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--recent-prices")
        {
            Environment.ExitCode = RecentPriceChecks.Run(args[1]);
            return;
        }
        if (args.Length > 0 && args[0] == "--won-prices")
        {
            Environment.ExitCode = WonPriceChecks.Run(args[1]);
            return;
        }
        if (args.Length > 0 && args[0] == "--holdings")
        {
            Environment.ExitCode = HoldingsChecks.Run(args[1]);
            return;
        }
        if (args.Length > 0 && args[0] == "--live-chart")
        {
            Environment.ExitCode = LiveChartChecks.Run(args[1]);
            return;
        }
        if (args.Length > 0 && args[0] == "--chart")
        {
            Environment.ExitCode = ChartChecks.Run(args.ElementAtOrDefault(1));
            return;
        }
        if (args.Length > 0 && args[0] == "--ranking")
        {
            Environment.ExitCode = RankingChecks.Run(args[1]);
            return;
        }
        if (args.Length > 0 && args[0] == "--mock-connection")
        {
            Environment.ExitCode = MockConnectionChecks.Run(args[1]);
            return;
        }
        var output = Path.GetFullPath(args[0]); Directory.CreateDirectory(output);
        var isolated = Path.Combine(output, "settings"); Directory.CreateDirectory(isolated);
        File.WriteAllText(Path.Combine(isolated, "settings.json"), """{"Pinned":false,"BarMode":false,"Stocks":[{"Market":"KR","Symbol":"005930","Name":"삼성전자"},{"Market":"US","Symbol":"AAPL","Name":"애플"},{"Market":"US","Symbol":"NVDA","Name":"엔비디아"},{"Market":"US","Symbol":"TSLA","Name":"테슬라"}]}""");
        Environment.SetEnvironmentVariable("STOCK_WIDGET_DATA_DIR", isolated);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/StockWidget;component/WidgetTheme.xaml") });
        var window = new MainWindow();
        var type = typeof(MainWindow);
        void Invoke(string method, params object?[] values) => type.GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, values);
        void Capture(string name)
        {
            var size = new Size(window.Width, window.Height); var content = (UIElement)window.Content; content.Measure(size); content.Arrange(new Rect(size)); content.UpdateLayout();
            var image = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32); image.Render(content);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); using var file = File.Create(Path.Combine(output, name)); encoder.Save(file);
        }
        Invoke("ApplyMode"); Invoke("StartDemo", "예시 시세"); Invoke("RenderQuotes"); Capture("small.png");
        Invoke("ToggleMode", null, new RoutedEventArgs()); Capture("ticker.png");
        window.Close(); app.Shutdown(); Console.WriteLine("Captured WPF visuals: small.png, ticker.png");
    }
}
