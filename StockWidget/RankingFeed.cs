using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace StockWidget;

internal sealed record RankingValue(decimal Percent, DateTimeOffset RankedAt, DateTimeOffset FetchedAt);

// Called on the widget dispatcher. The HTTP client has no authentication or WebSocket responsibilities.
internal sealed class RankingFeed(HttpClient http, TimeProvider clock) : IDisposable
{
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(1);
    internal static readonly TimeSpan MaximumAge = TimeSpan.FromMinutes(3);

    private readonly Dictionary<string, MarketState> markets = new() { ["KR"] = new(), ["US"] = new() };
    private object? session;
    private string? currentToken;
    private string? rejectedToken;
    private DateTimeOffset throttleUntil;

    private sealed class MarketState
    {
        public DateTimeOffset NextRequest { get; set; }
        public DateTimeOffset LatestRankedAt { get; set; }
        public bool Pending { get; set; }
        public Dictionary<(string Symbol, string Currency), RankingValue> Values { get; set; } = new();
    }

    public void SetSession(object? value)
    {
        if (ReferenceEquals(value, session)) return;
        session = value;
        currentToken = null;
        foreach (var state in markets.Values) state.Values.Clear();
        // Preserve request throttles and the highest observed aggregate time across reconnects.
    }

    public RankingValue? Find(string market, string symbol, string currency)
    {
        if (markets.TryGetValue(market, out var state) && state.Values.TryGetValue((symbol.ToUpperInvariant(), currency), out var result)
            && IsFresh(result.RankedAt, clock.GetUtcNow())) return result;
        return null;
    }

    public async Task PollAsync(IEnumerable<string> activeMarkets, string? token, DateTimeOffset expiry, CancellationToken canceled)
    {
        var now = clock.GetUtcNow();
        if (session is null || canceled.IsCancellationRequested || token is null || now >= expiry)
        {
            currentToken = null;
            foreach (var state in markets.Values) state.Values.Clear();
            return;
        }

        currentToken = token;
        if (token == rejectedToken || now < throttleUntil) return;
        var requests = new List<Task>();
        foreach (string market in activeMarkets.Distinct())
        {
            if (token == rejectedToken || clock.GetUtcNow() < throttleUntil) break;
            if (!markets.TryGetValue(market, out var state) || state.Pending || now < state.NextRequest) continue;
            requests.Add(FetchAsync(market, state, session, token, expiry, canceled));
        }
        await Task.WhenAll(requests);
    }

    private async Task FetchAsync(string market, MarketState state, object startedIn, string token, DateTimeOffset expiry, CancellationToken ct)
    {
        state.Pending = true;
        state.NextRequest = clock.GetUtcNow() + RefreshInterval;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"api/v1/rankings?type=MARKET_TRADING_AMOUNT&marketCountry={market}&duration=realtime&count=100");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await http.SendAsync(request, ct);
            var receivedAt = clock.GetUtcNow();
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retry = response.Headers.RetryAfter;
                var resume = retry?.Date ?? receivedAt + (retry?.Delta ?? RefreshInterval);
                if (resume > throttleUntil) throttleUntil = resume;
            }
            if (!IsCurrent(startedIn, token, expiry, ct)) return;
            if (response.StatusCode == HttpStatusCode.Unauthorized) rejectedToken = token;
            if (!response.IsSuccessStatusCode) { state.Values.Clear(); return; }

            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (!IsCurrent(startedIn, token, expiry, ct)) return;
            var result = body.RootElement.GetProperty("result");
            if (!TryRankedAt(result, out var rankedAt))
            {
                state.Values.Clear();
                return;
            }

            if (rankedAt < state.LatestRankedAt) return;
            if (!IsFresh(rankedAt, clock.GetUtcNow())) { state.Values.Clear(); return; }
            state.LatestRankedAt = rankedAt;
            state.Values = ReadValues(result.GetProperty("rankings"), market == "KR" ? "KRW" : "USD", rankedAt, receivedAt);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            if (IsCurrent(startedIn, token, expiry, ct)) state.Values.Clear();
        }
        finally { state.Pending = false; }
    }

    private bool IsCurrent(object startedIn, string token, DateTimeOffset expiry, CancellationToken ct) =>
        ReferenceEquals(session, startedIn) && token == currentToken && token != rejectedToken && !ct.IsCancellationRequested && clock.GetUtcNow() < expiry;

    private static bool IsFresh(DateTimeOffset rankedAt, DateTimeOffset now) => rankedAt <= now && now - rankedAt <= MaximumAge;

    private static bool TryRankedAt(JsonElement result, out DateTimeOffset rankedAt)
    {
        rankedAt = default;
        return result.TryGetProperty("rankedAt", out var property) && property.ValueKind == JsonValueKind.String &&
            property.TryGetDateTimeOffset(out rankedAt) && property.GetString() is { Length: > 19 } timestamp &&
            (timestamp.EndsWith('Z') || timestamp.LastIndexOf('+') > 18 || timestamp.LastIndexOf('-') > 18);
    }

    private static Dictionary<(string Symbol, string Currency), RankingValue> ReadValues(
        JsonElement items, string currency, DateTimeOffset rankedAt, DateTimeOffset receivedAt)
    {
        var values = new Dictionary<(string, string), RankingValue>();
        var seen = new HashSet<string>();
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("symbol", out var symbolProperty) ||
                symbolProperty.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(symbolProperty.GetString()) ||
                !item.TryGetProperty("currency", out var itemCurrency) || itemCurrency.ValueKind != JsonValueKind.String || itemCurrency.GetString() != currency)
                continue;
            var symbol = symbolProperty.GetString()!.ToUpperInvariant();
            var key = (symbol, currency);
            if (!seen.Add(symbol)) { values.Remove(key); continue; }
            if (!item.TryGetProperty("price", out var price) || price.ValueKind != JsonValueKind.Object ||
                !price.TryGetProperty("changeRate", out var rate) || rate.ValueKind != JsonValueKind.String ||
                !decimal.TryParse(rate.GetString(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var fraction) ||
                fraction > decimal.MaxValue / 100 || fraction < -1)
                continue;
            values[key] = new(fraction * 100, rankedAt, receivedAt);
        }
        return values;
    }

    public void Dispose() => http.Dispose();
}
