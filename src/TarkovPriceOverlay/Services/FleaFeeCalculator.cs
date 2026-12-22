using TarkovPriceOverlay.Models;

namespace TarkovPriceOverlay.Services;

public static class FleaFeeCalculator
{
    // Reference: https://github.com/the-hideout/tarkov-dev/blob/main/src/modules/flea-market-fee.mjs
    // Single-item estimate at the cached price, not a guaranteed execution price.
    public static double? Estimate(int? basePrice, int? sellPrice,
        int intelligenceCenter = 0, int hideoutManagement = 0)
    {
        if (basePrice is not > 0 || sellPrice is not > 0) return null;
        double basis = basePrice.Value, sale = sellPrice.Value;
        var p0 = Math.Log10(basis / sale);
        var pr = Math.Log10(sale / basis);
        if (sale < basis) p0 = Math.Pow(p0, 1.08);
        else pr = Math.Pow(pr, 1.08);
        var reduction = intelligenceCenter >= 3
            ? 1 - (1 + 0.01 * Math.Clamp(hideoutManagement, 0, 50)) * 0.3 : 1;
        return Math.Ceiling(basis * 0.03 * Math.Pow(4, p0) +
                            sale * 0.03 * Math.Pow(4, pr)) * reduction;
    }

    public static string Describe(ItemPrice item, int intelligenceCenter, int hideoutManagement)
    {
        var fee = Estimate(item.BasePrice, item.FleaPrice, intelligenceCenter, hideoutManagement);
        if (fee is null)
            return item.FleaPrice is > 0 ? "手续费 / 到手价：缺少基础价，刷新物价后重试" : "暂无跳蚤报价，无法估算到手价";
        var net = item.FleaPrice!.Value - fee.Value;
        var comparison = item.TraderPrice is > 0
            ? net > item.TraderPrice.Value
                ? $"预计跳蚤多得 {net - item.TraderPrice.Value:N0} ₽"
                : net < item.TraderPrice.Value
                    ? $"商人多得 {item.TraderPrice.Value - net:N0} ₽"
                    : "预计与商人到手相同"
            : "暂无商人报价";
        return $"预计手续费 {fee.Value:N0} ₽ · 到手 {net:N0} ₽\n{comparison}" +
               (net < 0 ? " · 手续费超过售价" : "") +
               $"\n按当前报价 / 单件估算 · 情报中心 {intelligenceCenter} · 管理 {hideoutManagement}";
    }
}
