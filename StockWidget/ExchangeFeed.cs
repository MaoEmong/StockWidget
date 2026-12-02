using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace StockWidget;

internal sealed record ReferenceRate(decimal Rate, DateTimeOffset From, DateTimeOffset Until)
{
    internal string Description =>
        $"토스 참고 환율 · USD 1 = {Rate:#,##0.####}원 · {From.LocalDateTime:MM/dd HH:mm:ss}–{Until.LocalDateTime:HH:mm:ss} (PC 시간)";

    internal decimal? Convert(decimal value)
    {
        try { return value * Rate; }
        catch (OverflowException) { return null; }
    }
}

// Updated by the UI dispatcher. A response is committed only to the session that started it.
internal sealed class ExchangeFeed(HttpClient http, TimeProvider clock) : IDisposable
{
    private ChartAccess? access;
    private ReferenceRate? rate;
    private long generation;
    private bool inFlight;
    private DateTimeOffset next;
    private DateTimeOffset limitedUntil;
    private string status = "참고 환율 대기 · USD 표시";

    internal ReferenceRate? Rate => rate is { } value && value.Until > clock.GetUtcNow() ? value : null;
    internal string Description => Rate?.Description ?? status;

    internal void SetAccess(ChartAccess? value)
    {
        if (Equals(access, value)) return;
        access = value;
        generation++;
        rate = null;
        next = default;
        status = "참고 환율 대기 · USD 표시";
    }

    internal async Task RefreshAsync()
    {
        var now = clock.GetUtcNow();
        if (rate is not null && rate.Until <= now)
        {
            rate = null;
            status = "참고 환율 만료 · USD 표시";
        }
        if (access is null || access.Expires <= now || next > now || limitedUntil > now || inFlight) return;

        long requestGeneration = generation;
        var session = access;
        inFlight = true;
        next = now.AddSeconds(15);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/exchange-rate?baseCurrency=USD&quoteCurrency=KRW");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
            using var response = await http.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retry = response.Headers.RetryAfter;
                limitedUntil = retry?.Date ?? clock.GetUtcNow() + (retry?.Delta ?? TimeSpan.FromMinutes(1));
                if (requestGeneration == generation) Fail("참고 환율 요청 제한");
                return;
            }
            if (requestGeneration != generation || session.Expires <= clock.GetUtcNow()) return;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                next = DateTimeOffset.MaxValue;
                Fail("참고 환율 인증 실패");
                return;
            }
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            now = clock.GetUtcNow();
            if (requestGeneration != generation || session.Expires <= now) return;
            if (json.RootElement.TryGetProperty("result", out var result) &&
                TossWire.String(result, "baseCurrency") == "USD" && TossWire.String(result, "quoteCurrency") == "KRW" &&
                TossWire.Positive(result, "rate", out var number) &&
                TossWire.Timestamp(result, "validFrom", out var from) && TossWire.Timestamp(result, "validUntil", out var until) &&
                from <= now && until > now)
            {
                rate = new(number, from, until);
                if (until > next) next = until;
            }
            else Fail("유효한 참고 환율 없음");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException or System.IO.IOException)
        {
            if (requestGeneration == generation) Fail("참고 환율 조회 실패");
        }
        finally { inFlight = false; }
    }

    private void Fail(string reason) { rate = null; status = $"{reason} · USD 표시"; }
    public void Dispose() { SetAccess(null); http.Dispose(); }
}

internal static class TossWire
{
    internal static string? String(JsonElement row, string field) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    internal static bool Positive(JsonElement row, string field, out decimal number) =>
        decimal.TryParse(String(row, field), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out number) && number > 0;

    internal static bool Timestamp(JsonElement row, string field, out DateTimeOffset time)
    {
        time = default;
        return String(row, field) is { Length: > 19 } value && value[10] == 'T' &&
            (value.EndsWith('Z') || value.LastIndexOf('+') > 18 || value.LastIndexOf('-') > 18) &&
            DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }
}

internal static class MoneyDisplay
{
    internal static string Primary(decimal? value, string currency, ReferenceRate? rate) =>
        value is not > 0 ? "—"
        : currency == "KRW" ? Won(value.Value)
        : rate?.Convert(value.Value) is { } won ? Won(won) : Native(value.Value, currency);

    internal static string Secondary(decimal? value, string currency, ReferenceRate? rate) =>
        currency == "USD" && value is > 0 && rate?.Convert(value.Value) is not null ? $" ({Native(value.Value, currency)})" : "";

    internal static string Both(decimal? value, string currency, ReferenceRate? rate) =>
        Primary(value, currency, rate) + Secondary(value, currency, rate);

    private static string Won(decimal value) => value < 1 ? $"{Math.Round(value, 4, MidpointRounding.AwayFromZero):0.####}원"
        : $"{Math.Round(value, MidpointRounding.AwayFromZero):N0}원";
    private static string Native(decimal value, string currency) => $"{value:#,##0.00####} {currency}";
}
