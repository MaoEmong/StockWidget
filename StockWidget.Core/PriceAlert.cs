namespace StockWidget.Core;

public enum AlertDirection { Up, Down }
public sealed record AlertHit(AlertDirection Direction, decimal Price, decimal Average, decimal ThresholdPercent);

/// <summary>One independent pair of thresholds for one instrument.</summary>
public sealed class PriceAlert
{
    public static decimal? Boundary(decimal? average, decimal? percent, AlertDirection direction)
    {
        if (average is not > 0 || percent is not > 0) return null;
        try
        {
            var ratio = percent.Value / 100;
            decimal price = average.Value * (direction == AlertDirection.Up ? 1 + ratio : 1 - ratio);
            return price > 0 ? price : null;
        }
        catch (OverflowException) { return null; }
    }

    public decimal Average { get; private set; }
    public decimal? RisePercent { get; private set; }
    public decimal? FallPercent { get; private set; }
    private bool upTriggered;
    private bool downTriggered;

    public PriceAlert(decimal average, decimal percent) : this(average, percent, percent) { }

    public PriceAlert(decimal average, decimal? risePercent, decimal? fallPercent) => Reconfigure(average, risePercent, fallPercent);

    internal void Reconfigure(decimal average, decimal? risePercent, decimal? fallPercent)
    {
        if (average <= 0) throw new ArgumentOutOfRangeException(nameof(average));
        if (risePercent is <= 0) throw new ArgumentOutOfRangeException(nameof(risePercent));
        if (fallPercent is <= 0) throw new ArgumentOutOfRangeException(nameof(fallPercent));
        if (Average != average || RisePercent != risePercent) upTriggered = false;
        if (Average != average || FallPercent != fallPercent) downTriggered = false;
        Average = average;
        RisePercent = risePercent;
        FallPercent = fallPercent;
    }

    // Pass only fresh, valid observations. An unavailable/stale observation must not change state.
    public AlertHit? Observe(decimal? price, bool fresh)
    {
        if (!fresh || price is not decimal value || PriceChange.Percentage(value, Average) is not decimal change) return null;
        bool above = RisePercent is decimal rise && change >= rise;
        bool below = FallPercent is decimal fall && change <= -fall;
        bool hitUp = above && !upTriggered;
        bool hitDown = below && !downTriggered;
        upTriggered = above;
        downTriggered = below;
        if (hitUp) return new(AlertDirection.Up, value, Average, RisePercent.GetValueOrDefault());
        if (hitDown) return new(AlertDirection.Down, value, Average, FallPercent.GetValueOrDefault());
        return null;
    }

    // The first fresh value after reconnect is evaluated even if the last value was outside.
    public void Reconnect() { upTriggered = false; downTriggered = false; }
}
