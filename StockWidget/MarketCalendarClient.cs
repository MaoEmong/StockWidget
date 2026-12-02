using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace StockWidget;

internal sealed record CalendarResult(IReadOnlyList<MarketSession> Sessions, string? Message = null);

// One shared request per market/local date. The calendar is a different REST limit group from candles.
internal sealed class MarketCalendarClient(HttpClient http, TimeProvider clock)
{
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
    private readonly Dictionary<(string Market, DateOnly Date), (CalendarResult Result, DateTimeOffset Expires)> cache = new();
    private readonly Dictionary<(string Market, DateOnly Date), Task<CalendarResult>> pending = new();
    private DateTimeOffset retryAt;

    public static DateOnly DateFor(string market, DateTimeOffset now) => DateOnly.FromDateTime(market == "US"
        ? TimeZoneInfo.ConvertTime(now, NewYork).DateTime : now.ToOffset(TimeSpan.FromHours(9)).DateTime);

    public async Task<CalendarResult> GetAsync(string market, ChartAccess? access, CancellationToken canceled)
    {
        var now = clock.GetUtcNow();
        if (access is null || access.Expires <= now) return new([], "장 운영 시간 확인에 토스 연결이 필요합니다.");
        foreach (var keyToRemove in cache.Where(entry => entry.Value.Expires <= now).Select(entry => entry.Key).ToArray()) cache.Remove(keyToRemove);
        var key = (market, DateFor(market, now));
        if (cache.TryGetValue(key, out var stored)) return stored.Result;
        if (!pending.TryGetValue(key, out var task))
        {
            if (now < retryAt) return new([], "토스 장 운영 시간 호출 한도 대기 중입니다.");
            task = FetchAsync(key, access);
            pending.Add(key, task);
            _ = SaveAsync(key, task);
        }
        return await task.WaitAsync(canceled);
    }

    private async Task SaveAsync((string Market, DateOnly Date) key, Task<CalendarResult> task)
    {
        try
        {
            var result = await task;
            cache[key] = (result, clock.GetUtcNow().AddMinutes(result.Message is null ? 360 : 5));
        }
        finally { pending.Remove(key); }
    }

    private async Task<CalendarResult> FetchAsync((string Market, DateOnly Date) key, ChartAccess access)
    {
        try
        {
            string date = key.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            using var request = new HttpRequestMessage(HttpMethod.Get, $"api/v1/market-calendar/{key.Market}?date={date}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.Token);
            using var response = await http.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                retryAt = response.Headers.RetryAfter?.Date ?? clock.GetUtcNow() + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
            if (!response.IsSuccessStatusCode)
                return new([], $"토스 장 운영 시간을 확인하지 못했습니다 (HTTP {(int)response.StatusCode}).");
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return Parse(json.RootElement.GetProperty("result"), key.Market, key.Date);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return new([], "토스 장 운영 시간 응답을 확인하지 못했습니다.");
        }
    }

    internal static CalendarResult Parse(JsonElement data, string market, DateOnly queryDate)
    {
        if (!data.TryGetProperty("today", out var today) || !ReadDate(today, out var returned) || returned != queryDate)
            return new([], "요청한 거래일을 확인하지 못했습니다.");
        var sessions = new List<MarketSession>();
        foreach (string property in new[] { "previousBusinessDay", "today", "nextBusinessDay" })
        {
            if (!data.TryGetProperty(property, out var entry) || !ReadDate(entry, out var day)) continue;
            if (market == "KR")
            {
                if (!entry.TryGetProperty("integrated", out var integrated) || integrated.ValueKind != JsonValueKind.Object) continue;
                entry = integrated;
            }
            foreach (string label in new[] { "dayMarket", "preMarket", "regularMarket", "afterMarket" })
            {
                if (!entry.TryGetProperty(label, out var session) || session.ValueKind != JsonValueKind.Object ||
                    !ReadTime(session, "startTime", out var start) || !ReadTime(session, "endTime", out var end) ||
                    end <= start || start != LiveCandleSeries.MinuteOf(start) || end != LiveCandleSeries.MinuteOf(end)) continue;
                sessions.Add(new(day, label, start, end));
            }
        }
        return new(sessions.Distinct().ToArray());
    }

    private static bool ReadDate(JsonElement element, out DateOnly day)
    {
        day = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty("date", out var date) &&
            date.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(date.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
    }

    private static bool ReadTime(JsonElement element, string name, out DateTimeOffset time)
    {
        time = default;
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out time) &&
            value.GetString() is { Length: > 19 } raw && (raw.EndsWith('Z') || raw.LastIndexOf('+') > 18 || raw.LastIndexOf('-') > 18);
    }
}
