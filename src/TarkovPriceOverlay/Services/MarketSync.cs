using System.Net.Http;
using System.Security.Cryptography;

namespace TarkovPriceOverlay.Services;

internal static class MarketSync
{
    private const string Endpoint="https://218.244.138.190/v1/";
    private const string Fingerprint="D51FBFB429E61924A00A0C32AB8AAFD471DBAC24EC7AD804EE4B50A016C7E182";
    private static readonly HttpClient Client=new(new HttpClientHandler
    {
        AllowAutoRedirect=false, UseCookies=false, UseProxy=false,
        ServerCertificateCustomValidationCallback=(request,cert,_,_)=>cert!=null &&
            request.RequestUri?.Host=="218.244.138.190" &&
            cert.NotBefore.ToUniversalTime()<=DateTime.UtcNow && cert.NotAfter.ToUniversalTime()>DateTime.UtcNow &&
            cert.GetCertHashString(HashAlgorithmName.SHA256)==Fingerprint
    }) {Timeout=TimeSpan.FromSeconds(25),MaxResponseContentBufferSize=12*1024*1024};

    internal static async Task DownloadAsync(string folder,string mode,CancellationToken token)
    {
        if(mode is not ("pvp" or "pve" or "season"))throw new InvalidDataException("未知模式");
        var stage=Path.Combine(folder,"hourly",".sync-"+Guid.NewGuid().ToString("N"));
        var dest=Path.Combine(stage,"hourly");
        Directory.CreateDirectory(dest);
        var name=mode+".json.gz";
        var tmp=Path.Combine(dest,name);
        try
        {
            using var response=await Client.GetAsync(Endpoint+name,token);
            response.EnsureSuccessStatusCode();
            await File.WriteAllBytesAsync(tmp,await response.Content.ReadAsByteArrayAsync(token),token);
            var feed=HourlyMarket.Read(stage,mode)??throw new InvalidDataException("行情格式错误");
            if(feed.Prices.Count<500||feed.Latest<DateTimeOffset.UtcNow.AddHours(-3)||
                HourlyMarket.Read(folder,mode)?.Latest>feed.Latest)
                throw new InvalidDataException("快照不完整或已过期");
            File.Move(tmp,Path.Combine(folder,"hourly",name),true);
        }
        finally
        {
            try {File.Delete(tmp);Directory.Delete(dest);Directory.Delete(stage);}catch(IOException){}
        }
    }
}
