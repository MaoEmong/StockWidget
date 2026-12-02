using StockWidget.Core;

namespace StockWidget;

internal sealed record AlertNotification(string Title, string Body)
{
    public static AlertNotification From(string stockLabel, string currency, AlertHit hit, bool example)
    {
        string direction = hit.Direction == AlertDirection.Up ? "상승" : "하락";
        string sign = hit.Direction == AlertDirection.Up ? "+" : "−";
        string scope = example ? "예시 시세 " : "";
        return new($"{scope}평단가 {direction} 알림",
            $"{stockLabel} · 현재가 {hit.Price:N2} / 평단 {hit.Average:N2} {currency} · {sign}{hit.ThresholdPercent:0.############################}% 기준 도달");
    }
}
