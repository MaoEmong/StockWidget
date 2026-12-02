using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using StockWidget;
using StockWidget.Core;

internal static class Program
{
    [STAThread] private static void Main()
    {
        _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var basePath = Path.Combine(Environment.CurrentDirectory, "artifacts", "search-checks", Guid.NewGuid().ToString("N"));
        foreach (var scenario in new[] { "first", "stale", "manual", "failed" })
        {
            var path = Path.Combine(basePath, scenario); Directory.CreateDirectory(path);
            var items = new[] { new CatalogItem("005930", "삼성전자", "KOSPI", "KR", "STOCK") };
            if (scenario != "first") File.WriteAllText(Path.Combine(path, "stock-catalog-KR.json"), JsonSerializer.Serialize(new CatalogSnapshot(DateTimeOffset.UtcNow.AddDays(scenario == "manual" ? 0 : -2), "KR", StockCatalog.KrExchanges, items)));
            var mock = new TossClient(); var window = new StockSearchWindow(path, "KR", () => mock, (_, _, _) => null, System.Windows.Media.Brushes.Black);
            var fields = BindingFlags.NonPublic | BindingFlags.Instance;
            var query = (TextBox)typeof(StockSearchWindow).GetField("query", fields)!.GetValue(window)!; query.Text = "삼성";
            var status = (TextBlock)typeof(StockSearchWindow).GetField("message", fields)!.GetValue(window)!;
            var task = (Task)typeof(StockSearchWindow).GetMethod("SearchAsync", fields)!.Invoke(window, [scenario == "manual"])!;
            if (task.IsCompleted || !status.Text.Contains("국내 거래소의 종목 목록을 불러오는 중")) throw new Exception($"{scenario}: loading state missing");
            if (scenario == "failed") mock.Completion.SetException(new IOException("mock"));
            else mock.Completion.SetResult(new CatalogSnapshot(DateTimeOffset.UtcNow, "KR", StockCatalog.KrExchanges, items));
            var frame = new DispatcherFrame(); task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default); Dispatcher.PushFrame(frame); task.GetAwaiter().GetResult();
            if (scenario == "failed") { if (!status.Text.Contains("오래된 저장 목록") || !status.Text.Contains("조회에 실패")) throw new Exception("failed: stale fallback missing"); }
            else if (!status.Text.Contains("1개 결과")) throw new Exception($"{scenario}: result missing");
            window.Close();
        }
        Console.WriteLine("Search loading, refresh, failure and stale fallback checks passed");
    }
}
namespace StockWidget
{
    sealed class TossClient
    {
        public TaskCompletionSource<CatalogSnapshot> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<CatalogSnapshot> GetCatalogAsync(string country, CancellationToken token) => Completion.Task;
    }
}
