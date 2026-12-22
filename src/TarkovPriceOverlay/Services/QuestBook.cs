using System.Text.Json;
namespace TarkovPriceOverlay.Services;

internal record Need(string Action,string[] Ids,string[] Names,string Aliases,int Count,bool Fir,bool Optional)
{
    public string Label => $"{(Optional?"可选 · ":"")}{Action} ×{Count}{(Ids.Length>1?"（任选合计）":"")}{(Fir?" · 需带勾":"")}";
}
internal record Link(string Id,string State);
internal record Quest(string Id,string Name,string English,string Trader,int Level,string[] Goals,Need[] Needs,Link[] Before)
{
    public string Search {get;}=string.Join(" ",Name,English,Trader,string.Join(" ",Needs.Select(n=>string.Join(" ",n.Names)+" "+n.Aliases)));
}
internal class QuestBook
{
    public bool Enabled {get;set;}
    public HashSet<string> Tracked {get;set;}=[];
    public HashSet<string> Done {get;set;}=[];
    private static readonly Dictionary<string,Quest[]> Books=new();
    private static string Mode(string mode)=>mode.ToLowerInvariant() switch {"pve"=>"pve","pvp"=>"regular",_=>"season"};
    public static Quest[] List(string mode)
    {
        var key=Mode(mode);
        if(key=="season")return [];
        lock(Books)
        {
            if(Books.TryGetValue(key,out var book))return book;
            var assembly=typeof(QuestBook).Assembly;
            using var stream=assembly.GetManifestResourceStream("TarkovPriceOverlay.Assets.tasks-"+key+".json")!;
            return Books[key]=JsonSerializer.Deserialize<Quest[]>(stream)!.OrderBy(q=>q.Level).ToArray();
        }
    }
    private static string FileName(string mode)=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LootPilot","quests-"+Mode(mode)+".json");
    public static QuestBook Load(string mode)
    {
        var file=FileName(mode);
        if(!File.Exists(file))return new();
        var book=JsonSerializer.Deserialize<QuestBook>(File.ReadAllText(file));
        return book is {Tracked:not null,Done:not null}?book:throw new InvalidDataException("任务记录无法读取");
    }
    public void Save(string mode)
    {
        var file=FileName(mode);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp=file+"."+Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp,JsonSerializer.Serialize(this));
        File.Move(tmp,file,true);
    }
    public static Dictionary<string,string[]> Marks(string mode)
    {
        try{return Load(mode).Build(mode);}
        catch(Exception e){System.Diagnostics.Trace.WriteLine(e);return [];}
    }
    public Dictionary<string,string[]> Build(string mode)
    {
        if(!Enabled||Tracked.Count==0)return [];
        return List(mode).Where(q=>Tracked.Contains(q.Id)&&!Done.Contains(q.Id))
            .SelectMany(q=>q.Needs.SelectMany(n=>n.Ids.Select(id=>(id,q,n))))
            .GroupBy(x=>x.id).ToDictionary(g=>g.Key,g=>g.GroupBy(x=>x.q.Id)
                .Select(s=>s.First().q.Name+" · "+string.Join(" / ",s.Select(x=>x.n.Label))).ToArray());
    }
}
