namespace StockWidget;

internal sealed record ChartBar(Candle Price, bool InProgress = false, bool Partial = false);
internal sealed record MarketSession(DateOnly TradingDay, string Name, DateTimeOffset Start, DateTimeOffset End);

internal sealed class LiveCandleSeries(string currency)
{
    private readonly SortedDictionary<DateTimeOffset, Candle> history = new();
    private readonly SortedDictionary<DateTimeOffset, ChartBar> observed = new();
    private readonly HashSet<decimal> pricesAtLatestTime = new();
    private DateTimeOffset? latestTime;
    private DateTimeOffset? continuousSince;
    private long epoch;
    private bool connected;

    public static DateTimeOffset MinuteOf(DateTimeOffset timestamp) =>
        new(timestamp.UtcTicks - timestamp.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero);

    public void SetConnection(long generation, bool ready, DateTimeOffset now)
    {
        if (epoch == generation && connected == ready) return;
        if (connected && observed.Count != 0)
        {
            var latest = observed.Last();
            if (latest.Key.AddMinutes(1) > now)
                observed[latest.Key] = latest.Value with { Partial = true };
        }
        epoch = generation;
        connected = ready;
        continuousSince = ready ? now : null;
    }

    public void Clear()
    {
        history.Clear();
        observed.Clear();
        latestTime = null;
        pricesAtLatestTime.Clear();
        continuousSince = null;
        connected = false;
    }

    public string? RejectTrade(long generation, DateTimeOffset timestamp, decimal value, string? tradeCurrency, DateTimeOffset now)
    {
        if (!connected || generation != epoch) return "inactive-stream";
        if (tradeCurrency != currency) return "currency-or-offset";
        if (value <= 0 || timestamp > now.AddSeconds(2) || now - timestamp > TimeSpan.FromMinutes(2)) return "invalid-price-or-time";
        if (timestamp < latestTime) return "out-of-order";
        if (timestamp != latestTime)
        {
            pricesAtLatestTime.Clear();
            latestTime = timestamp;
        }
        if (!pricesAtLatestTime.Add(value)) return "duplicate";
        var minute = MinuteOf(timestamp);
        if (observed.TryGetValue(minute, out var old))
        {
            var price = old.Price;
            observed[minute] = old with { Price = price with { High = Math.Max(price.High, value), Low = Math.Min(price.Low, value), Close = value } };
        }
        else observed[minute] = new(new(minute, value, value, value, value), Partial: continuousSince > minute);
        Trim();
        return null;
    }

    public bool Trade(long generation, DateTimeOffset timestamp, decimal value, string tradeCurrency, DateTimeOffset now) =>
        RejectTrade(generation, timestamp, value, tradeCurrency, now) is null;

    public void MergeHistory(IEnumerable<Candle> candles)
    {
        foreach (var candle in candles)
            if (candle.Time == MinuteOf(candle.Time)) history[candle.Time] = candle;
        Trim();
    }

    private void Trim()
    {
        while (history.Count > 720) history.Remove(history.First().Key);
        while (observed.Count > 720) observed.Remove(observed.First().Key);
    }

    public IReadOnlyList<ChartBar> Minutes(DateTimeOffset now)
    {
        var minutes = new SortedDictionary<DateTimeOffset, ChartBar>();
        foreach (var (time, price) in history) minutes[time] = new(price, time.AddMinutes(1) > now);
        foreach (var (time, live) in observed)
        {
            var price = live.Price;
            if (history.TryGetValue(time, out var rest))
                price = price with { Open = rest.Open, High = Math.Max(rest.High, price.High), Low = Math.Min(rest.Low, price.Low), Volume = rest.Volume };
            minutes[time] = live with { Price = price, InProgress = time.AddMinutes(1) > now };
        }
        return minutes.Values.ToArray();
    }

    public static (IReadOnlyList<ChartBar> Bars, int Unclassified) Group(
        IReadOnlyList<ChartBar> minutes, int width, IReadOnlyList<MarketSession> sessions, DateTimeOffset now)
    {
        var groups = new SortedDictionary<DateTimeOffset, (DateTimeOffset End, List<ChartBar> Bars)>();
        int unclassified = 0;
        foreach (var minute in minutes)
        {
            var time = minute.Price.Time;
            var matches = sessions.Where(session => time >= session.Start && time.AddMinutes(1) <= session.End).Take(2).ToArray();
            if (matches.Length != 1) { unclassified++; continue; }
            var session = matches[0];
            var bucket = (time - session.Start).Ticks / (width * TimeSpan.TicksPerMinute);
            var start = session.Start.AddMinutes(bucket * width);
            if (!groups.TryGetValue(start, out var group))
            {
                var nominalEnd = start.AddMinutes(width);
                group = (nominalEnd < session.End ? nominalEnd : session.End, new());
                groups.Add(start, group);
            }
            group.Bars.Add(minute);
        }
        return (groups.Select(item =>
        {
            var (start, group) = item;
            var bars = group.Bars;
            bool complete = bars.Count == width && !bars.Any(bar => bar.Partial || bar.InProgress);
            decimal? volume = complete && bars.All(bar => bar.Price.Volume.HasValue)
                ? bars.Sum(bar => bar.Price.Volume) : null;
            return new ChartBar(new(start, bars[0].Price.Open, bars.Max(bar => bar.Price.High),
                bars.Min(bar => bar.Price.Low), bars[^1].Price.Close, volume), group.End > now,
                bars.Count < width || bars.Any(bar => bar.Partial));
        }).ToArray(), unclassified);
    }
}
