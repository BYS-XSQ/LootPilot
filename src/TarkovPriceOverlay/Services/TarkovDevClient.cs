using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using TarkovPriceOverlay.Models;
using TarkovPriceOverlay.Configuration;

namespace TarkovPriceOverlay.Services;

public sealed class TarkovDevClient : IPriceDataSource
{
    private readonly HttpClient _http = CreateHttpClient();
    private readonly string _url;
    private readonly AppSettings? _settings;
    private readonly Func<bool>? _isAvailable;

    public TarkovDevClient(string url) => _url = url;
    public TarkovDevClient(AppSettings settings)
    {
        _settings = settings;
        _url = settings.ApiUrl;
        _isAvailable = () => !settings.GameMode.Equals("Season", StringComparison.OrdinalIgnoreCase);
    }
    public string Name => _settings == null ? "tarkov.dev" : $"tarkov.dev ({_settings.GameMode})";

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LootPilot/0.4.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    public async Task<List<ItemPrice>> FetchItemsAsync(CancellationToken ct = default)
    {
        if (_isAvailable?.Invoke() == false)
            throw new InvalidOperationException("tarkov.dev 暂不提供独立赛季服经济数据。");
        if (_settings != null && (_url.TrimEnd('/') == "https://api.tarkov.dev/graphql" || _settings.GameMode.Equals("PvE",StringComparison.OrdinalIgnoreCase)))
            return await FetchJsonAsync(_settings.GameMode.Equals("PvE",StringComparison.OrdinalIgnoreCase) ? "pve" : "regular", ct);
        const string query = """
        query Items {
          items {
            id name shortName width height avg24hPrice types basePrice
            sellFor { price vendor { name } }
            usedInTasks { id }
            hideoutModules { id }
          }
        }
        """;
        using var response = await _http.PostAsJsonAsync(_url, new { query }, ct);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<GraphResponse>(cancellationToken: ct)
            ?? throw new InvalidDataException("tarkov.dev returned an empty response.");
        if (payload.Errors?.Count > 0)
            throw new InvalidDataException(payload.Errors[0].Message);

        return payload.Data?.Items.Select(x =>
        {
            var bestTrader = x.SellFor?
                .Where(s => !string.Equals(s.Vendor.Name, "Flea Market", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.Price).FirstOrDefault();
            return new ItemPrice(x.Id, x.Name, x.ShortName, x.Width, x.Height,
                x.Avg24hPrice, bestTrader?.Price, bestTrader?.Vendor.Name,
                x.UsedInTasks?.Count > 0, x.HideoutModules?.Count > 0, x.Types, x.BasePrice);
        }).ToList() ?? [];
    }

    private async Task<List<ItemPrice>> FetchJsonAsync(string mode, CancellationToken ct)
    {
        var url = $"https://json.tarkov.dev/{mode}/items";
        var translations = (await _http.GetFromJsonAsync<Payload<Dictionary<string,string>>>(url + "_zh",ct))?.Data
            ?? throw new InvalidDataException("缺少物品中文名称。");
        var data = (await _http.GetFromJsonAsync<Payload<ItemMap>>(url,ct))?.Data?.Items
            ?? throw new InvalidDataException("备用源没有物品。");
        var result = new List<ItemPrice>();
        foreach (var item in data.Values)
        {
            if (!translations.TryGetValue(item.Name,out var name) || string.IsNullOrWhiteSpace(name)) continue;
            var trader = item.SellToTrader?.MaxBy(x=>x.PriceRub);
            result.Add(new ItemPrice(item.Id,name,translations.GetValueOrDefault(item.ShortName) ?? name,
                Math.Max(1,item.Width),Math.Max(1,item.Height),item.LastLowPrice ?? item.Avg24hPrice,
                trader?.PriceRub,trader == null ? null : "商人",false,false,item.Types,item.BasePrice));
        }
        if (result.Count == 0 || !result.Any(i=>i.FleaPrice>0)) throw new InvalidDataException("备用物价为空。");
        return result;
    }
    private sealed record Payload<T>(T Data);
    private sealed record ItemMap(Dictionary<string,ApiItem> Items);
    private sealed record Trade(int? PriceRub);

    private sealed class GraphResponse
    {
        [JsonPropertyName("data")] public GraphData? Data { get; set; }
        [JsonPropertyName("errors")] public List<GraphError>? Errors { get; set; }
    }
    private sealed class GraphData { [JsonPropertyName("items")] public List<ApiItem> Items { get; set; } = []; }
    private sealed class GraphError { [JsonPropertyName("message")] public string Message { get; set; } = ""; }
    private sealed class ApiItem
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("shortName")] public string ShortName { get; set; } = "";
        [JsonPropertyName("width")] public int Width { get; set; }
        [JsonPropertyName("height")] public int Height { get; set; }
        public List<Trade>? SellToTrader {get;set;}
        public int? LastLowPrice {get;set;}
        [JsonPropertyName("avg24hPrice")] public int? Avg24hPrice { get; set; }
        [JsonPropertyName("basePrice")] public int? BasePrice { get; set; }
        [JsonPropertyName("types")] public List<string>? Types { get; set; }
        [JsonPropertyName("sellFor")] public List<ApiSell>? SellFor { get; set; }
        [JsonPropertyName("usedInTasks")] public List<ApiRef>? UsedInTasks { get; set; }
        [JsonPropertyName("hideoutModules")] public List<ApiRef>? HideoutModules { get; set; }
    }
    private sealed class ApiSell
    {
        [JsonPropertyName("price")] public int Price { get; set; }
        [JsonPropertyName("vendor")] public ApiVendor Vendor { get; set; } = new();
    }
    private sealed class ApiVendor { [JsonPropertyName("name")] public string Name { get; set; } = ""; }
    private sealed class ApiRef { [JsonPropertyName("id")] public string Id { get; set; } = ""; }
}
