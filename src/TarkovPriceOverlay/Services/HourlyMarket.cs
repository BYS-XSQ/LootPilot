using System.IO.Compression;
using System.Text.Json;
using TarkovPriceOverlay.Models;

namespace TarkovPriceOverlay.Services;

internal sealed record HourlyMarket(string Mode,long[] Times,Dictionary<string,int[]> Prices)
{
    public DateTimeOffset Latest=>DateTimeOffset.FromUnixTimeSeconds(Times[^1]);
    internal static HourlyMarket? Read(string folder,string mode)
    {
        try
        {
            using var stream=File.OpenRead(Path.Combine(folder,"hourly",mode+".json.gz"));
            using var zip=new GZipStream(stream,CompressionMode.Decompress);
            var feed=JsonSerializer.Deserialize<HourlyMarket>(zip,new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if(feed is not {Times.Length:>0 and <=168,Prices.Count:>0} || feed.Mode!=mode ||
               feed.Times.Any(t=>t<0 || t>DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds()) ||
               feed.Times.Zip(feed.Times.Skip(1)).Any(p=>p.First>=p.Second) ||
               feed.Prices.Values.Any(a=>a==null||a.Length!=feed.Times.Length||a.Any(v=>v<0)) ||
               feed.Latest<DateTimeOffset.UtcNow.AddDays(-7))return null;
            return feed;
        }
        catch(Exception ex) when(ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException){return null;}
    }
    public List<PriceHistoryPoint> Trend(string id,TimeSpan range)
    {
        var cutoff=Latest-range;
        if(!Prices.TryGetValue(id,out var prices))return [];
        return Times.Select((t,i)=>new PriceHistoryPoint(id,DateTimeOffset.FromUnixTimeSeconds(t),prices[i]))
            .Where(p=>p.Timestamp>=cutoff&&p.Price>0).ToList();
    }
    public Dictionary<string,PriceStats> Stats()
    {
        var now=Latest;
        var day=Array.FindIndex(Times,t=>t>=now.AddHours(-24).ToUnixTimeSeconds());
        var week=Array.FindIndex(Times,t=>t>=now.AddDays(-7).ToUnixTimeSeconds());
        var result=new Dictionary<string,PriceStats>(StringComparer.OrdinalIgnoreCase);
        foreach(var (id,values) in Prices)
        {
            var current=values[^1];
            if(current<=0)continue;
            var d=values.Skip(day).Where(v=>v>0).Order().ToArray();
            var w=values.Skip(week).Where(v=>v>0).ToArray();
            int median=(int)Math.Round(((double)d[(d.Length-1)/2]+d[d.Length/2])/2);
            int avg=(int)Math.Round(w.Average());
            double? Change(int baseline,int n)=>n>1?100d*(current-baseline)/baseline:null;
            result[id]=new PriceStats(id,current,current,median,(int)Math.Round(d.Average()),avg,null,
                Change(median,d.Length),Change(avg,w.Length),1,d.Length,w.Length,Latest);
        }
        return result;
    }
}
