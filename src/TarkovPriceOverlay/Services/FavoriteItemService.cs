using System.Text.Json;

namespace TarkovPriceOverlay.Services;

public sealed class FavoriteItemService
{
    private readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LootPilot", "favorites.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task<IReadOnlyList<string>> LoadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_path)) return [];
        await using var stream = File.OpenRead(_path);
        return await JsonSerializer.DeserializeAsync<List<string>>(stream, JsonOptions, ct) ?? [];
    }

    public async Task SaveAsync(IEnumerable<string> itemIds, CancellationToken ct = default)
    {
        var ids = itemIds.Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, ids, JsonOptions, ct);
        File.Move(temp, _path, true);
    }
}
