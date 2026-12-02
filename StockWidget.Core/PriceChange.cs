namespace StockWidget.Core;

public static class PriceChange
{
    public static decimal? Percentage(decimal? price, decimal? basis)
    {
        if (price is not > 0 || basis is not > 0) return null;
        try { return (price.Value - basis.Value) / basis.Value * 100m; }
        catch (OverflowException) { return decimal.MaxValue; }
    }
}
