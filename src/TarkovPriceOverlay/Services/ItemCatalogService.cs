using TarkovPriceOverlay.Models;

namespace TarkovPriceOverlay.Services;

public sealed class ItemCatalogService
{
    private readonly JsonItemCache _cache;
    private readonly IReadOnlyList<IPriceDataSource> _sources;
    private readonly ItemTypeMetadataClient? _typeMetadata;
    private List<ItemPrice> _items = [];
    private IReadOnlyList<SearchCandidate> _searchCandidates = [];
    private IReadOnlyDictionary<string, ItemPrice> _exactMatches =
        new Dictionary<string, ItemPrice>(StringComparer.Ordinal);
    private int _maximumCandidateLength;
    public DateTimeOffset? UpdatedAt { get; private set; }
    public string Diagnostics { get; private set; } = "尚未联网刷新";
    public string? LastRefreshError { get; private set; }
    public string CurrentSource { get; private set; } = "无";
    public int Count => _items.Count;

    public ItemPrice? FindById(string id) => _items.FirstOrDefault(item =>
        item.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public ItemCatalogService(JsonItemCache cache, IReadOnlyList<IPriceDataSource> sources,
        ItemTypeMetadataClient? typeMetadata = null, PriceHistoryService? priceHistory = null)
        => (_cache, _sources, _typeMetadata) =
            (cache, sources, typeMetadata);

    public IReadOnlyList<ItemPrice> Items => _items;

    public async Task<bool> InitializeAsync(CancellationToken ct = default)
    {
        await ReloadCacheAsync(ct);
        return await RefreshAsync(ct);
    }

    public void ClearMode()
    {
        SetItems([]);
        UpdatedAt = null;
        CurrentSource = "无缓存";
    }

    public async Task<bool> ReloadCacheAsync(CancellationToken ct = default)
    {
        CacheEnvelope? cached;
        try { cached = await _cache.LoadAsync(ct); }
        catch (System.Text.Json.JsonException) { cached = null; }
        if (cached is null)
        {
            SetItems([]);
            UpdatedAt = null;
            CurrentSource = "无缓存";
            return false;
        }
        SetItems(await EnrichTypesAsync(cached.Items, ct));
        UpdatedAt = cached.UpdatedAt;
        CurrentSource = cached.Source;
        return true;
    }

    public async Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        var errors = new List<string>();
        var checks = new List<string>();
        Diagnostics="刷新中";
        foreach (var source in _sources)
        {
            try
            {
                var fresh = MergeUsageFlags(await source.FetchItemsAsync(ct));
                if (fresh.Count == 0) throw new InvalidDataException("物价为空，保留缓存。");
                fresh = await EnrichTypesAsync(fresh, ct);
                var envelope = new CacheEnvelope(DateTimeOffset.UtcNow, fresh, source.Name);
                await _cache.SaveAsync(envelope, ct);
                SetItems(fresh);
                UpdatedAt = envelope.UpdatedAt;
                CurrentSource = source.Name;
                checks.Add(source.Name + " 成功");
                Diagnostics = string.Join(" · ",checks);
                LastRefreshError = null;
                return true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var reason = ex is System.Net.Http.HttpRequestException {StatusCode: { } status} ? $"HTTP {(int)status}"
                    : ex is OperationCanceledException ? "超时" : ex.GetType().Name;
                checks.Add(source.Name + " " + reason);
                errors.Add($"{source.Name}: {ex.Message}");
            }
        }
        Diagnostics = string.Join(" · ", checks);
        LastRefreshError = string.Join(Environment.NewLine, errors);
        return false;
    }

    private async Task<List<ItemPrice>> EnrichTypesAsync(List<ItemPrice> items,
        CancellationToken ct)
    {
        if (_typeMetadata is null || items.All(item => item.Types is { Count: > 0 }))
            return items;
        return await _typeMetadata.EnrichAsync(items, ct);
    }

    private List<ItemPrice> MergeUsageFlags(List<ItemPrice> fresh)
    {
        if (_items.Count == 0) return fresh;
        var oldById = _items.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        return fresh.Select(item =>
        {
            if (!oldById.TryGetValue(item.Id, out var old)) return item;
            return item with
            {
                UsedInTasks = item.UsedInTasks || old.UsedInTasks,
                UsedInHideout = item.UsedInHideout || old.UsedInHideout
            };
        }).ToList();
    }

    public (ItemPrice? Item, double Score) FindBest(string text)
    {
        var normalized = Normalize(text);
        if (string.IsNullOrWhiteSpace(normalized) || _searchCandidates.Count == 0)
            return (null, 0);

        // Prefer a complete OCR/name match before substring matching. Without
        // this, "VOG-17" can incorrectly select the shorter "G17" alias.
        if (_exactMatches.TryGetValue(normalized, out var exact)) return (exact, 1);

        var contained = _searchCandidates
            .Where(x => (x.Name.Length >= 4 || x.Name.Length >= 2 && ContainsCjk(x.Name)) &&
                        normalized.Contains(x.Name))
            .OrderByDescending(x => x.Name.Length)
            .FirstOrDefault();
        if (contained?.Item is not null) return (contained.Item, 1);

        // Two/three-character OCR fragments are too ambiguous for fuzzy
        // matching, but exact short names such as TT and PP still work above.
        if (normalized.Length <= 3) return (null, 0);
        var previous = new int[_maximumCandidateLength + 1];
        var current = new int[_maximumCandidateLength + 1];
        var ranked = _searchCandidates
            .Select(x => (x.Item, Score: Similarity(normalized, x.Name, previous, current)))
            .GroupBy(x => x.Item.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(x => x.Score).First())
            .OrderByDescending(x => x.Score)
            .Take(2)
            .ToList();
        if (ranked.Count == 0 || ranked[0].Score < 0.70) return (null, 0);
        if (ranked.Count > 1 && ranked[0].Score < 0.90 && ranked[0].Score - ranked[1].Score < 0.07)
            return (null, 0);
        return ranked[0];
    }

    private void SetItems(List<ItemPrice> items)
    {
        _items = items;
        var candidates = items.SelectMany(item => new[]
            {
                new SearchCandidate(item, Normalize(item.Name)),
                new SearchCandidate(item, Normalize(item.ShortName))
            })
            .Where(candidate => candidate.Name.Length > 0)
            .ToList();
        _searchCandidates = candidates;
        _exactMatches = candidates
            .GroupBy(candidate => candidate.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Item,
                StringComparer.Ordinal);
        _maximumCandidateLength = candidates.Count == 0
            ? 0
            : candidates.Max(candidate => candidate.Name.Length);
    }

    private static string Normalize(string value) =>
        new(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static bool ContainsCjk(string value) =>
        value.Any(character => character is >= '\u3400' and <= '\u9FFF');

    private static double Similarity(string a, string b, int[] previous, int[] current)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
        for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1),
                    previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return 1d - (double)previous[b.Length] / Math.Max(a.Length, b.Length);
    }

    private sealed record SearchCandidate(ItemPrice Item, string Name);
}
