using StockWidget.Core;

static void Equal(AlertHit? actual, AlertDirection? expected)
{
    if (actual?.Direction != expected) throw new Exception($"Expected {expected}, got {actual}");
}
static void Reject(decimal average, decimal percent)
{
    try { _ = new PriceAlert(average, percent); }
    catch (ArgumentOutOfRangeException) { return; }
    throw new Exception("Invalid setting accepted");
}

Reject(0, 5); Reject(-1, 5); Reject(100, 0); Reject(100, -1);
var alert = new PriceAlert(100, 5);
Equal(alert.Observe(104.99m, true), null);
Equal(alert.Observe(105, true), AlertDirection.Up);
Equal(alert.Observe(110, true), null);
Equal(alert.Observe(99, false), null);
Equal(alert.Observe(105, true), null);
Equal(alert.Observe(104, true), null);
Equal(alert.Observe(105, true), AlertDirection.Up);
Equal(alert.Observe(95, true), AlertDirection.Down);
Equal(alert.Observe(94, true), null);
Equal(alert.Observe(96, true), null);
Equal(alert.Observe(95, true), AlertDirection.Down);
alert.Reconnect();
Equal(alert.Observe(95, false), null);
Equal(alert.Observe(95, true), AlertDirection.Down);
Equal(alert.Observe(null, true), null);
Equal(alert.Observe(0, true), null);
Console.WriteLine("PriceAlert checks passed");

var accumulator = new QuoteAccumulator();
accumulator.SetAlert(100, 5);
var origin = DateTimeOffset.UtcNow;
var hits = 0;
for (int i = 0; i < 10000; i++)
    if (accumulator.Price(i % 2 == 0 ? 105 : 100, origin.AddTicks(i), true)?.Direction == AlertDirection.Up) hits++;
if (hits != 5000) throw new Exception($"Missed high-frequency alert transitions: {hits}");
var last = accumulator.Drain();
if (last?.Price != 100 || accumulator.Drain() != null) throw new Exception("Coalescing lost latest quote or rendered twice");
accumulator.Disconnect();
var disconnected = accumulator.Drain();
if (disconnected is null || !disconnected.Stale || disconnected.Price != 100 || disconnected.PriceTime != origin.AddTicks(9999)) throw new Exception("Disconnected state lost last quote");
Equal(accumulator.Price(105, origin.AddTicks(10000), true), AlertDirection.Up);
accumulator.Price(99, origin.AddTicks(9998), false);
if (accumulator.Drain()?.Price != 105) throw new Exception("Snapshot overwrote a live quote");
var frameGate = new FrameGate(1000);
int frames = 0;
for (int ms = 0; ms < 1000; ms++) if (frameGate.TryEnter(ms)) frames++;
if (frames != 10 || frameGate.TryEnter(999)) throw new Exception($"Invalid frame rate: {frames}");
Console.WriteLine("High-frequency quote and frame checks passed");

var comparison = new QuoteAccumulator();
foreach (var (price, basis, expected) in new (decimal, decimal?, decimal?)[]
{
    (105, 100, 5), (95, 100, -5), (100, 100, 0), (105, null, null)
})
{
    comparison.Price(price, origin, true, basis);
    if (comparison.Drain()?.ChangeRate != expected) throw new Exception("Unexpected quote direction");
}
comparison.Price(105, origin, true, 100);
comparison.Disconnect();
if (comparison.Drain() is not { ChangeRate: null, Price: 105, Stale: true })
    throw new Exception("Disconnected quote kept a change-rate color");
Console.WriteLine("Quote change rate, missing reference and stale quote checks passed");

var opposite = new QuoteAccumulator();
opposite.SetAlert(110, 4.5m);
Equal(opposite.Price(105, origin, true, 100), AlertDirection.Down);
if (opposite.Drain()?.ChangeRate != 5 || Math.Round(PriceChange.Percentage(105, 110)!.Value, 2) != -4.55m ||
    PriceChange.Percentage(105, null) is not null || PriceChange.Percentage(105, 0) is not null ||
    PriceChange.Percentage(null, 110) is not null || PriceChange.Percentage(105, 105) != 0)
    throw new Exception("Prior close and average cost did not produce independent returns");
var nearThreshold = new PriceAlert(100, 5);
Equal(nearThreshold.Observe(104.999m, true), null);
Console.WriteLine("Independent returns, missing average and unrounded alert threshold checks passed");

var asymmetric = new QuoteAccumulator();
asymmetric.SetAlert(100, 4, 7);
Equal(asymmetric.Price(103.99m, origin, true), null);
var priorHit = asymmetric.Price(104, origin.AddSeconds(1), true);
if (priorHit != new AlertHit(AlertDirection.Up, 104, 100, 4)) throw new Exception("Rise threshold snapshot mismatch");
Equal(asymmetric.Price(108, origin.AddSeconds(2), true), null);
Equal(asymmetric.Price(0, origin.AddSeconds(3), true), null);
Equal(asymmetric.Price(93, origin.AddMilliseconds(1500), true), null);
var oppositeHit = asymmetric.Price(93, origin.AddSeconds(3), true);
if (oppositeHit != new AlertHit(AlertDirection.Down, 93, 100, 7)) throw new Exception("Fall boundary jump was lost");
Equal(asymmetric.SetAlert(100, 3, 7), null);
Equal(asymmetric.Price(92, origin.AddSeconds(4), true), null);
Equal(asymmetric.Price(103, origin.AddSeconds(5), true), AlertDirection.Up);
Equal(asymmetric.Price(93.01m, origin.AddSeconds(6), true), null);
Equal(asymmetric.Price(93, origin.AddSeconds(7), true), AlertDirection.Down);
asymmetric.Disconnect();
Equal(asymmetric.Price(93, origin.AddSeconds(6), true), null);
Equal(asymmetric.Price(94, origin.AddSeconds(6), false), null);
Equal(asymmetric.SetAlert(100, 3, 7), null);
Equal(asymmetric.Price(93, origin.AddSeconds(8), true), AlertDirection.Down);
Equal(asymmetric.SetAlert(100, 3, null), null);
Equal(asymmetric.Price(90, origin.AddSeconds(9), true), null);
Equal(asymmetric.Price(103, origin.AddSeconds(10), true), AlertDirection.Up);
Equal(asymmetric.SetAlert(100, null, 7), null);
Equal(asymmetric.Price(108, origin.AddSeconds(11), true), null);
Equal(asymmetric.Price(92, origin.AddSeconds(12), true), AlertDirection.Down);
Equal(asymmetric.SetAlert(100, null, null), null);
Equal(asymmetric.Price(110, origin.AddSeconds(13), true), null);
Equal(asymmetric.Price(90, origin.AddSeconds(14), true), null);
if (priorHit?.ThresholdPercent != 4 || oppositeHit?.ThresholdPercent != 7 || PriceChange.Percentage(decimal.MaxValue, 0.01m) != decimal.MaxValue)
    throw new Exception("Alert thresholds were not captured at detection or large positive rates overflowed");

var rapid = new QuoteAccumulator();
rapid.SetAlert(100, 4, 7);
for (int i = 0; i < 10000; i++)
    Equal(rapid.Price(i % 2 == 0 ? 104 : 93, origin.AddTicks(i), true), i % 2 == 0 ? AlertDirection.Up : AlertDirection.Down);
Console.WriteLine("Asymmetric boundaries, direct reversals, disabled directions, stale/recovery, snapshots and 10,000-quote checks passed");

var catalog = new[] { new CatalogItem("005930", "삼성전자", "KOSPI", "KR", "STOCK"), new CatalogItem("AAPL", "애플", "NASDAQ", "US", "STOCK") };
if (StockCatalog.Search(catalog, "삼성").Single().Symbol != "005930" || StockCatalog.Search(catalog, "005930").Single().Country != "KR" || StockCatalog.Search(catalog, "애플").Single().Symbol != "AAPL" || StockCatalog.Search(catalog, "aapl").Single().Country != "US" || StockCatalog.Search(catalog, "없는종목").Length != 0 || StockCatalog.Search(catalog, " ").Length != 0) throw new Exception("검색 필터 실패");
Console.WriteLine("Stock catalog search checks passed");
