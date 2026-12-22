using System.Net;
using System.Net.Http;
using System.Text.Json;
using TarkovPriceOverlay.Models;

namespace TarkovPriceOverlay.Services;

/// <summary>
/// Supplies item taxonomy and safety flags for price sources that omit them.
/// The compact metadata snapshot is cached locally because it changes far
/// less often than prices.
/// </summary>
public sealed class ItemTypeMetadataClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly HttpClient _http;
    private readonly Func<string> _modeProvider;
    private readonly string _cacheDirectory;

    public ItemTypeMetadataClient(Func<string> modeProvider, string? cacheDirectory = null)
    {
        _modeProvider = modeProvider;
        _cacheDirectory = cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LootPilot");
        _http = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All
        })
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("LootPilot/0.4.0");
    }

    public async Task<List<ItemPrice>> EnrichAsync(List<ItemPrice> items,
        CancellationToken ct = default)
    {
        if (items.Count == 0) return items;

        var metadata = await LoadAsync(ct);
        if (metadata.IsEmpty) return items;

        return items.Select(item => item with
            {
                Types = item.Types is { Count: > 0 }
                    ? item.Types
                    : metadata.Types.GetValueOrDefault(item.Id),
                UsedInTasks = item.UsedInTasks || metadata.TaskItemIds.Contains(item.Id),
                UsedInHideout = item.UsedInHideout || metadata.HideoutItemIds.Contains(item.Id)
            })
            .ToList();
    }

    private async Task<MetadataSnapshot> LoadAsync(CancellationToken ct)
    {
        var path = Path.Combine(_cacheDirectory,
            $"item-metadata-{NormalizeMode(_modeProvider())}.json");

        if (File.Exists(path) &&
            File.GetLastWriteTimeUtc(path) >= DateTime.UtcNow.AddDays(-7))
            return await ReadCacheAsync(path, ct);

        try
        {
            var remote = await FetchRemoteAsync(ct);
            if (!remote.IsEmpty)
            {
                Directory.CreateDirectory(_cacheDirectory);
                var temporaryPath = path + ".tmp";
                await using (var stream = File.Create(temporaryPath))
                    await JsonSerializer.SerializeAsync(stream, remote, JsonOptions, ct);
                File.Move(temporaryPath, path, true);
                return remote;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Price refresh and offline scanning remain available when this
            // optional metadata service is unavailable.
        }

        return File.Exists(path)
            ? await ReadCacheAsync(path, ct)
            : MetadataSnapshot.Empty;
    }

    private static async Task<MetadataSnapshot> ReadCacheAsync(
        string path, CancellationToken ct)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            var cached = await JsonSerializer.DeserializeAsync<MetadataSnapshot>(
                stream, JsonOptions, ct);
            return cached is null ? MetadataSnapshot.Empty : new MetadataSnapshot
            {
                Types = new(cached.Types, StringComparer.OrdinalIgnoreCase),
                TaskItemIds = new(cached.TaskItemIds, StringComparer.OrdinalIgnoreCase),
                HideoutItemIds = new(cached.HideoutItemIds, StringComparer.OrdinalIgnoreCase)
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return MetadataSnapshot.Empty;
        }
    }

    private async Task<MetadataSnapshot> FetchRemoteAsync(CancellationToken ct)
    {
        var endpointMode = NormalizeMode(_modeProvider()) switch
        {
            "pve" => "pve",
            "season" => "pvp-season",
            _ => "regular"
        };
        var typesTask = TryFetchAsync(
            () => FetchTypesAsync(endpointMode, ct),
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase), ct);
        var taskItemsTask = TryFetchAsync(
            () => FetchTaskItemIdsAsync(endpointMode, ct),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase), ct);
        var hideoutItemsTask = TryFetchAsync(
            () => FetchHideoutItemIdsAsync(endpointMode, ct),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase), ct);
        await Task.WhenAll(typesTask, taskItemsTask, hideoutItemsTask);
        return new MetadataSnapshot
        {
            Types = await typesTask,
            TaskItemIds = await taskItemsTask,
            HideoutItemIds = await hideoutItemsTask
        };
    }

    private async Task<Dictionary<string, List<string>>> FetchTypesAsync(
        string endpointMode, CancellationToken ct)
    {
        using var document = await FetchDocumentAsync($"{endpointMode}/items", ct);
        var items = FindItemsContainer(document.RootElement);
        if (items.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))
            return new(StringComparer.OrdinalIgnoreCase);

        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray()) AddItemTypes(item, result);
        }
        else
        {
            // The current static API returns data.items as an object keyed by
            // item ID. Keep array support for older snapshots and mirrors.
            foreach (var property in items.EnumerateObject())
                AddItemTypes(property.Value, result);
        }
        return result;
    }

    private async Task<HashSet<string>> FetchTaskItemIdsAsync(
        string endpointMode, CancellationToken ct)
    {
        using var document = await FetchDocumentAsync($"{endpointMode}/tasks", ct);
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var data = FindData(document.RootElement);

        if (data.TryGetProperty("questItems", out var questItems))
            AddIdsFromCollection(questItems, result);

        if (!data.TryGetProperty("tasks", out var tasks)) return result;
        foreach (var task in EnumerateCollection(tasks))
        {
            if (task.TryGetProperty("objectives", out var objectives))
                foreach (var objective in EnumerateCollection(objectives))
                {
                    AddStringProperty(objective, "item", result);
                    AddStringArrayProperty(objective, "items", result);
                }

            if (task.TryGetProperty("neededKeys", out var neededKeys))
                foreach (var keyGroup in EnumerateCollection(neededKeys))
                {
                    AddStringProperty(keyGroup, "item", result);
                    AddStringArrayProperty(keyGroup, "keys", result);
                }
        }
        return result;
    }

    private async Task<HashSet<string>> FetchHideoutItemIdsAsync(
        string endpointMode, CancellationToken ct)
    {
        using var document = await FetchDocumentAsync($"{endpointMode}/hideout", ct);
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stations = FindData(document.RootElement);
        foreach (var station in EnumerateCollection(stations))
        {
            if (!station.TryGetProperty("levels", out var levels)) continue;
            foreach (var level in EnumerateCollection(levels))
            {
                if (!level.TryGetProperty("itemRequirements", out var requirements)) continue;
                foreach (var requirement in EnumerateCollection(requirements))
                    AddStringProperty(requirement, "item", result);
            }
        }
        return result;
    }

    private async Task<JsonDocument> FetchDocumentAsync(string relativePath,
        CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            $"https://json.tarkov.dev/{relativePath}",
            HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static void AddItemTypes(JsonElement item,
        Dictionary<string, List<string>> result)
    {
        if (!item.TryGetProperty("id", out var idElement)) return;
        var id = idElement.GetString();
        if (string.IsNullOrWhiteSpace(id) ||
            !item.TryGetProperty("types", out var typeElement) ||
            typeElement.ValueKind != JsonValueKind.Array) return;

        var types = typeElement.EnumerateArray()
            .Select(type => type.GetString())
            .Where(type => !string.IsNullOrWhiteSpace(type))
            .Select(type => type!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (types.Count > 0) result[id] = types;
    }

    private static JsonElement FindItemsContainer(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) return root;
        if (root.ValueKind != JsonValueKind.Object) return default;
        if (root.TryGetProperty("items", out var direct)) return direct;
        if (!root.TryGetProperty("data", out var data)) return default;
        if (data.ValueKind == JsonValueKind.Array) return data;
        return data.ValueKind == JsonValueKind.Object &&
               data.TryGetProperty("items", out var nested)
            ? nested
            : default;
    }

    private static JsonElement FindData(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty("data", out var data)
            ? data
            : root;

    private static IEnumerable<JsonElement> EnumerateCollection(JsonElement collection)
    {
        if (collection.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in collection.EnumerateArray()) yield return element;
        }
        else if (collection.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in collection.EnumerateObject()) yield return property.Value;
        }
    }

    private static void AddIdsFromCollection(JsonElement collection, HashSet<string> result)
    {
        foreach (var element in EnumerateCollection(collection))
            AddStringProperty(element, "id", result);
    }

    private static void AddStringProperty(JsonElement element, string propertyName,
        HashSet<string> result)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(propertyName, out var value) &&
            value.ValueKind == JsonValueKind.String &&
            value.GetString() is { Length: > 0 } id)
            result.Add(id);
    }

    private static void AddStringArrayProperty(JsonElement element, string propertyName,
        HashSet<string> result)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(propertyName, out var values) ||
            values.ValueKind != JsonValueKind.Array) return;
        foreach (var value in values.EnumerateArray())
            if (value.ValueKind == JsonValueKind.String &&
                value.GetString() is { Length: > 0 } id)
                result.Add(id);
    }

    private static async Task<T> TryFetchAsync<T>(Func<Task<T>> fetch, T fallback,
        CancellationToken ct)
    {
        try
        {
            return await fetch();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return fallback;
        }
        catch (HttpRequestException)
        {
            return fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }

    private static string NormalizeMode(string? mode) => mode?.ToLowerInvariant() switch
    {
        "pve" => "pve",
        "season" => "season",
        _ => "pvp"
    };

    private sealed class MetadataSnapshot
    {
        public Dictionary<string, List<string>> Types { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> TaskItemIds { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> HideoutItemIds { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
        public bool IsEmpty => Types.Count == 0 && TaskItemIds.Count == 0 &&
                               HideoutItemIds.Count == 0;
        public static MetadataSnapshot Empty => new();
    }
}
