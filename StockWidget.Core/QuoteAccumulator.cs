namespace StockWidget.Core;

public record QuoteView(decimal? Price, decimal? Bid, decimal? Ask, DateTimeOffset? PriceTime, DateTimeOffset? BookTime, bool Stale, decimal? ChangeRate = null,
    bool SnapshotPrice = false, DateTimeOffset? PriceReceived = null, bool RecentTradeLookup = false);

// Receives each accepted quote independently of rendering. All state is guarded by one lock.
public sealed class QuoteAccumulator
{
    private readonly object gate = new();
    private PriceAlert? alert;
    private decimal? price, bid, ask, changeRate;
    private DateTimeOffset? priceTime, bookTime, priceReceived;
    private bool snapshotPrice, recentTradeLookup, livePriceSeen, liveBookSeen, stale = true, dirty = true;

    public bool HasPrice { get { lock (gate) return price.HasValue; } }

    public AlertHit? SetAlert(decimal? average, decimal? percent) => SetAlert(average, percent, percent);

    public AlertHit? SetAlert(decimal? average, decimal? risePercent, decimal? fallPercent)
    {
        lock (gate)
        {
            if (average is not > 0 || (risePercent is not > 0 && fallPercent is not > 0))
            {
                alert = null;
                return null;
            }
            risePercent = risePercent is > 0 ? risePercent : null;
            fallPercent = fallPercent is > 0 ? fallPercent : null;
            if (alert is null) alert = new PriceAlert(average.Value, risePercent, fallPercent);
            else alert.Reconfigure(average.Value, risePercent, fallPercent);
            return alert.Observe(price, !stale);
        }
    }
    public void Disconnect(bool clear = false)
    {
        lock (gate) { stale = true; changeRate = null; livePriceSeen = liveBookSeen = false; alert?.Reconnect(); if (clear) { price = bid = ask = null; priceTime = bookTime = priceReceived = null; } dirty = true; }
    }
    public AlertHit? Price(decimal value, DateTimeOffset time, bool fresh, decimal? comparisonPrice = null) =>
        Price(value, time, fresh, out _, comparisonPrice);

    public AlertHit? Price(decimal value, DateTimeOffset time, bool fresh, out bool accepted, decimal? comparisonPrice = null)
    {
        lock (gate) {
            accepted = value > 0 && (fresh || !livePriceSeen) && !(time < priceTime) &&
                (fresh || time != priceTime || snapshotPrice);
            if (!accepted) return null;
            price = value; priceTime = time; priceReceived = DateTimeOffset.UtcNow; snapshotPrice = !fresh; stale = !fresh; dirty = true;
            recentTradeLookup = false;
            changeRate = PriceChange.Percentage(value, comparisonPrice);
            if (!fresh) return null;
            livePriceSeen = true;
            return alert?.Observe(value, true);
        }
    }
    public bool TrySeedRecentTrade(decimal value, DateTimeOffset time)
    {
        lock (gate)
        {
            if (price.HasValue || value <= 0) return false;
            price = value;
            priceTime = time;
            priceReceived = DateTimeOffset.UtcNow;
            snapshotPrice = recentTradeLookup = stale = dirty = true;
            return true;
        }
    }
    public void Book(decimal? bestBid, decimal? bestAsk, DateTimeOffset time, bool fresh)
    {
        lock (gate) { if ((!fresh && liveBookSeen) || time < bookTime) return; bid = bestBid; ask = bestAsk; bookTime = time; liveBookSeen |= fresh; dirty = true; }
    }
    public QuoteView? Drain()
    {
        lock (gate) { if (!dirty) return null; dirty = false; return new(price, bid, ask, priceTime, bookTime, stale, changeRate, snapshotPrice, priceReceived, recentTradeLookup); }
    }
}

// Shared by a render loop; timestamp units are defined by the supplied monotonic frequency.
public sealed class FrameGate(long frequency)
{
    private readonly long interval = frequency > 0 ? (frequency + 9) / 10 : throw new ArgumentOutOfRangeException(nameof(frequency));
    private long? last;
    public bool TryEnter(long now) { if (last is long previous && now - previous < interval) return false; last = now; return true; }
}
