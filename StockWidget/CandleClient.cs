using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace StockWidget;

internal enum CandleInterval { Minute = 1, Three = 3, Five = 5, Ten = 10, Fifteen = 15, Thirty = 30, Day = 1440 }
internal sealed record Candle(DateTimeOffset Time, decimal Open, decimal High, decimal Low, decimal Close, decimal? Volume = null);
internal sealed record CandleReceipt(HttpStatusCode Status, int? Received = null, int BadCurrency = 0, int BadTime = 0,
    int BadPrice = 0, int Duplicates = 0, int BadShape = 0)
{
    public int Rejected => BadCurrency + BadTime + BadPrice + Duplicates + BadShape;

    public string Describe(string unit, int retained) => Received is int count
        ? $"{unit} · HTTP {(int)Status} · 수신 {count}개 · 표시 {retained}개" + (Rejected > 0 ? $" · 제외 {Rejected}개" : "")
        : $"{unit} · HTTP {(int)Status}";

    public string RejectionDetails => string.Join(" · ", new[]
    {
        ("통화 불일치·누락", BadCurrency), ("시각 오류", BadTime), ("가격 오류", BadPrice),
        ("중복 시각", Duplicates), ("봉 형식 오류", BadShape)
    }.Where(item => item.Item2 > 0).Select(item => $"{item.Item1} {item.Item2}개"));
}
internal sealed record CandleResult(IReadOnlyList<Candle> Candles, string? Message = null, CandleReceipt? Receipt = null);
internal sealed class ChartAccess(string token, DateTimeOffset expires) : IEquatable<ChartAccess>
{
    public string Token { get; } = token;
    public DateTimeOffset Expires { get; } = expires;
    public bool Equals(ChartAccess? other) => other is not null && Token == other.Token && Expires == other.Expires;
    public override bool Equals(object? obj) => Equals(obj as ChartAccess);
    public override int GetHashCode() => HashCode.Combine(Token, Expires);
}

// Requests and caches are used from the WPF dispatcher. This client performs chart GETs only.
internal sealed class CandleClient(HttpClient http, TimeProvider clock) : IDisposable
{
    private readonly record struct RequestKey(string Market, string Symbol, CandleInterval Interval, ChartAccess Access);
    private readonly Dictionary<(RequestKey Key, bool Recovery), Task<CandleResult>> pending = new();
    private readonly Dictionary<RequestKey, (CandleResult Result, DateTimeOffset Expires)> cache = new();
    private readonly Dictionary<RequestKey, long> newestRequest = new();
    private readonly HashSet<ChartAccess> denied = new();
    private DateTimeOffset retryAt;
    private long requestNumber;
    internal readonly MarketCalendarClient Calendar = new(http, clock);
    internal DateTimeOffset UtcNow => clock.GetUtcNow();
    private static CandleResult LoginRequired => new([], "토스 시세에 연결한 뒤 차트를 조회하세요.");
    private static CandleResult TokenExpired => new([], "토스 토큰의 유효 시간이 지났습니다. 연결 상태를 확인하세요.");
    private static CandleResult ChartDenied => new([], "토스가 차트 조회를 거부했습니다. 연결 상태와 허용 IP를 확인하세요.");

    public async Task<CandleResult> GetAsync(Stock stock, CandleInterval interval, ChartAccess? access, CancellationToken ct, bool recovery = false)
    {
        var now = clock.GetUtcNow();
        if (access is null) return LoginRequired;
        if (now >= access.Expires) return TokenExpired;
        if (denied.Contains(access)) return ChartDenied;
        denied.RemoveWhere(key => now >= key.Expires);
        foreach (var expired in cache.Where(entry => now >= entry.Value.Expires || now >= entry.Key.Access.Expires).Select(entry => entry.Key).ToArray())
            cache.Remove(expired);
        foreach (var expired in newestRequest.Keys.Where(key => now >= key.Access.Expires).ToArray()) newestRequest.Remove(expired);
        var key = new RequestKey(stock.Market, stock.Symbol, interval == CandleInterval.Day ? CandleInterval.Day : CandleInterval.Minute, access);
        if (!recovery && cache.TryGetValue(key, out var cached)) return cached.Result;
        if (!pending.TryGetValue((key, true), out var task) && !pending.TryGetValue((key, recovery), out task))
        {
            if (now < retryAt) return new([], $"차트 조회 한도에 도달했습니다. {retryAt.LocalDateTime:HH:mm:ss} 이후 다시 조회하세요.");
            var number = ++requestNumber;
            newestRequest[key] = number;
            task = FetchAsync(key);
            pending.Add((key, recovery), task);
            _ = SaveResultAsync(key, recovery, number, task);
        }
        return await task.WaitAsync(ct);
    }

    private async Task SaveResultAsync(RequestKey key, bool recovery, long number, Task<CandleResult> task)
    {
        try
        {
            var result = await task;
            if (result.Message is null && clock.GetUtcNow() < key.Access.Expires && newestRequest.GetValueOrDefault(key) == number)
                cache[key] = (result, clock.GetUtcNow().AddSeconds(30));
        }
        finally { pending.Remove((key, recovery)); }
    }

    private async Task<CandleResult> FetchAsync(RequestKey key)
    {
        try
        {
            var interval = key.Interval == CandleInterval.Minute ? "1m" : "1d";
            const int count = 200;
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"api/v1/candles?symbol={Uri.EscapeDataString(key.Symbol)}&interval={interval}&count={count}&adjusted=false");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Access.Token);
            using var response = await http.SendAsync(request);
            var receipt = new CandleReceipt(response.StatusCode);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                denied.Add(key.Access);
                return ChartDenied with { Receipt = receipt };
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var header = response.Headers.RetryAfter;
                var resume = header?.Date ?? clock.GetUtcNow() + (header?.Delta ?? TimeSpan.FromMinutes(1));
                if (resume > retryAt) retryAt = resume;
                return new([], $"차트 조회 한도에 도달했습니다. {retryAt.LocalDateTime:HH:mm:ss} 이후 다시 조회하세요.", receipt);
            }
            if (clock.GetUtcNow() >= key.Access.Expires) return TokenExpired;
            if (denied.Contains(key.Access)) return ChartDenied;
            if (!response.IsSuccessStatusCode) return new([], "토스 차트를 조회하지 못했습니다. 다시 조회해 주세요.", receipt);

            var payload = await response.Content.ReadAsStringAsync();
            return Parse(payload, key.Market == "KR" ? "KRW" : "USD", key.Interval, clock.GetUtcNow(), receipt);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            return new([], "토스 서버에서 응답을 받지 못했습니다. 연결 상태를 확인하세요.");
        }
    }

    private static CandleResult Parse(string payload, string currency, CandleInterval interval, DateTimeOffset now, CandleReceipt receipt)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("result", out var result) ||
                result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("candles", out var elements) ||
                elements.ValueKind != JsonValueKind.Array)
                return new([], "응답 형식 검증 실패 · 캔들 목록을 확인할 수 없습니다.", receipt);

            var candles = new SortedDictionary<DateTimeOffset, Candle>();
            var conflictedTimes = new HashSet<DateTimeOffset>();
            int badCurrency = 0, badTime = 0, badPrice = 0, duplicates = 0, badShape = 0;
            foreach (var item in elements.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) { badShape++; continue; }
                if (!item.TryGetProperty("currency", out var code) || code.ValueKind != JsonValueKind.String || code.GetString() != currency)
                { badCurrency++; continue; }
                if (!TryTime(item, out var time)) { badTime++; continue; }
                if (interval == CandleInterval.Minute)
                {
                    // The official minute timestamp is the end of [timestamp - 1m, timestamp).
                    if (time != LiveCandleSeries.MinuteOf(time) || time.Year == 1) { badTime++; continue; }
                    time = time.AddMinutes(-1);
                }
                if (time > now) { badTime++; continue; }
                if (!ReadPrice(item, "openPrice", out var open) || !ReadPrice(item, "highPrice", out var high) ||
                    !ReadPrice(item, "lowPrice", out var low) || !ReadPrice(item, "closePrice", out var close) ||
                    low > Math.Min(open, close) || high < Math.Max(open, close))
                { badPrice++; continue; }

                var candle = new Candle(time, open, high, low, close, ReadVolume(item));
                if (conflictedTimes.Contains(time)) { duplicates++; continue; }
                if (candles.TryAdd(time, candle)) continue;
                duplicates++;
                if (candles[time] == candle) continue;
                candles.Remove(time);
                conflictedTimes.Add(time);
                duplicates++;
            }

            var detail = new CandleReceipt(receipt.Status, elements.GetArrayLength(), badCurrency, badTime, badPrice, duplicates, badShape);
            return new(candles.Values.ToArray(), detail.Rejected > 0 && candles.Count == 0
                ? $"봉 검증 실패 · {detail.RejectionDetails}"
                : null, detail);
        }
        catch (JsonException) { return new([], "응답 형식 검증 실패 · 캔들 응답을 읽을 수 없습니다.", receipt); }
    }

    private static bool ReadPrice(JsonElement element, string name, out decimal value)
    {
        value = 0;
        return element.TryGetProperty(name, out var raw) && raw.ValueKind == JsonValueKind.String &&
            decimal.TryParse(raw.GetString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value > 0;
    }

    private static decimal? ReadVolume(JsonElement item) => item.TryGetProperty("volume", out var raw) &&
        raw.ValueKind == JsonValueKind.String && decimal.TryParse(raw.GetString(), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value) && value >= 0 ? value : null;

    private static bool TryTime(JsonElement item, out DateTimeOffset time)
    {
        time = default;
        return item.TryGetProperty("timestamp", out var field) && field.ValueKind == JsonValueKind.String && field.TryGetDateTimeOffset(out time) &&
            field.GetString() is { Length: > 19 } value && (value.EndsWith('Z') || value.LastIndexOf('+') > 18 || value.LastIndexOf('-') > 18);
    }

    public void Dispose() => http.Dispose();
}
