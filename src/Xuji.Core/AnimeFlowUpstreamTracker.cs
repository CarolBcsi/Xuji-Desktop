using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record AnimeFlowUpstreamItem(string Name,string Version,string Path,long UpdateTime,string Api,string Sha256);
public sealed record AnimeFlowUpstreamCheck(DateTimeOffset CheckedAt,string SnapshotId,int SourceCount,string[] ChangedSources,bool FirstSync);
sealed record AnimeFlowUpstreamPointer(string SnapshotId,DateTimeOffset CheckedAt);
sealed record AnimeFlowUpstreamSnapshot(string SnapshotId,DateTimeOffset CheckedAt,AnimeFlowUpstreamItem[] Sources);

/// <summary>Tracks and caches the upstream's inert JSON plugin rules. It never executes plugin code or applies changed rules to active adapters.</summary>
public static class AnimeFlowUpstreamTracker {
    // API 3 is a valid catalogue entry. Registration never implies that a rule
    // has an executable adapter, and never grants download permission.
    internal static bool DirectoryApi(string value)=>value is "1" or "2" or "3";
    public static AnimeFlowUpstreamItem[] BundledSources(){
        using var stream=typeof(AnimeFlowUpstreamTracker).Assembly.GetManifestResourceStream("Xuji.BuiltinFlowDirectory.json")!;
        return JsonSerializer.Deserialize<AnimeFlowUpstreamSnapshot>(stream)!.Sources;
    }
    // A previous installation may already have a complete, but older, snapshot.
    // Keep its entries and order. Only supplement it when this release is newer.
    internal static AnimeFlowUpstreamItem[] DisplaySources(string root){
        var cached=ReadLatestSources(root);
        var bundled=BundledSources();
        if(cached.Length==0)return bundled;
        if(cached.Max(x=>x.UpdateTime)>=bundled.Max(x=>x.UpdateTime))return cached;
        var names=cached.Select(x=>x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return cached.Concat(bundled.Where(x=>names.Add(x.Name))).Take(MaxSources).ToArray();
    }
    const string IndexUrl="https://raw.githubusercontent.com/openAnimeFlow/animeFlow-assets/main/plugins/index.json";
    const string Origin="https://raw.githubusercontent.com";
    const int IndexLimit=256*1024,RuleLimit=1024*1024,MaxSources=64;
    static readonly JsonSerializerOptions JsonOptions=new(){PropertyNameCaseInsensitive=true,MaxDepth=24};
    static readonly Regex RuleFile=new(@"\A[a-zA-Z0-9_-]{1,80}\.json\z",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly Regex SnapshotKey=new(@"\A[0-9A-F]{64}\z",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

    public static bool NeedsCheck(string root,DateTimeOffset now,TimeSpan? interval=null){
        var pointer=ReadPointer(root);
        return pointer==null||pointer.CheckedAt>now||now-pointer.CheckedAt>=(interval??TimeSpan.FromHours(12));
    }

    /// <summary>Reads the last complete, locally cached directory without contacting the upstream.</summary>
    public static AnimeFlowUpstreamItem[] ReadLatestSources(string root){
        var snapshot=ReadCurrentSnapshot(root);
        if(snapshot==null)return [];
        if(snapshot.Sources is null||snapshot.Sources.Length is 0 or > MaxSources||snapshot.Sources.Any(x=>x is null))
            throw new InvalidDataException("AnimeFlow 本地目录数量异常。");
        var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(snapshot.Sources,JsonOptions)));
        if(!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(digest),Encoding.ASCII.GetBytes(snapshot.SnapshotId)))
            throw new InvalidDataException("AnimeFlow 本地目录快照摘要不匹配。");
        string folder=Path.GetFullPath(root);
        foreach(var item in snapshot.Sources){
            if(item.Name.Length is 0 or >96||item.Name.Any(char.IsControl)||!DirectoryApi(item.Api)||!RuleFile.IsMatch(item.Path)||!SnapshotKey.IsMatch(item.Sha256))
                throw new InvalidDataException("AnimeFlow 本地目录条目无效。");
            var path=Path.Combine(folder,"snapshots",snapshot.SnapshotId,item.Path);
            RejectLink(path);
            var info=new FileInfo(path);
            if(!info.Exists||info.Length is <=0 or >RuleLimit)throw new InvalidDataException($"AnimeFlow 本地规则文件缺失或超限：{item.Name}");
            var bytes=File.ReadAllBytes(path);
            var actual=Convert.ToHexString(SHA256.HashData(bytes));
            if(!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual),Encoding.ASCII.GetBytes(item.Sha256)))
                throw new InvalidDataException($"AnimeFlow 本地规则摘要不匹配：{item.Name}");
        }
        return snapshot.Sources.ToArray();
    }

    public static Task<AnimeFlowUpstreamCheck> SyncAsync(string root,CancellationToken token=default){
        var handler=new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false,Credentials=null,ConnectTimeout=TimeSpan.FromSeconds(8),AutomaticDecompression=DecompressionMethods.All,MaxResponseHeadersLength=16};
        return SyncAsync(root,handler,token);
    }

    internal static async Task<AnimeFlowUpstreamCheck> SyncAsync(string root,HttpMessageHandler handler,CancellationToken token=default){
        string folder=Path.GetFullPath(root);Directory.CreateDirectory(folder);RejectLink(folder);
        using var client=new HttpClient(handler,disposeHandler:true){Timeout=TimeSpan.FromSeconds(25)};
        var indexBytes=await Fetch(client,new Uri(IndexUrl),IndexLimit,token).ConfigureAwait(false);
        var rows=ReadIndex(indexBytes);
        var rules=new List<(AnimeFlowUpstreamItem Item,byte[] Bytes)>(rows.Length);
        foreach(var row in rows){
            token.ThrowIfCancellationRequested();
            var uri=new Uri(Origin+"/openAnimeFlow/animeFlow-assets/main/plugins/"+row.Path,UriKind.Absolute);
            var bytes=await Fetch(client,uri,RuleLimit,token).ConfigureAwait(false);
            var (name,version)=ReadRule(bytes);
            if(!name.Equals(row.Name,StringComparison.Ordinal)||!version.Equals(row.Version,StringComparison.Ordinal))
                throw new InvalidDataException($"上游目录与规则不一致：{row.Name}");
            var item=row with{Sha256=Convert.ToHexString(SHA256.HashData(bytes))};
            rules.Add((item,bytes));
        }
        token.ThrowIfCancellationRequested();
        var sources=rules.Select(x=>x.Item).ToArray();
        string snapshotId=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(sources,JsonOptions)));
        var prior=ReadCurrentSnapshot(folder);
        bool first=prior==null;
        var before=prior?.Sources.ToDictionary(x=>x.Name,x=>x.Sha256,StringComparer.Ordinal)??new Dictionary<string,string>(StringComparer.Ordinal);
        var changed=sources.Where(x=>!before.TryGetValue(x.Name,out var digest)||digest!=x.Sha256).Select(x=>x.Name).ToArray();
        var now=DateTimeOffset.UtcNow;
        string snapshots=Path.Combine(folder,"snapshots");Directory.CreateDirectory(snapshots);RejectLink(snapshots);
        string destination=Path.Combine(snapshots,snapshotId);
        if(Directory.Exists(destination)){
            RejectLink(destination);
            var existing=Path.Combine(destination,"snapshot.json");RejectLink(existing);
            if(new FileInfo(existing).Length>128*1024||ReadSnapshotFile(existing)?.SnapshotId!=snapshotId)
                throw new IOException("已有 AnimeFlow 快照与本次校验结果不符；保留现场并停止发布。");
        }else{
            string staged=Path.Combine(snapshots,".pending-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staged);
            try{
                foreach(var pair in rules){
                    token.ThrowIfCancellationRequested();
                    var file=Path.Combine(staged,pair.Item.Path);
                    await File.WriteAllBytesAsync(file,pair.Bytes,token).ConfigureAwait(false);
                }
                await File.WriteAllBytesAsync(Path.Combine(staged,"snapshot.json"),JsonSerializer.SerializeToUtf8Bytes(new AnimeFlowUpstreamSnapshot(snapshotId,now,sources),JsonOptions),token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();Directory.Move(staged,destination);
            }catch{if(Directory.Exists(staged))Directory.Delete(staged,true);throw;}
        }
        var pointer=new AnimeFlowUpstreamPointer(snapshotId,now);
        var temp=Path.Combine(folder,".latest-"+Guid.NewGuid().ToString("N")+".tmp");
        try{
            await File.WriteAllBytesAsync(temp,JsonSerializer.SerializeToUtf8Bytes(pointer,JsonOptions),token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();File.Move(temp,Path.Combine(folder,"latest.json"),true);
        }finally{if(File.Exists(temp))File.Delete(temp);}
        return new(now,snapshotId,sources.Length,changed,first);
    }

    static async Task<byte[]> Fetch(HttpClient client,Uri uri,int limit,CancellationToken token){
        if(uri.Scheme!=Uri.UriSchemeHttps||uri.Host!="raw.githubusercontent.com"||uri.UserInfo.Length!=0||uri.Fragment.Length!=0)throw new InvalidDataException("上游地址不在固定 HTTPS 主机内。");
        using var request=new HttpRequestMessage(HttpMethod.Get,uri);request.Headers.UserAgent.ParseAdd("Xuji-AnimeFlow-Upstream/1.0");request.Headers.Accept.ParseAdd("application/json");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        if(response.RequestMessage?.RequestUri!=uri||(int)response.StatusCode is >=300 and <400)throw new InvalidDataException("上游重定向已阻止。");
        if(response.StatusCode!=HttpStatusCode.OK)throw new HttpRequestException($"上游返回 HTTP {(int)response.StatusCode}。");
        if(response.Content.Headers.ContentLength is long declared&&(declared<=0||declared>limit))throw new InvalidDataException("上游文件大小异常。");
        await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);using var output=new MemoryStream();var buffer=new byte[16384];
        while(true){int count=await input.ReadAsync(buffer.AsMemory(),token).ConfigureAwait(false);if(count==0)break;if(output.Length+count>limit)throw new InvalidDataException("上游文件超过大小限制。");output.Write(buffer,0,count);}
        if(output.Length==0||response.Content.Headers.ContentLength is long expected&&expected!=output.Length)throw new IOException("上游文件不完整。");
        return output.ToArray();
    }

    static AnimeFlowUpstreamItem[] ReadIndex(byte[] bytes){
        if(bytes.Length>IndexLimit)throw new InvalidDataException("AnimeFlow 索引超过大小限制。");
        using var doc=JsonDocument.Parse(new UTF8Encoding(false,true).GetString(bytes),new JsonDocumentOptions{MaxDepth=16,AllowDuplicateProperties=false});
        if(doc.RootElement.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("AnimeFlow 索引不是数组。");
        var rows=new List<AnimeFlowUpstreamItem>();
        foreach(var entry in doc.RootElement.EnumerateArray()){
            if(rows.Count>=MaxSources)throw new InvalidDataException("AnimeFlow 来源数超限。");
            string name=Field(entry,"name"),version=Field(entry,"version"),path=Field(entry,"path"),api=Field(entry,"api");
            if(name.Length is 0 or >96||name.Any(char.IsControl)||version.Length is 0 or >32||!RuleFile.IsMatch(path)||!DirectoryApi(api)||
                !entry.TryGetProperty("updateTime",out var stamp)||!TryStamp(stamp,out var update)||update<0)throw new InvalidDataException("AnimeFlow 索引字段无效。");
            rows.Add(new(name,version,path,update,api,""));
        }
        if(rows.Count==0||rows.Select(x=>x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=rows.Count||rows.Select(x=>x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=rows.Count)
            throw new InvalidDataException("AnimeFlow 索引为空或存在重复名称/路径。");
        return rows.ToArray();
    }
    static bool TryStamp(JsonElement stamp,out long value){
        value=0;
        if(stamp.ValueKind==JsonValueKind.Number)return stamp.TryGetInt64(out value);
        return stamp.ValueKind==JsonValueKind.String&&long.TryParse(stamp.GetString(),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out value);
    }
    static (string Name,string Version) ReadRule(byte[] bytes){
        using var doc=JsonDocument.Parse(new UTF8Encoding(false,true).GetString(bytes),new JsonDocumentOptions{MaxDepth=24,AllowDuplicateProperties=false});
        if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("AnimeFlow 规则必须为 JSON 对象。");
        string name=Field(doc.RootElement,"name"),version=Field(doc.RootElement,"version");
        if(name.Length==0||version.Length==0)throw new InvalidDataException("AnimeFlow 规则缺少名称或版本。");
        return(name,version);
    }
    static string Field(JsonElement row,string key)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString()!.Trim():"";
    static void RejectLink(string path){if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("AnimeFlow 缓存路径不能是链接。");}
    static AnimeFlowUpstreamPointer? ReadPointer(string root){
        try{string folder=Path.GetFullPath(root);string path=Path.Combine(folder,"latest.json");if(!File.Exists(path))return null;RejectLink(folder);RejectLink(path);if(new FileInfo(path).Length>4096)return null;
            var pointer=JsonSerializer.Deserialize<AnimeFlowUpstreamPointer>(File.ReadAllBytes(path),JsonOptions);
            return pointer!=null&&SnapshotKey.IsMatch(pointer.SnapshotId)?pointer:null;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException){return null;}
    }
    static AnimeFlowUpstreamSnapshot? ReadCurrentSnapshot(string root){
        var pointer=ReadPointer(root);if(pointer==null)return null;
        try{var rootPath=Path.GetFullPath(root);var snapshots=Path.Combine(rootPath,"snapshots");var snapshotDir=Path.Combine(snapshots,pointer.SnapshotId);var path=Path.Combine(snapshotDir,"snapshot.json");
            RejectLink(rootPath);RejectLink(snapshots);RejectLink(snapshotDir);RejectLink(path);
            var snapshot=ReadSnapshotFile(path);
            return snapshot?.SnapshotId==pointer.SnapshotId?snapshot:null;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException){return null;}
    }
    static AnimeFlowUpstreamSnapshot? ReadSnapshotFile(string path){
        var file=new FileInfo(path);if(!file.Exists||file.Length is <=0 or >128*1024)return null;
        return JsonSerializer.Deserialize<AnimeFlowUpstreamSnapshot>(File.ReadAllBytes(path),JsonOptions);
    }
}
