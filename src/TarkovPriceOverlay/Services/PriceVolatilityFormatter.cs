namespace TarkovPriceOverlay.Services;

public static class PriceVolatilityFormatter
{
    public static string? Format(double? change, int thresholdPercent)
    {
        if (change is not double value || Math.Abs(value) < Math.Max(1, thresholdPercent))
            return null;
        var arrow = value >= 0 ? "↑" : "↓";
        return $"{arrow}{Math.Abs(value):0.#}%";
    }
}
