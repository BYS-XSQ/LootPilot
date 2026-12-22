using TarkovPriceOverlay.Models;

namespace TarkovPriceOverlay.Services;

public sealed class LootSwapSuggestionService
{
    private static readonly HashSet<string> EligibleTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "barter", "keys", "container"
    };

    private static readonly HashSet<string> ExcludedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ammo", "ammoBox", "armor", "armorPlate", "backpack", "glasses",
        "grenade", "gun", "headphones", "helmet", "injectors", "meds", "mods",
        "pistolGrip", "preset", "provisions", "rig", "specialSlot", "suppressor",
        "wearable"
    };

    private static readonly string[] KeyFallbackTokens =
    [
        "钥匙", "钥匙卡", "门禁卡", "房卡", "KEY", "KEYCARD"
    ];

    private static readonly string[] ContainerFallbackTokens =
    [
        "文件包", "钥匙串", "钥匙收纳", "钱包", "收纳包", "收纳箱", "物品箱",
        "杂物箱", "弹药箱", "药品箱", "武器箱", "手枪箱", "文件箱", "CASE",
        "DOCS", "KEYTOOL", "WALLET"
    ];

    public IReadOnlyList<LootSwapSuggestion> Build(
        IReadOnlyList<DetectedInventoryItem> items,
        int minimumGain,
        int maximumSuggestions = 3, IReadOnlySet<string>? protectedItems=null)
    {
        var takeCandidates = items
            .Where(item => item.GridKind is "容器" or "动态容器网格")
            .Where(IsSafeCandidate)
            .Select(item => (Item: item, Value: EffectiveValue(item)))
            .Where(candidate => candidate.Value is > 0)
            .Select(candidate => (candidate.Item, Value: candidate.Value!.Value))
            .ToArray();

        var dropCandidates = items
            .Where(item => item.GridKind == "背包")
            .Where(item => protectedItems?.Contains(item.Item.Id)!=true)
            .Where(item => !item.Item.UsedInTasks && !item.Item.UsedInHideout)
            .Where(IsSafeCandidate)
            .Select(item => (Item: item, Value: EffectiveValue(item)))
            .Where(candidate => candidate.Value is > 0)
            .Select(candidate => (candidate.Item, Value: candidate.Value!.Value))
            .ToArray();

        var possible =
            from take in takeCandidates
            from drop in dropCandidates
            where FitsInside(take.Item.Item, drop.Item.Item)
            let gain = take.Value - drop.Value
            where gain >= minimumGain
            orderby gain descending, take.Value descending
            select (take, drop, gain);

        var usedTake = new HashSet<DetectedInventoryItem>();
        var usedDrop = new HashSet<DetectedInventoryItem>();
        var result = new List<LootSwapSuggestion>();
        foreach (var pair in possible)
        {
            if (!usedTake.Add(pair.take.Item) || !usedDrop.Add(pair.drop.Item)) continue;
            result.Add(new LootSwapSuggestion(result.Count + 1,
                pair.take.Item, pair.drop.Item, pair.take.Value, pair.drop.Value, pair.gain));
            if (result.Count >= maximumSuggestions) break;
        }
        return result;
    }

    private static bool IsSafeCandidate(DetectedInventoryItem detected)
    {
        if (detected.Confidence < 0.92 || detected.GridKind == "随身区域") return false;
        if (IsCurrency(detected.Item)) return detected.StackCountReliable;

        var types = detected.Item.Types ?? [];
        if (types.Any(type => ExcludedTypes.Contains(type))) return false;
        if (types.Any(type => EligibleTypes.Contains(type))) return true;

        // Old offline caches do not contain type metadata. Keep this fallback
        // deliberately narrow: keys and portable containers are recognizable
        // by stable names, while unknown items are protected from suggestions.
        var searchable = $"{detected.Item.Name} {detected.Item.ShortName}";
        return KeyFallbackTokens.Any(token => searchable.Contains(token,
                   StringComparison.OrdinalIgnoreCase)) ||
               ContainerFallbackTokens.Any(token => searchable.Contains(token,
                   StringComparison.OrdinalIgnoreCase));
    }

    private static int? EffectiveValue(DetectedInventoryItem detected)
    {
        if (!IsCurrency(detected.Item)) return detected.Item.BestPrice;
        if (!detected.StackCountReliable) return null;
        // RUB is exact. USD/EUR stay protected until the price source supplies
        // a current in-game conversion rate; guessing an exchange rate could
        // produce a destructive recommendation.
        return detected.Item.Id.Equals("5449016a4bdc2d6f028b456f",
            StringComparison.OrdinalIgnoreCase)
            ? detected.StackCount
            : null;
    }

    internal static bool IsCurrency(ItemPrice item) => item.Id is
        "5449016a4bdc2d6f028b456f" or
        "5696686a4bdc2da3298b456a" or
        "569668774bdc2da2298b4568";

    private static bool FitsInside(ItemPrice take, ItemPrice drop) =>
        (take.Width <= drop.Width && take.Height <= drop.Height) ||
        (take.Height <= drop.Width && take.Width <= drop.Height);
}
