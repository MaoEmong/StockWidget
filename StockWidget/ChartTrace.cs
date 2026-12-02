using System.Diagnostics.Tracing;

namespace StockWidget;

[EventSource(Name = "StockWidget-Chart")]
internal sealed class ChartTrace : EventSource
{
    public static readonly ChartTrace Log = new();

    [Event(1)]
    public void Tick(string stage, string market, string symbol, long exchangeUnixMs, string result)
    {
        if (IsEnabled()) WriteEvent(1, stage, market, symbol, exchangeUnixMs, result);
    }

    [Event(2)]
    public void Frame(string market, string symbol, string unit, long revision, long tickUnixMs, long barUnixMs, int count)
    {
        if (IsEnabled()) WriteEvent(2, market, symbol, unit, revision, tickUnixMs, barUnixMs, count);
    }

    [NonEvent]
    public void Quote(string stage, string market, string symbol, DateTimeOffset time, string result) =>
        Tick(stage, market, symbol, time.ToUnixTimeMilliseconds(), result);
}
