using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace StockWidget;

internal sealed record DisplayBar(long Time, decimal? Open = null, decimal? High = null, decimal? Low = null,
    decimal? Close = null, decimal? Volume = null, bool Running = false, bool Partial = false, decimal?[]? Ma = null);

internal sealed record ChartFrame(long Revision, long View, string Currency, bool Daily, bool Demo, bool Stale,
    decimal? Price, decimal? Average, IReadOnlyList<DisplayBar> Bars, decimal? RisePrice = null, decimal? FallPrice = null, decimal? ExchangeRate = null,
    decimal? ReferencePrice = null, bool RecentTradeLookup = false)
{
    public string Type => "frame";
}

internal static class ChartDisplay
{
    internal static readonly int[] AverageLengths = [5, 20, 60, 120];

    public static IReadOnlyList<DisplayBar> Build(IReadOnlyList<ChartBar> bars, CandleInterval unit)
    {
        bool daily = unit == CandleInterval.Day;
        var result = new List<DisplayBar>();
        var totals = new decimal[AverageLengths.Length];
        int contiguous = 0;
        for (int i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            var price = bar.Price;
            bool gap = !daily && i != 0 && price.Time - bars[i - 1].Price.Time > TimeSpan.FromMinutes((int)unit);
            if (gap) result.Add(new(bars[i - 1].Price.Time.AddMinutes((int)unit).ToUnixTimeSeconds()));
            if (gap || bar.Partial || bar.InProgress) { Array.Clear(totals); contiguous = 0; }
            var means = new decimal?[AverageLengths.Length];
            if (!bar.Partial && !bar.InProgress)
            {
                contiguous++;
                for (int j = 0; j < means.Length; j++)
                {
                    int length = AverageLengths[j];
                    totals[j] += price.Close;
                    if (contiguous > length) totals[j] -= bars[i - length].Price.Close;
                    if (contiguous >= length) means[j] = totals[j] / length;
                }
            }
            long stamp = daily ? new DateTimeOffset(price.Time.Date, TimeSpan.Zero).ToUnixTimeSeconds() : price.Time.ToUnixTimeSeconds();
            if (daily && result.Count > 0 && result[^1].Time >= stamp) continue;
            result.Add(new(stamp, price.Open, price.High, price.Low, price.Close, price.Volume, bar.InProgress, bar.Partial, means));
        }
        return result;
    }
}

internal sealed class ChartSurface : Grid, IDisposable
{
    private const string Host = "stockwidget-chart.example";
    private const string Page = "https://" + Host + "/index.html";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private readonly WebView2CompositionControl view = new()
    {
        DefaultBackgroundColor = System.Drawing.Color.FromArgb(0, 0, 0, 0), AllowExternalDrop = false
    };
    private readonly TextBlock error = new() { Text = "차트 화면 준비 중…", TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(12), HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly string userData;
    private bool initialized;
    private bool disposed;
    private bool ready;
    private ChartFrame? frame;

    public event Action? Escape;
    public event Action<long>? Painted;
    public event Action<bool, int, DateTime, DateTime>? RangeChanged;
    internal ChartFrame? DisplayedFrame => frame;
    internal CoreWebView2? Browser => view.CoreWebView2;

    public ChartSurface(string dataDirectory)
    {
        userData = Path.Combine(dataDirectory, "chart-webview");
        Children.Add(view);
        Children.Add(error);
        view.Visibility = Visibility.Hidden;
        Loaded += async (_, _) => await InitializeAsync();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new SurfacePeer(this);

    private sealed class SurfacePeer(ChartSurface owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(ChartSurface);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
        protected override bool IsControlElementCore() => true;
    }

    private async Task InitializeAsync()
    {
        if (initialized || disposed) return;
        initialized = true;
        try
        {
            string assets = Path.Combine(AppContext.BaseDirectory, "ChartAssets");
            if (!File.Exists(Path.Combine(assets, "index.html")))
            { Fail("차트 파일이 없습니다. 배포 폴더 전체를 다시 풀어 주세요."); return; }
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: userData);
            if (disposed) return;
            await view.EnsureCoreWebView2Async(environment);
            if (disposed) return;
            var browser = view.CoreWebView2;
            browser.Settings.AreHostObjectsAllowed = false;
            browser.Settings.AreDefaultContextMenusEnabled = false;
            browser.Settings.AreDevToolsEnabled = false;
            browser.Settings.AreBrowserAcceleratorKeysEnabled = false;
            browser.Settings.IsZoomControlEnabled = false;
            browser.Settings.IsStatusBarEnabled = false;
            browser.SetVirtualHostNameToFolderMapping(Host, assets, CoreWebView2HostResourceAccessKind.Deny);
            browser.NavigationStarting += (_, args) => args.Cancel = args.Uri != Page;
            browser.FrameNavigationStarting += (_, args) => args.Cancel = true;
            browser.NewWindowRequested += (_, args) => args.Handled = true;
            browser.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            browser.DownloadStarting += (_, args) => args.Cancel = true;
            browser.NavigationCompleted += (_, args) => { if (!args.IsSuccess) Fail("로컬 차트 화면을 열 수 없습니다."); };
            browser.ProcessFailed += (_, _) => Fail("차트 화면이 중단되었습니다. 차트 창을 닫았다 다시 열어 주세요.");
            browser.WebMessageReceived += Message;
            view.Visibility = Visibility.Visible;
            browser.Navigate(Page);
        }
        catch (WebView2RuntimeNotFoundException) { Fail("Microsoft Edge WebView2 Runtime(x64)이 필요합니다. 사용 안내의 Microsoft 설치 파일을 이용하세요."); }
        catch (Exception error) when (error is InvalidOperationException or IOException or System.Runtime.InteropServices.COMException)
        { Fail("차트 화면을 시작하지 못했습니다. WebView2 Runtime과 설정 폴더 권한을 확인하세요."); }
    }

    private void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (disposed || args.Source != Page || args.WebMessageAsJson.Length > 150) return;
        using var json = JsonDocument.Parse(args.WebMessageAsJson);
        var message = json.RootElement;
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return;
        switch (type.GetString())
        {
            case "ready":
                ready = true;
                error.Visibility = Visibility.Collapsed;
                if (frame is not null) Send(frame);
                break;
            case "painted" when message.TryGetProperty("revision", out var revision) && revision.ValueKind == JsonValueKind.Number && revision.TryGetInt64(out long number):
                Painted?.Invoke(number);
                break;
            case "escape": Escape?.Invoke(); break;
            case "range" when message.TryGetProperty("following", out var following) &&
                following.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                ReadInt(message, "count", out long count) && count is > 0 and <= 1440 &&
                ReadInt(message, "first", out long first) && ReadInt(message, "last", out long last) && first <= last &&
                first >= -62135596800 && last <= 253402300799:
                RangeChanged?.Invoke(following.GetBoolean(), (int)count, RangeTime(first), RangeTime(last));
                break;
            case "error": Fail("차트 데이터를 화면에 표시하지 못했습니다."); break;
        }
    }

    private DateTime RangeTime(long stamp) => frame?.Daily == true ? DateTimeOffset.FromUnixTimeSeconds(stamp).UtcDateTime
        : DateTimeOffset.FromUnixTimeSeconds(stamp).LocalDateTime;

    private static bool ReadInt(JsonElement message, string name, out long number)
    {
        number = 0;
        return message.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out number);
    }

    public void SetFrame(ChartFrame value)
    {
        frame = value;
        if (ready) Send(value);
    }

    private void Send(ChartFrame value) => view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(value, Json));

    public void Latest()
    {
        if (ready) view.CoreWebView2.PostWebMessageAsJson("""{"type":"latest"}""");
    }

    private void Fail(string message)
    {
        if (disposed) return;
        ready = false;
        view.Visibility = Visibility.Hidden;
        error.Text = message;
        error.Visibility = Visibility.Visible;
    }

    public void Dispose()
    {
        disposed = true;
        ready = false;
        view.Dispose();
    }
}
