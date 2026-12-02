using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace StockWidget;

internal sealed record HoldingsAccount(int Sequence, string Label);
internal sealed record Holding(string Market, string Symbol, string Name, string Currency, decimal Quantity, decimal? Average);
internal sealed record HoldingsResult<T>(IReadOnlyList<T> Items, string? Error = null, int Skipped = 0);

internal sealed class HoldingsSession(long generation, string token, DateTimeOffset expires)
{
    public long Generation { get; } = generation;
    public string Token { get; } = token;
    public DateTimeOffset Expires { get; } = expires;
}

internal sealed class HoldingsClient(HttpClient http) : IDisposable
{
    public Task<HoldingsResult<HoldingsAccount>> Accounts(HoldingsSession session, CancellationToken ct) =>
        Read("api/v1/accounts", session, null, ParseAccounts, ct);

    public Task<HoldingsResult<Holding>> Holdings(HoldingsSession session, HoldingsAccount account, CancellationToken ct) =>
        Read("api/v1/holdings", session, account.Sequence, ParseHoldings, ct);

    private async Task<HoldingsResult<T>> Read<T>(string path, HoldingsSession session, int? account,
        Func<JsonElement, HoldingsResult<T>> parse, CancellationToken ct)
    {
        if (session.Expires <= DateTimeOffset.UtcNow) return new([], "토스 연결이 만료됐습니다. 연결을 확인하세요.");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
            if (account is int sequence) request.Headers.Add("X-Tossinvest-Account", sequence.ToString(CultureInfo.InvariantCulture));
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                string message = response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "토스가 조회 인증을 거부했습니다. 연결 상태를 확인하세요.",
                    HttpStatusCode.Forbidden => "보유 종목을 조회할 수 없습니다. 토스 권한과 허용 IP를 확인하세요.",
                    HttpStatusCode.TooManyRequests => RateLimit(response.Headers.RetryAfter),
                    _ => "토스가 조회에 응답하지 못했습니다. 잠시 후 다시 시도하세요."
                };
                return new([], message);
            }
            using var body = await response.Content.ReadAsStreamAsync(ct);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: ct);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("result", out var result)
                ? parse(result) : new([], "토스 조회 응답의 형식을 확인할 수 없습니다.");
        }
        catch (JsonException) { return new([], "토스 조회 응답의 형식을 확인할 수 없습니다."); }
        catch (Exception error) when (!ct.IsCancellationRequested && (error is HttpRequestException or OperationCanceledException or IOException))
        { return new([], "토스 응답을 받지 못했습니다. 연결을 확인하세요."); }
    }

    private static string RateLimit(RetryConditionHeaderValue? retry) => retry?.Delta is { } delta && delta.TotalSeconds > 0
        ? $"토스 조회 한도에 도달했습니다. {Math.Ceiling(delta.TotalSeconds)}초 후 다시 시도하세요."
        : retry?.Date is { } date ? $"토스 조회 한도에 도달했습니다. {date.LocalDateTime:HH:mm:ss} 이후 다시 시도하세요."
        : "토스 조회 한도에 도달했습니다. 잠시 후 다시 시도하세요.";

    private static HoldingsResult<HoldingsAccount> ParseAccounts(JsonElement rows)
    {
        if (rows.ValueKind != JsonValueKind.Array) return new([], "토스 계좌 목록의 형식을 확인할 수 없습니다.");
        var accounts = new List<HoldingsAccount>();
        var seen = new HashSet<int>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || Text(row, "accountType") != "BROKERAGE" ||
                !row.TryGetProperty("accountSeq", out var seq) || seq.ValueKind != JsonValueKind.Number ||
                !seq.TryGetInt32(out var id) || id <= 0 || !seen.Add(id)) continue;
            string? number = Text(row, "accountNo");
            string suffix = number is { Length: > 4 } && number.All(char.IsAsciiDigit) ? $" · ••••{number[^4..]}" : "";
            accounts.Add(new(id, $"종합매매 계좌 {accounts.Count + 1}{suffix}"));
        }
        return new(accounts, Skipped: rows.GetArrayLength() - accounts.Count);
    }

    private static HoldingsResult<Holding> ParseHoldings(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("items", out var rows) || rows.ValueKind != JsonValueKind.Array)
            return new([], "토스 보유 주식 목록의 형식을 확인할 수 없습니다.");
        var items = new Dictionary<(string Market, string Symbol), Holding>();
        var conflicts = new HashSet<(string, string)>();
        foreach (var row in rows.EnumerateArray())
        {
            var market = row.ValueKind == JsonValueKind.Object ? Text(row, "marketCountry") : null;
            if (market is not ("KR" or "US") ||
                Text(row, "symbol")?.ToUpperInvariant() is not { Length: > 0 } symbol || !StockSearchWindow.IsValidSymbol(market, symbol) ||
                Text(row, "currency") is not { } currency || currency != (market == "KR" ? "KRW" : "USD") ||
                Number(row, "quantity") is not decimal quantity || quantity <= 0) continue;
            var average = Number(row, "averagePurchasePrice");
            var item = new Holding(market, symbol, Text(row, "name")?.Trim() is { Length: > 0 } name ? name : symbol,
                currency, quantity, average is > 0 and <= 1_000_000_000_000m ? average : null);
            var key = (market, symbol);
            if (conflicts.Contains(key) || items.TryAdd(key, item) || items[key] == item) continue;
            items.Remove(key);
            conflicts.Add(key);
        }
        return new(items.Values.ToArray(), Skipped: rows.GetArrayLength() - items.Count);
    }

    private static string? Text(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static decimal? Number(JsonElement row, string key) =>
        decimal.TryParse(Text(row, key), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : null;

    public void Dispose() => http.Dispose();
}
