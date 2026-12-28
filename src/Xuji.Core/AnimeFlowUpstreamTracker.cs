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
public static partial class AnimeFlowUpstreamTracker {
    // API 3 is a valid catalogue entry. Registration never implies that a rule
    // has an executable adapter, and never grants download permission.
    internal static bool DirectoryApi(string value)=>value is "1" or "2" or "3";
    internal static readonly Lazy<AnimeFlowUpstreamSnapshot> BundledSnapshot=new(()=>{
        using var stream=typeof(AnimeFlowUpstreamTracker).Assembly.GetManifestResourceStream("Xuji.BuiltinFlowDirectory.json")!;
        return JsonSerializer.Deserialize<AnimeFlowUpstreamSnapshot>(stream)!;
    });
    public static AnimeFlowUpstreamItem[] BundledSources()=>BundledSnapshot.Value.Sources.ToArray();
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
    const string Origin="https://raw.githubusercontent.com/openAnimeFlow/animeFlow-assets/refs/heads/main/plugins/";
    const string IndexUrl=Origin+"index.json";
    const int IndexLimit=256*1024,RuleLimit=1024*1024,MaxSources=64,TotalLimit=8*1024*1024;
    static readonly JsonSerializerOptions JsonOptions=new(){PropertyNameCaseInsensitive=true,MaxDepth=24};
    static readonly Regex RuleFile=new(@"\A[a-zA-Z0-9_-]{1,80}\.json\z",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly Regex SnapshotKey=new(@"\A[0-9A-F]{64}\z",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static bool SafeFile(string? path)=>path!=null&&RuleFile.IsMatch(path)&&
        !Regex.IsMatch(path,@"\A(?:index|snapshot|CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\.json\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    public static bool NeedsCheck(string root,DateTimeOffset now,TimeSpan? interval=null){
        var pointer=ReadPointer(root);
        return pointer==null||pointer.CheckedAt>now||now-pointer.CheckedAt>=(interval??TimeSpan.FromHours(12));
    }
    internal static bool Published(string root,string snapshot,DateTimeOffset? checkedAt)=>
        ReadPointer(root) is {} pointer&&pointer.SnapshotId==snapshot&&pointer.CheckedAt==checkedAt;

    /// <summary>Reads the last complete, locally cached directory without contacting the upstream.</summary>
    public static AnimeFlowUpstreamItem[] ReadLatestSources(string root)=>ReadVerified(root,null,out _,out _);
    internal static AnimeFlowUpstreamItem[] ReadVerified(string root,Action<AnimeFlowUpstreamItem,byte[]>? verified,
        out string snapshotId,out DateTimeOffset checkedAt){
        snapshotId="";checkedAt=default;
        var pointer=ReadPointer(root);
        var snapshot=ReadCurrentSnapshot(root);
        if(snapshot==null||pointer==null||snapshot.SnapshotId!=pointer.SnapshotId)return [];
        snapshotId=snapshot.SnapshotId;checkedAt=pointer.CheckedAt;
        if(snapshot.Sources is null||snapshot.Sources.Length is 0 or > MaxSources||snapshot.Sources.Any(x=>x is null))
            throw new InvalidDataException("AnimeFlow 本地目录数量异常。");
        var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(snapshot.Sources,JsonOptions)));
        if(!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(digest),Encoding.ASCII.GetBytes(snapshot.SnapshotId)))
            throw new InvalidDataException("AnimeFlow 本地目录快照摘要不匹配。");
        string folder=Path.GetFullPath(root);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach(var item in snapshot.Sources){
            if(string.IsNullOrWhiteSpace(item.Name)||item.Name.Length>96||item.Name.Any(char.IsControl)||!DirectoryApi(item.Api)||
               string.IsNullOrWhiteSpace(item.Version)||item.Version.Length>32||item.Version.Any(char.IsControl)||item.UpdateTime<0||
               !SafeFile(item.Path)||item.Sha256==null||!SnapshotKey.IsMatch(item.Sha256)||!names.Add(item.Name)||!paths.Add(item.Path))
                throw new InvalidDataException("AnimeFlow 本地目录条目无效。");
            var path=Path.Combine(folder,"snapshots",snapshot.SnapshotId,item.Path);
            RejectLink(path);
            var info=new FileInfo(path);
            if(!info.Exists||info.Length is <=0 or >RuleLimit||(total+=info.Length)>TotalLimit)throw new InvalidDataException($"AnimeFlow 本地规则文件缺失或超限：{item.Name}");
            var bytes=File.ReadAllBytes(path);
            var actual=Convert.ToHexString(SHA256.HashData(bytes));
            if(!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual),Encoding.ASCII.GetBytes(item.Sha256)))
                throw new InvalidDataException($"AnimeFlow 本地规则摘要不匹配：{item.Name}");
            verified?.Invoke(item,bytes);
        }
        return snapshot.Sources.ToArray();
    }

    public static Task<AnimeFlowUpstreamCheck> SyncAsync(string root,CancellationToken token=default){
        var handler=new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false,Credentials=null,ConnectTimeout=TimeSpan.FromSeconds(8),AutomaticDecompression=DecompressionMethods.All,MaxResponseHeadersLength=16};
        return SyncAsync(root,handler,token);
    }

    internal static async Task<AnimeFlowUpstreamCheck> SyncAsync(string root,HttpMessageHandler handler,CancellationToken token=default,bool reuseUnchanged=false,
        bool disposeHandler=true){
        string folder=Path.GetFullPath(root);Directory.CreateDirectory(folder);RejectLink(folder);
        using var client=new HttpClient(handler,disposeHandler){Timeout=TimeSpan.FromSeconds(25)};
        var indexBytes=await Fetch(client,new Uri(IndexUrl),IndexLimit,token).ConfigureAwait(false);
        var rows=ReadIndex(indexBytes);
        var rules=new (AnimeFlowUpstreamItem Item,byte[] Bytes)[rows.Length];
        var cached=new Dictionary<string,(AnimeFlowUpstreamItem Item,byte[] Bytes)>(StringComparer.Ordinal);
        if(reuseUnchanged){
            ReadVerified(folder,(item,bytes)=>cached[item.Path]=(item,bytes),out _,out _);
            // On a fresh installation the bundled catalogue is the baseline.
            // Check the live index every time. Reuse a resource only for an
            // identical path, version, name, API and update timestamp.
            foreach(var item in BundledSources()){
                if(cached.ContainsKey(item.Path)||!rows.Contains(item with{Sha256=""}))continue;
                using var source=typeof(AnimeFlowUpstreamTracker).Assembly.GetManifestResourceStream("Xuji.Flow."+item.Path);
                if(source==null||source.Length is <=0 or >RuleLimit)continue;
                byte[] bytes=new byte[(int)source.Length];
                source.ReadExactly(bytes);
                cached[item.Path]=(item,bytes);
            }
        }
        long total=0;
        await Parallel.ForEachAsync(Enumerable.Range(0,rows.Length),new ParallelOptions{MaxDegreeOfParallelism=3,CancellationToken=token},async(i,ct)=>{
            var row=rows[i];
            ct.ThrowIfCancellationRequested();
            var uri=new Uri(Origin+row.Path,UriKind.Absolute);
            bool reuse=cached.TryGetValue(row.Path,out var priorRule)&&(priorRule.Item with{Sha256=""})==row;
            var bytes=reuse?priorRule.Bytes:await Fetch(client,uri,RuleLimit,ct).ConfigureAwait(false);
            if(Interlocked.Add(ref total,bytes.Length)>TotalLimit)throw new InvalidDataException("上游规则总大小超过限制。");
            var (name,version)=ReadRule(bytes);
            if(!name.Equals(row.Name,StringComparison.Ordinal)||!version.Equals(row.Version,StringComparison.Ordinal))
                throw new InvalidDataException($"上游目录与规则不一致：{row.Name}");
            var item=row with{Sha256=Convert.ToHexString(SHA256.HashData(bytes))};
            if(reuse&&item!=priorRule.Item)throw new InvalidDataException("内置或已缓存的 AnimeFlow 规则与登记摘要不一致。");
            rules[i]=(item,bytes);
        }).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var sources=rules.Select(x=>x.Item).ToArray();
        string snapshotId=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(sources,JsonOptions)));
        var prior=ReadCurrentSnapshot(folder);
        bool first=prior==null;
        var before=new Dictionary<string,string>(StringComparer.Ordinal);
        if(prior?.Sources is {Length:>0 and <=MaxSources} entries)
            foreach(var entry in entries)if(entry?.Name!=null)before[entry.Name]=entry.Sha256;
        var changed=sources.Where(x=>!before.TryGetValue(x.Name,out var digest)||digest!=x.Sha256).Select(x=>x.Name).ToArray();
        var now=DateTimeOffset.UtcNow;
        string snapshots=Path.Combine(folder,"snapshots");Directory.CreateDirectory(snapshots);RejectLink(snapshots);
        string destination=Path.Combine(snapshots,snapshotId);
        if(Directory.Exists(destination)){
            RejectLink(destination);
            var existing=Path.Combine(destination,"snapshot.json");RejectLink(existing);
            if(new FileInfo(existing).Length>128*1024||ReadSnapshotFile(existing) is not {Sources:not null} old||
               old.SnapshotId!=snapshotId||!old.Sources.SequenceEqual(sources))
                throw new IOException("已有 AnimeFlow 快照与本次校验结果不符；保留现场并停止发布。");
            foreach(var item in sources){
                var path=Path.Combine(destination,item.Path);RejectLink(path);
                if(new FileInfo(path).Length is <=0 or >RuleLimit||Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))!=item.Sha256)
                    throw new IOException("已有 AnimeFlow 快照中的规则未通过完整性校验。");
            }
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
        bool blob=uri.AbsoluteUri.StartsWith(BlobRoot,StringComparison.Ordinal)&&BlobId.IsMatch(uri.AbsoluteUri[BlobRoot.Length..]);
        if(uri.Scheme!=Uri.UriSchemeHttps||!uri.IsDefaultPort||uri.UserInfo.Length!=0||uri.Fragment.Length!=0||
            uri.Host!="raw.githubusercontent.com"&&uri.AbsoluteUri!=ApplicationIndex&&!blob)
            throw new InvalidDataException("上游地址不在固定 HTTPS 主机内。");
        using var request=new HttpRequestMessage(HttpMethod.Get,uri);request.Headers.UserAgent.ParseAdd("Xuji-AnimeFlow-Upstream/1.0");
        request.Headers.Accept.ParseAdd(blob?"application/vnd.github.raw+json":"application/json");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        if(response.RequestMessage?.RequestUri!=uri||(int)response.StatusCode is >=300 and <400)throw new InvalidDataException("上游重定向已阻止。");
        if(response.StatusCode!=HttpStatusCode.OK||response.Headers.RetryAfter!=null){
            var retry=response.Headers.RetryAfter;
            throw new AnimeFlowRequestException(response.StatusCode,retry?.Date??(retry?.Delta is {} delta?DateTimeOffset.UtcNow+delta:null));
        }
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
            if(name.Length is 0 or >96||name.Any(char.IsControl)||version.Length is 0 or >32||version.Any(char.IsControl)||!SafeFile(path)||!DirectoryApi(api)||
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

internal sealed class AnimeFlowRequestException(HttpStatusCode code,DateTimeOffset? retryAt)
    :HttpRequestException($"上游返回 HTTP {(int)code}。",null,code){
    public DateTimeOffset? RetryAt{get;}=retryAt;
}
