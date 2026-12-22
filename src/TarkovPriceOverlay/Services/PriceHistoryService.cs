using TarkovPriceOverlay.Models;

namespace TarkovPriceOverlay.Services;

/// <summary>
/// Reads server snapshots only. Local files are a cache, never a second price source.
/// </summary>
public sealed class PriceHistoryService
{
    private readonly Func<string> _modeProvider;
    private readonly Func<string> _directoryProvider;
    private readonly SemaphoreSlim _gate = new(1,1);
    private string? _loadedMode;
    private sealed record Cloud(HourlyMarket Feed,Dictionary<string,PriceStats> Stats);
    private volatile Cloud? _cloud;
    private readonly SemaphoreSlim _sync=new(1,1);
    private string? _failedMode;
    public async Task SyncAsync(bool force=false,CancellationToken ct=default)
    {
        var mode=NormalizeMode(_modeProvider());
        var folder=_directoryProvider();
        await _sync.WaitAsync(ct);
        try
        {
            if(mode==NormalizeMode(_modeProvider()))
            {
                var path=Path.Combine(folder,"hourly",mode+".json.gz");
                var due=DateTime.UtcNow.AddMinutes(-7);
                var slot=new DateTime(due.Year,due.Month,due.Day,due.Hour,0,0,DateTimeKind.Utc).AddMinutes(7);
                if(force||File.GetLastWriteTimeUtc(path)<slot||_cloud?.Feed.Mode!=mode||_failedMode==mode)
                {
                    await Task.Run(()=>MarketSync.DownloadAsync(folder,mode,ct),ct);
                    _failedMode=null;
                }
            }
        }
        catch(Exception e) when(!ct.IsCancellationRequested)
        {
            _failedMode=mode;
            System.Diagnostics.Trace.WriteLine(e.Message);
        }
        finally {_sync.Release();}
        if(mode==NormalizeMode(_modeProvider()))await LoadAsync(ct);
    }
    public async Task RunSyncAsync(CancellationToken ct)
    {
        try
        {
            while(!ct.IsCancellationRequested)
            {
                try {await SyncAsync(false,ct);}
                catch(Exception e) when(!ct.IsCancellationRequested){System.Diagnostics.Trace.WriteLine(e.Message);}
                var now=DateTimeOffset.UtcNow;
                var next=new DateTimeOffset(now.Year,now.Month,now.Day,now.Hour,7,0,TimeSpan.Zero);
                if(next<=now)next=next.AddHours(1);
                await Task.Delay(next-now,ct);
            }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){}
    }
    public string SourceLabel=>_cloud is { } c && c.Feed.Mode==NormalizeMode(_modeProvider())
        ? (_failedMode==_loadedMode?"同步失败 · 缓存":"云端小时价")+$" · {c.Feed.Latest.ToLocalTime():MM-dd HH:mm} · {c.Feed.Times.Length} 次"
        : _failedMode==_loadedMode?"同步失败 · 暂无云端缓存":"等待首次同步";

    private async Task ReadHourlyAsync(CancellationToken ct)
    {
        var mode=_loadedMode!;
        var folder=_directoryProvider();
        var cloud=await Task.Run(()=>{
            var feed=HourlyMarket.Read(folder,mode);
            if(feed==null)return null;
            return new Cloud(feed,feed.Stats());
        },ct);
        if(NormalizeMode(_modeProvider())==mode)_cloud=cloud;
    }

    public PriceHistoryService(Func<string> modeProvider, Func<string> directoryProvider,
        Func<int>? refreshIntervalMinutesProvider = null)
    {
        _modeProvider = modeProvider;
        _directoryProvider = directoryProvider;
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _loadedMode=NormalizeMode(_modeProvider());
            await ReadHourlyAsync(ct);
        }
        finally { _gate.Release(); }
    }

    public PriceStats? GetStats(string itemId)
        => _cloud is {} c && c.Feed.Mode==NormalizeMode(_modeProvider()) ? c.Stats.GetValueOrDefault(itemId) : null;

    public IReadOnlyList<PriceHistoryPoint> GetTrend(string itemId, TimeSpan range,
        int maximumPoints = 56)
    {
        if(_cloud is not {} cloud || cloud.Feed.Mode!=NormalizeMode(_modeProvider()))return [];
        var points=cloud.Feed.Trend(itemId,range);
        if (points.Count <= maximumPoints) return points;

        var bucketCount = Math.Max(1, maximumPoints);
        var bucketSize = (points.Count + bucketCount - 1) / bucketCount;
        return points.Chunk(bucketSize)
            .Select(bucket => new PriceHistoryPoint(
                itemId,
                bucket[^1].Timestamp,
                (int)Math.Round(bucket.Average(point => point.Price))))
            .ToList();
    }

    public IReadOnlyList<PriceMover> GetMovers(IEnumerable<ItemPrice> items,
        TimeSpan range, bool rising, int limit = 8)
    {
        var byId = items.ToDictionary(item => item.Id,
            StringComparer.OrdinalIgnoreCase);
        if(_cloud is not {} cloud || cloud.Feed.Mode!=NormalizeMode(_modeProvider()))return [];
        return cloud.Stats.Values
            .Select(stats =>
            {
                byId.TryGetValue(stats.ItemId, out var item);
                return (Stats: stats, Item: item, Change: stats.Change(range));
            })
            .Where(candidate => candidate.Item is not null && candidate.Change is not null &&
                               candidate.Stats.SampleCount(range) >= 2 &&
                               candidate.Stats.CurrentPrice > 0 && (rising ? candidate.Change>0 : candidate.Change<0))
            .OrderByDescending(candidate => rising ? candidate.Change : -candidate.Change)
            .Take(limit)
            .Select(candidate => new PriceMover(
                candidate.Item!, candidate.Stats, candidate.Change!.Value))
            .ToList();
    }

    private static string NormalizeMode(string? mode) => mode?.ToLowerInvariant() switch
    {
        "pve" => "pve",
        "season" => "season",
        _ => "pvp"
    };

}

public sealed record PriceMover(ItemPrice Item, PriceStats Stats, double Change);
