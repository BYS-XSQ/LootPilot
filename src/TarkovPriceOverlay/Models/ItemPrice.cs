namespace TarkovPriceOverlay.Models;

public sealed record ItemPrice(
    string Id,
    string Name,
    string ShortName,
    int Width,
    int Height,
    int? FleaPrice,
    int? TraderPrice,
    string? TraderName,
    bool UsedInTasks,
    bool UsedInHideout,
    IReadOnlyList<string>? Types = null,
    int? BasePrice = null)
{
    public int Slots => Math.Max(1, Width * Height);
    public int? BestPrice => Math.Max(FleaPrice ?? 0, TraderPrice ?? 0) is var value && value > 0 ? value : null;
    public int? PricePerSlot => BestPrice is int value ? value / Slots : null;
}

public sealed record CacheEnvelope(
    DateTimeOffset UpdatedAt,
    List<ItemPrice> Items,
    string Source = "未知");

public sealed record PriceHistoryPoint(
    string ItemId,
    DateTimeOffset Timestamp,
    int Price);

public sealed record PriceStats(
    string ItemId,
    int CurrentPrice,
    int? Avg1h,
    int? Median24h,
    int? Avg24h,
    int? Avg7d,
    double? Change1h,
    double? Change24h,
    double? Change7d,
    int SampleCount1h,
    int SampleCount24h,
    int SampleCount7d,
    DateTimeOffset UpdatedAt)
{
    public double? Change(TimeSpan range) => range <= TimeSpan.FromHours(1)
        ? Change1h
        : range <= TimeSpan.FromHours(24) ? Change24h : Change7d;

    public int SampleCount(TimeSpan range) => range <= TimeSpan.FromHours(1)
        ? SampleCount1h
        : range <= TimeSpan.FromHours(24) ? SampleCount24h : SampleCount7d;
}

public sealed record RecognitionResult(
    string RawText,
    ItemPrice? Item,
    double Confidence,
    string SourceRegion = "");
