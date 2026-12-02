using System.ComponentModel;
using System.Text.Json.Serialization;
using StockWidget.Core;

namespace StockWidget;
public sealed record AlertThresholds(decimal? RisePercent = null, decimal? FallPercent = null);
internal sealed record CandleReference(decimal Close, DateTimeOffset Time, bool Daily)
{
    internal string Label => Daily ? "일봉 종가 참고" : "1분봉 종가 참고";
    internal string TimeLabel => Daily ? $"{Time:yyyy-MM-dd} 거래일" : $"{Time.LocalDateTime:MM/dd HH:mm} (PC 시간)";
}

public sealed class Stock : INotifyPropertyChanged
{
    internal const string RankingScope = "토스 시장별 거래대금 상위 100종목 · 랭킹 스냅샷";
    private decimal? demoChangeRate;
    private RankingValue? ranking;
    private string initialPriceStatus = "첫 시세 대기";
    private string? recentTradeStatus;
    private string referenceDescription = "";
    private bool snapshotPrice;
    internal bool RecentTradeLookup { get; private set; }
    internal CandleReference? ReferenceClose { get; private set; }
    public string Market { get; set; } = "KR";
    public string Symbol { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal? Average { get; set; }
    public AlertThresholds? Thresholds { get; set; }
    [JsonPropertyName("Percent"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? LegacyAlertPercent { get; set; }
    [JsonIgnore] public QuoteAccumulator Quotes { get; } = new();
    [JsonIgnore] public decimal? Price { get; set; }
    [JsonIgnore] public decimal? Bid { get; set; }
    [JsonIgnore] public decimal? Ask { get; set; }
    [JsonIgnore] public DateTimeOffset? PriceTime { get; set; }
    [JsonIgnore] public DateTimeOffset? BookTime { get; set; }
    [JsonIgnore] public DateTimeOffset? PriceReceived { get; private set; }
    [JsonIgnore] public bool Stale { get; set; } = true;
    [JsonIgnore] public decimal? ChangeRate => ranking?.Percent ?? demoChangeRate;
    [JsonIgnore] public string RankingLabel => ranking is { } value ? $"전일 대비 {value.RankedAt.LocalDateTime:HH:mm}" : "전일 대비";
    [JsonIgnore] public string RankingDetails => ranking is { } value
        ? $"{RankingScope}\n집계 {value.RankedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss}\n조회 {value.FetchedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss} (PC 시간)"
        : demoChangeRate.HasValue ? "예시 시세 · 모의 전일 종가 대비" : $"{RankingScope}\n현재 표시할 값이 없습니다.";
    [JsonIgnore] public decimal? AverageReturn => PriceChange.Percentage(Price, Average);
    [JsonIgnore] public string ChangeText => FormatRate(ChangeRate);
    [JsonIgnore] public string AverageReturnText => FormatRate(AverageReturn);
    [JsonIgnore] public string PriceDirection => RateDirection(ChangeRate);
    [JsonIgnore] public string AverageReturnDirection => RateDirection(AverageReturn);
    [JsonIgnore] public string Label => $"{(string.IsNullOrEmpty(Name) ? Symbol : Name)} ({Market} {Symbol})";
    [JsonIgnore] public string NameText => string.IsNullOrEmpty(Name) ? Symbol : Name;
    [JsonIgnore] public string CodeText => $"{Market} · {Symbol}";
    internal string Currency => Market == "KR" ? "KRW" : "USD";
    internal ReferenceRate? ReferenceRate { get; private set; }
    [JsonIgnore] public string ReferenceDescription => referenceDescription;
    [JsonIgnore] public string PriceText => MoneyDisplay.Primary(Price ?? ReferenceClose?.Close, Currency, ReferenceRate);
    [JsonIgnore] public string PriceNative => MoneyDisplay.Secondary(Price ?? ReferenceClose?.Close, Currency, ReferenceRate);
    [JsonIgnore] public string BidText => $"매수 {MoneyDisplay.Primary(Bid, Currency, ReferenceRate)}";
    [JsonIgnore] public string AskText => $"매도 {MoneyDisplay.Primary(Ask, Currency, ReferenceRate)}";
    [JsonIgnore] public string BidNative => MoneyDisplay.Secondary(Bid, Currency, ReferenceRate).TrimStart();
    [JsonIgnore] public string AskNative => MoneyDisplay.Secondary(Ask, Currency, ReferenceRate).TrimStart();
    [JsonIgnore] public string AverageText => MoneyDisplay.Both(Average, Currency, ReferenceRate);
    internal string PriceSource => Price is null ? MissingPriceStatus : RecentTradeLookup ? "최근 체결 조회" :
        snapshotPrice ? "현재가 조회 · 첫 체결 대기" : Stale ? "이전 시세" : "체결";
    internal string MissingPriceStatus => recentTradeStatus is null ? initialPriceStatus : $"{initialPriceStatus} · {recentTradeStatus}";
    [JsonIgnore] public string TimeText => Price.HasValue ? $"{PriceSource} {PriceTime?.LocalDateTime:MM/dd HH:mm:ss}" :
        ReferenceClose is { } reference ? $"{reference.Label} · {reference.TimeLabel}" : MissingPriceStatus;
    [JsonIgnore] public string PriceDetails => $"{PriceText}{PriceNative}\n{TimeText}\n" +
        (Price is null && ReferenceClose is not null ? MissingPriceStatus + "\n" : "") +
        $"수신 {PriceReceived?.LocalDateTime:MM/dd HH:mm:ss} · 호가 {BookTime?.LocalDateTime:MM/dd HH:mm:ss} (PC 시간)\n{ReferenceDescription}";
    [JsonIgnore] public string BookText => $"{BidText} {BidNative} / {AskText} {AskNative}\n호가 {BookTime?.LocalDateTime:MM/dd HH:mm:ss} (PC 시간)\n{ReferenceDescription}";
    [JsonIgnore] public string AlertText => Average is null ? "평단 미설정" :
        $"평단 {AverageText} · 상승 {FormatThreshold(Thresholds?.RisePercent)} · 하락 {FormatThreshold(Thresholds?.FallPercent)}";
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() { foreach (var n in new[] { nameof(Label), nameof(NameText), nameof(CodeText), nameof(PriceText), nameof(PriceNative), nameof(BookText), nameof(BidText), nameof(AskText), nameof(BidNative), nameof(AskNative), nameof(TimeText), nameof(PriceDetails), nameof(AverageText), nameof(AlertText), nameof(ChangeText), nameof(PriceDirection), nameof(AverageReturnText), nameof(AverageReturnDirection), nameof(RankingLabel), nameof(RankingDetails) }) PropertyChanged?.Invoke(this, new(n)); }
    public void RestoreAlert()
    {
        decimal? legacy = LegacyAlertPercent is > 0 ? LegacyAlertPercent : null;
        Thresholds ??= new(legacy, legacy);
        LegacyAlertPercent = null;
        Quotes.SetAlert(Average, Thresholds.RisePercent, Thresholds.FallPercent);
    }
    public void Render(QuoteView view) { Price = view.Price; Bid = view.Bid; Ask = view.Ask; PriceTime = view.PriceTime; BookTime = view.BookTime; PriceReceived = view.PriceReceived; Stale = view.Stale; snapshotPrice = view.SnapshotPrice; RecentTradeLookup = view.RecentTradeLookup; demoChangeRate = view.ChangeRate; Refresh(); }

    internal void SetInitialPriceStatus(string status)
    {
        if (initialPriceStatus == status && recentTradeStatus is null) return;
        initialPriceStatus = status;
        recentTradeStatus = null;
        NotifyPriceStatus();
    }

    internal void SetRecentTradeStatus(string status)
    {
        if (recentTradeStatus == status) return;
        recentTradeStatus = status;
        NotifyPriceStatus();
    }

    internal void SetCandleReference(CandleReference? reference)
    {
        if (ReferenceClose == reference || (reference is not null && ReferenceClose is { } previous && previous.Time > reference.Time)) return;
        ReferenceClose = reference;
        PropertyChanged?.Invoke(this, new(nameof(PriceText)));
        PropertyChanged?.Invoke(this, new(nameof(PriceNative)));
        NotifyPriceStatus();
    }

    private void NotifyPriceStatus()
    {
        PropertyChanged?.Invoke(this, new(nameof(TimeText)));
        PropertyChanged?.Invoke(this, new(nameof(PriceDetails)));
    }

    internal void SetReferenceRate(ReferenceRate? rate, string description)
    {
        if (Currency != "USD" || (ReferenceRate == rate && referenceDescription == description)) return;
        ReferenceRate = rate;
        referenceDescription = description;
        PropertyChanged?.Invoke(this, new(nameof(ReferenceDescription)));
        Refresh();
    }

    internal void SetRanking(RankingValue? value)
    {
        if (ranking == value) return;
        ranking = value;
        foreach (string name in new[] { nameof(ChangeText), nameof(PriceDirection), nameof(RankingLabel), nameof(RankingDetails) })
            PropertyChanged?.Invoke(this, new(name));
    }

    private static decimal? RoundedRate(decimal? rate) => rate is decimal value ? Math.Round(value, 2) : null;
    private static string FormatRate(decimal? rate) => RoundedRate(rate)?.ToString("+0.00'%';-0.00'%';0.00'%'") ?? "—";
    private static string RateDirection(decimal? rate) => RoundedRate(rate) switch { > 0 => "Up", < 0 => "Down", _ => "Neutral" };
    private static string FormatThreshold(decimal? threshold) => threshold is > 0 ? $"{threshold}%" : "꺼짐";
}
public sealed class Settings
{
    public const int DefaultBackgroundAlpha = 120;
    public const int MinimumBackgroundAlpha = 26;

    public bool Pinned { get; set; } = true;
    public bool BarMode { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? UseLiveQuotes { get; set; }
    public int BackgroundAlpha { get; set; } = DefaultBackgroundAlpha;
    public double? BarWidth { get; set; }
    public double? BarHeight { get; set; }
    public double? BarLeftOffset { get; set; }
    public List<Stock> Stocks { get; set; } = new();
}
