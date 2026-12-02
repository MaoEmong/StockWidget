namespace StockWidget.Core;

public sealed record CatalogItem(string Symbol, string Name, string Exchange, string Country, string SecurityType)
{
    public string Display => $"{Name}  ·  {Symbol}  ·  {Exchange}  ·  {SecurityType}  ·  {(Country == "KR" ? "KRW" : "USD")}";
}
public sealed record CatalogSnapshot(DateTimeOffset FetchedAt, string Country, string[] Exchanges, CatalogItem[] Items);
public static class StockCatalog
{
    public static readonly string[] KrExchanges = ["KOSPI", "KOSDAQ", "KR_ETC"];
    public static readonly string[] UsExchanges = ["NYSE", "NASDAQ", "AMEX", "US_ETC"];
    public static string[] ExchangesFor(string country) => country switch { "KR" => KrExchanges, "US" => UsExchanges, _ => throw new ArgumentException("Unknown market", nameof(country)) };
    public static CatalogItem[] Search(IEnumerable<CatalogItem> items, string query)
    {
        var term = query.Trim(); if (term.Length == 0) return [];
        return items.Where(i => i.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || i.Symbol.Contains(term, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => i.Symbol.Equals(term, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(i => i.Name.Equals(term, StringComparison.OrdinalIgnoreCase))
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.Symbol, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
