using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using StockWidget.Core;

namespace StockWidget;
record QuoteUpdate(string Market, string Symbol, decimal? Price, decimal? Bid, decimal? Ask, DateTimeOffset Time, bool Fresh,
    string? ChartCurrency = null, string? InitialPriceStatus = null, string? Name = null,
    bool RecentTradeLookup = false, string? RecentTradeStatus = null);
sealed class TossAuthorization(string id, string secret)
{
    public string Id { get; } = id;
    public string Secret { get; } = secret;
    public string? Token { get; set; }
    public DateTimeOffset Expiry { get; set; }
    internal MarketDataLimits MarketData { get; } = new();
}

internal sealed class MarketDataLimits
{
    private readonly object gate = new();
    private readonly Dictionary<(string Market, string Symbol), DateTimeOffset> attempted = new();
    private DateTimeOffset retryAt;
    public SemaphoreSlim RecentTrades { get; } = new(1, 1);
    public DateTimeOffset NextTrade { get; set; } // Read and written while holding RecentTrades.

    public bool IsPaused(DateTimeOffset now) { lock (gate) return retryAt > now; }

    public void PauseUntil(DateTimeOffset time)
    {
        lock (gate) if (time > retryAt) retryAt = time;
    }

    public bool TryReserve(Stock stock, DateTimeOffset now)
    {
        lock (gate)
        {
            if (retryAt > now) return false;
            var key = (stock.Market, stock.Symbol);
            if (attempted.TryGetValue(key, out var previous) && previous > now) return false;
            foreach (var old in attempted.Where(item => item.Value <= now).Select(item => item.Key).ToArray()) attempted.Remove(old);
            attempted[key] = now.AddMinutes(1);
            return true;
        }
    }
}

sealed class TossClient(string id, string secret, Stock[] stocks, Action<string> status, Action<QuoteUpdate> update,
    Action<Action>? testConnectionHook = null, TossAuthorization? sharedAuthorization = null, HttpClient? fixtureHttp = null,
    TimeProvider? fixtureClock = null) : IDisposable
{
    private readonly HttpClient http = fixtureHttp ?? new() { BaseAddress = new Uri("https://openapi.tossinvest.com/"), Timeout = TimeSpan.FromSeconds(20) };
    private readonly TossAuthorization authorization = sharedAuthorization ?? new(id, secret);
    private readonly TimeProvider clock = fixtureClock ?? TimeProvider.System;
    private async Task Authenticate(CancellationToken ct)
    {
        if (authorization.Token is null || DateTimeOffset.UtcNow >= authorization.Expiry)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials", ["client_id"] = authorization.Id, ["client_secret"] = authorization.Secret
            });
            using var response = await http.PostAsync("oauth2/token", form, ct);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var seconds = json.RootElement.GetProperty("expires_in").GetInt32();
            authorization.Token = json.RootElement.GetProperty("access_token").GetString() ?? throw new InvalidDataException();
            authorization.Expiry = DateTimeOffset.UtcNow.AddSeconds(Math.Max(1, seconds - 120));
        }
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", authorization.Token);
    }
    public async Task RunAsync(CancellationToken ct)
    {
        var delay = 1;
        try { while (!ct.IsCancellationRequested) { try { status("토스 연결 중"); await Authenticate(ct); using var socket = new ClientWebSocket(); socket.Options.SetRequestHeader("Authorization", "Bearer " + authorization.Token);
            socket.Options.CollectHttpResponseDetails = true;
            try { await socket.ConnectAsync(new Uri("wss://openapi-ws.tossinvest.com/ws/v1"), ct); }
            catch (WebSocketException) when (IsAuthFailure(socket.HttpStatusCode)) { throw new LoginRejectedException(); }
            var declaration = stocks.GroupBy(s => s.Market.ToLowerInvariant()).SelectMany(g => new[] { new { type = "trade:" + g.Key, codes = g.Select(s => s.Symbol).ToArray() }, new { type = "orderbook:" + g.Key, codes = g.Select(s => s.Symbol).ToArray() } }).ToArray();
            await Send(socket, JsonSerializer.Serialize(declaration), ct); testConnectionHook?.Invoke(socket.Abort); status("연결됨 · 구독 확인 중"); delay = 1;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct); var ping = Ping(socket, linked.Token); var snapshots = Snapshots(linked.Token);
            try { await Receive(socket, ct); } finally { linked.Cancel(); try { await Task.WhenAll(ping, snapshots); } catch (OperationCanceledException) { } }
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
          catch (HttpRequestException ex) when (IsAuthFailure(ex.StatusCode) || ex.StatusCode == System.Net.HttpStatusCode.BadRequest)
          { authorization.Token = null; status("연결 실패 · 저장한 키와 토스 허용 IP를 확인하세요."); break; }
          catch (LoginRejectedException) { authorization.Token = null; status("연결 실패 · 토큰 또는 허용 IP를 확인한 뒤 다시 연결하세요."); break; }
          catch (Exception) { status("재연결 중 · 네트워크 또는 시세 연결 오류"); }
          if (!ct.IsCancellationRequested) { await Task.Delay(TimeSpan.FromSeconds(delay + Random.Shared.NextDouble()), ct); delay = Math.Min(delay * 2, 60); }
        } } catch (OperationCanceledException) { } finally { Dispose(); }
    }
    public void Dispose() => http.Dispose();
    private static bool IsAuthFailure(System.Net.HttpStatusCode? code) =>
        code is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden;

    private sealed class LoginRejectedException : Exception { }
    private static async Task Send(ClientWebSocket socket, string message, CancellationToken ct) => await socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, ct);
    private static async Task Ping(ClientWebSocket socket, CancellationToken ct) { while (true) { await Task.Delay(TimeSpan.FromSeconds(60), ct); await Send(socket, "PING", ct); } }
    private async Task<JsonDocument> Get(string path, CancellationToken ct) { using var response = await http.GetAsync(path, ct); response.EnsureSuccessStatusCode(); return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)); }

    private async Task<JsonDocument> GetMarketData(string path, string? token, CancellationToken ct)
    {
        if (authorization.MarketData.IsPaused(clock.GetUtcNow())) throw new HttpRequestException(null, null, HttpStatusCode.TooManyRequests);
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retry = response.Headers.RetryAfter;
            authorization.MarketData.PauseUntil(retry?.Date ?? clock.GetUtcNow() + (retry?.Delta ?? TimeSpan.FromMinutes(1)));
        }
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }
    public async Task<CatalogSnapshot> GetCatalogAsync(string country, CancellationToken ct)
    {
        if (authorization.Token is null || DateTimeOffset.UtcNow >= authorization.Expiry) throw new InvalidOperationException("연결 인증이 필요합니다.");
        var exchanges = StockCatalog.ExchangesFor(country); var items = new List<CatalogItem>();
        foreach (var exchange in exchanges) {
            using var data = await Get("api/v1/stocks/all?market=" + Uri.EscapeDataString(exchange), ct);
            foreach (var item in data.RootElement.GetProperty("result").EnumerateArray()) {
                var symbol = item.GetProperty("symbol").GetString(); var name = item.GetProperty("name").GetString(); var kind = item.GetProperty("securityType").GetString();
                if (!string.IsNullOrWhiteSpace(symbol) && !string.IsNullOrWhiteSpace(name)) items.Add(new CatalogItem(symbol, name, exchange, country, kind ?? ""));
            }
            // Avoid bursts against the separate STOCK_ALL rate-limit group.
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
        return new CatalogSnapshot(DateTimeOffset.UtcNow, country, exchanges, items.ToArray());
    }
    internal async Task Snapshots(CancellationToken ct)
    {
        if (stocks.Length == 0) return;
        string symbols = string.Join(",", stocks.Select(stock => Uri.EscapeDataString(stock.Symbol)).Distinct());
        var token = authorization.Token;
        var expires = authorization.Expiry;
        bool IsCurrent() => !ct.IsCancellationRequested && authorization.Token == token && authorization.Expiry == expires &&
            (token is null || expires > clock.GetUtcNow());
        var names = Names();
        try
        {
            var prices = Prices();
            await Task.WhenAll(prices, Books());
            if (token is not null && IsCurrent()) await FillMissing(await prices);
        }
        finally { await names; }

        async Task<IReadOnlyList<Stock>> Prices()
        {
            var missing = new List<Stock>();
            try
            {
                using var data = await GetMarketData("api/v1/prices?symbols=" + symbols, token, ct);
                if (!IsCurrent()) return [];
                var items = data.RootElement.GetProperty("result").EnumerateArray().ToArray();
                foreach (var stock in stocks)
                {
                    var (quote, reason) = LatestRestPrice(stock, items.Where(item => IsSameSymbol(item, stock.Symbol)),
                        "lastPrice", clock.GetUtcNow());
                    if (quote is not null) update(quote);
                    else
                    {
                        update(new(stock.Market, stock.Symbol, null, null, null, default, false, InitialPriceStatus: "초기 현재가 " + reason));
                        missing.Add(stock);
                    }
                }
            }
            catch (Exception ex) when (IsSnapshotFailure(ex, ct))
            {
                if (!IsCurrent()) return [];
                string reason = StatusFor(ex);
                foreach (var stock in stocks)
                    update(new(stock.Market, stock.Symbol, null, null, null, default, false, InitialPriceStatus: "초기 현재가 " + reason));
                if (ex is not HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests })
                    missing.AddRange(stocks);
            }
            return missing;
        }

        async Task Names()
        {
            try
            {
                using var data = await Get("api/v1/stocks?symbols=" + symbols, ct);
                if (!IsCurrent()) return;
                var items = data.RootElement.GetProperty("result").EnumerateArray().ToArray();
                foreach (var stock in stocks)
                {
                    var item = items.FirstOrDefault(row => IsSameSymbol(row, stock.Symbol) && HasCurrency(row, stock.Market));
                    if (TossWire.String(item, "name") is { Length: > 0 } name)
                        update(new(stock.Market, stock.Symbol, null, null, null, default, false, Name: name));
                }
            }
            catch (Exception ex) when (IsSnapshotFailure(ex, ct)) { }
        }

        async Task Books()
        {
            foreach (var stock in stocks)
            {
                if (!IsCurrent()) break;
                try
                {
                    using var data = await GetMarketData("api/v1/orderbook?symbol=" + Uri.EscapeDataString(stock.Symbol), token, ct);
                    // The REST book identifies the instrument by its request; the official response has no symbol field.
                    if (IsCurrent() && ReadBook(stock.Market, stock.Symbol, data.RootElement.GetProperty("result"), false) is { } book)
                        update(book);
                }
                catch (Exception ex) when (IsSnapshotFailure(ex, ct))
                {
                    if (ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests }) break;
                }
            }
        }

        async Task FillMissing(IReadOnlyList<Stock> missing)
        {
            var limits = authorization.MarketData;
            if (missing.Count == 0 || !await limits.RecentTrades.WaitAsync(0, ct)) return;
            try
            {
                foreach (var stock in missing)
                {
                    if (!IsCurrent() || limits.IsPaused(clock.GetUtcNow())) break;
                    if (stock.Quotes.HasPrice) continue;
                    var delay = limits.NextTrade - clock.GetUtcNow();
                    if (delay > TimeSpan.Zero) await Task.Delay(delay, clock, ct);
                    var now = clock.GetUtcNow();
                    if (!IsCurrent() || limits.IsPaused(now)) break;
                    if (stock.Quotes.HasPrice || !limits.TryReserve(stock, now)) continue;
                    limits.NextTrade = now.AddSeconds(1);
                    try
                    {
                        using var data = await GetMarketData("api/v1/trades?symbol=" + Uri.EscapeDataString(stock.Symbol) + "&count=5", token, ct);
                        if (!IsCurrent() || stock.Quotes.HasPrice) continue;
                        // The response is scoped to the requested symbol. Reject an explicit mismatched symbol if present.
                        var rows = data.RootElement.GetProperty("result").EnumerateArray()
                            .Where(item => TossWire.String(item, "symbol") is null || IsSameSymbol(item, stock.Symbol));
                        var (quote, reason) = LatestRestPrice(stock, rows, "price", clock.GetUtcNow());
                        update(quote is not null ? quote with { RecentTradeLookup = true } :
                            new(stock.Market, stock.Symbol, null, null, null, default, false, RecentTradeStatus: "최근 체결 " + reason));
                    }
                    catch (Exception ex) when (IsSnapshotFailure(ex, ct))
                    {
                        if (IsCurrent() && !stock.Quotes.HasPrice)
                            update(new(stock.Market, stock.Symbol, null, null, null, default, false, RecentTradeStatus: "최근 체결 " + StatusFor(ex)));
                        if (ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests }) break;
                    }
                }
            }
            finally { limits.RecentTrades.Release(); }
        }
    }

    private static (QuoteUpdate? Quote, string Reason) LatestRestPrice(Stock stock, IEnumerable<JsonElement> items, string field, DateTimeOffset now)
    {
        QuoteUpdate? latest = null;
        bool badPrice = false, badCurrency = false, badTime = false;
        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Object) { badPrice = true; continue; }
            if (!item.TryGetProperty(field, out var raw) || raw.ValueKind == JsonValueKind.Null) continue;
            bool valueOk = TossWire.Positive(item, field, out var price);
            bool currencyOk = HasCurrency(item, stock.Market);
            bool timeOk = ValidQuoteTime(item, now, out var time);
            badPrice |= !valueOk;
            badCurrency |= !currencyOk;
            badTime |= !timeOk;
            if (valueOk && currencyOk && timeOk && (latest is null || latest.Time < time))
                latest = new(stock.Market, stock.Symbol, price, null, null, time, false);
        }
        if (latest is not null) return (latest, "");
        var invalid = new List<string>(3);
        if (badPrice) invalid.Add("가격");
        if (badCurrency) invalid.Add("통화");
        if (badTime) invalid.Add("시각");
        return (null, invalid.Count > 0 ? $"검증 실패 ({string.Join("·", invalid)})" : "미제공");
    }

    private static string StatusFor(Exception error) => error switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "요청 제한 (HTTP 429)",
        HttpRequestException { StatusCode: { } code } => $"조회 실패 (HTTP {(int)code})",
        JsonException or KeyNotFoundException or InvalidOperationException => "응답 형식 오류",
        _ => "조회 실패 (연결 또는 시간 초과)"
    };

    private static bool IsSnapshotFailure(Exception ex, CancellationToken ct) =>
        !ct.IsCancellationRequested && (ex is HttpRequestException or JsonException or InvalidOperationException or
            KeyNotFoundException or OperationCanceledException or IOException);

    private static bool IsSameSymbol(JsonElement row, string symbol) =>
        string.Equals(TossWire.String(row, "symbol"), symbol, StringComparison.OrdinalIgnoreCase);

    private static bool HasCurrency(JsonElement row, string market) =>
        TossWire.String(row, "currency") is { } currency && currency == (market switch { "KR" => "KRW", "US" => "USD", _ => null });

    private static bool TryQuoteTime(JsonElement row, string market, out DateTimeOffset time, DateTimeOffset? received = null) =>
        ValidQuoteTime(row, received ?? DateTimeOffset.UtcNow, out time) && HasCurrency(row, market);

    private static bool ValidQuoteTime(JsonElement row, DateTimeOffset now, out DateTimeOffset time) =>
        TossWire.Timestamp(row, "timestamp", out time) && time != default && time <= now.AddSeconds(5);
    private async Task Receive(ClientWebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[8192];
        while (socket.State == WebSocketState.Open) { using var stream = new MemoryStream(); WebSocketReceiveResult part; do { part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct); if (part.MessageType == WebSocketMessageType.Close) throw new IOException("WebSocket closed"); stream.Write(buffer, 0, part.Count); if (stream.Length > 1024 * 1024) throw new InvalidDataException(); } while (!part.EndOfMessage);
            using var json = JsonDocument.Parse(stream.ToArray()); var root = json.RootElement; var kind = root.GetProperty("type").GetString();
            if (kind == "subscriptions") { if (root.GetProperty("rejected").GetArrayLength() != 0) status("연결됨 · 일부 종목 구독 거부: 종목코드와 시장을 확인하세요"); else status("연결됨"); continue; }
            if (kind == "error") { var code = root.GetProperty("error").GetProperty("code").GetString(); if (code == "auth-revoked") throw new LoginRejectedException(); throw new IOException("WebSocket error"); }
            if (kind != "message") continue; var topic = root.GetProperty("topic").GetString()?.Split(':'); if (topic is not { Length: 3 }) continue; var data = root.GetProperty("data"); var market = topic[1].ToUpperInvariant();
            if (topic[0] == "trade")
            {
                if (ReadTrade(market, topic[2], data) is { } trade) update(trade);
            }
            else if (topic[0] == "orderbook" && ReadBook(market, topic[2], data, true) is { } book)
                update(book);
        } throw new IOException("WebSocket closed");
    }

    internal static QuoteUpdate? ReadTrade(string market, string symbol, JsonElement data, DateTimeOffset? received = null)
    {
        if (!TryQuoteTime(data, market, out var timestamp, received) ||
            (TossWire.String(data, "symbol") is not null && !IsSameSymbol(data, symbol)))
        {
            ChartTrace.Log.Quote("wire", market, symbol, default, "bad-identity-currency-or-timestamp");
            return null;
        }
        if (!TossWire.Positive(data, "price", out var price))
        {
            ChartTrace.Log.Quote("wire", market, symbol, timestamp, "bad-price");
            return null;
        }
        var currency = TossWire.String(data, "currency");
        ChartTrace.Log.Quote("wire", market, symbol, timestamp, "parsed");
        return new(market, symbol, price, null, null, timestamp, true, currency);
    }

    internal static QuoteUpdate? ReadBook(string market, string symbol, JsonElement data, bool fresh)
    {
        if (!TryQuoteTime(data, market, out var time) ||
            (TossWire.String(data, "symbol") is not null && !IsSameSymbol(data, symbol))) return null;
        var bid = Best(data, "bids", true);
        var ask = Best(data, "asks", false);
        return bid.HasValue || ask.HasValue ? new(market, symbol, null, bid, ask, time, fresh) : null;
    }

    private static decimal? Best(JsonElement row, string side, bool high)
    {
        if (!row.TryGetProperty(side, out var array) || array.ValueKind != JsonValueKind.Array) return null;
        decimal? best = null;
        foreach (var item in array.EnumerateArray())
            if (TossWire.Positive(item, "price", out var value) && (best is null || (high ? value > best : value < best)))
                best = value;
        return best;
    }
}
