using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record CatalogSnapshot(SiteScan Main,SiteScan? Today,string Fingerprint);

public static class CatalogProbe {
    const int MaxCatalogBytes=4*1024*1024;
    static readonly HashSet<string> Legacy=new(StringComparer.OrdinalIgnoreCase){
        "01-B站投稿流水线","02-追番监控","03-素材去重","04-达芬奇渲染","重构交接","private-backup"
    };
    static bool Id(string? value)=>value is {Length:>0 and <=64}&&value.All(char.IsAsciiLetterOrDigit);
    public static string Folder(string directory){
        if(string.IsNullOrWhiteSpace(directory)||!Path.IsPathFullyQualified(directory)||directory[0] is '\\' or '/'||
           directory.AsSpan(2).Contains(':')||directory.Any(char.IsControl))
            throw new InvalidDataException("监测仅接受本机绝对目录，不允许网址、网络路径、设备或数据流。");
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var root=Path.GetPathRoot(full)!;
        if(full==root||new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("请选择本机磁盘上的独立快照目录，不能是盘符根目录。");
        var chain=new Stack<string>();
        for(string? p=full;p!=null;p=Path.GetDirectoryName(p)){
            var part=Path.GetFileName(p);
            if(Legacy.Contains(part)||part=="工具"&&string.Equals(Path.GetFileName(Path.GetDirectoryName(p)),"Snow Output",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("不能监测旧系统目录或私有迁移副本。");
            if(part.EndsWith(' ')||part.EndsWith('.')||Regex.IsMatch(part,@"~[0-9]+(?:\.|\z)"))
                throw new InvalidDataException("请使用完整、无别名的目录路径。");
            chain.Push(p);
        }
        // Walk from the volume root, before touching a child of a possible junction.
        foreach(var p in chain){
            var attr=File.GetAttributes(p);
            if((attr&FileAttributes.ReparsePoint)!=0||(attr&FileAttributes.Directory)==0)
                throw new InvalidDataException("监测目录不能包含链接或重解析点。");
        }
        return full;
    }
    static FileStream Index(string file){
        if((File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
            throw new InvalidDataException("catalog.json 必须为本机普通文件。");
        var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length is >0 and <=MaxCatalogBytes)return stream;
        stream.Dispose();
        throw new InvalidDataException("目录文件不能为空或超过 4 MiB。");
    }
    static bool Zoned(JsonElement root,string name)=>root.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String&&
        Regex.IsMatch(value.GetString()??"", @"(?:Z|[+-]\d{2}:\d{2})\z");
    static SiteScan Validate(byte[] bytes,string site,DateTimeOffset now){
        int offset=bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)?Encoding.UTF8.Preamble.Length:0;
        using var json=JsonDocument.Parse(bytes.AsMemory(offset),new JsonDocumentOptions{AllowDuplicateProperties=false});
        var root=json.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||!Zoned(root,"Captured"))
            throw new InvalidDataException("快照采集时间必须包含明确时区。");
        var scan=root.Deserialize<SiteScan>()??throw new InvalidDataException("目录为空。");
        if(scan.Site!=site||scan.Lane!="main")throw new InvalidDataException("站点身份不符，或目录不是主扫描快照。");
        if(scan.Captured<DateTimeOffset.UnixEpoch||scan.Captured>now||now-scan.Captured>TimeSpan.FromMinutes(45))
            throw new InvalidDataException("快照来自未来或已超过 45 分钟，请刷新目录。");
        if(scan.Days==null||scan.Days.Length>7||scan.Days.Any(x=>x is <1 or >7)||scan.Days.Distinct().Count()!=scan.Days.Length)
            throw new InvalidDataException("周表必须使用不重复的周一至周日编号 1–7。");
        if(scan.BlockReason is not (null or "login" or "verify" or "limited" or "denied")||
           scan.BlockReason!=null&&(scan.RetryAt==null||scan.RetryAt<=scan.Captured||!Zoned(root,"RetryAt")))
            throw new InvalidDataException("站点暂停原因或复核时间无效。");
        if(scan.Entries==null||scan.Entries.Length>10000||scan.Entries.Any(d=>d==null||!Id(d.Id)||d.Season is <1 or >9999||
            d.Weekday is <1 or >7||string.IsNullOrWhiteSpace(d.Title)||d.Title.Length>180||d.Title.Any(char.IsControl)||
            d.Region==null||d.Region.Length>40||d.Region.Any(char.IsControl)||
            d.Status is not (null or "" or "ok" or "failed" or "unchecked" or "skipped")))
            throw new InvalidDataException("目录条目身份、星期、条目数或元数据无效。");
        return scan;
    }
    public static CatalogSnapshot Read(string directory,string expectedSite,DateTimeOffset now,CancellationToken token=default)=>
        ReadScheduled(directory,expectedSite,now,token,false);
    internal static CatalogSnapshot ReadScheduled(string directory,string expectedSite,DateTimeOffset now,CancellationToken token,bool fastOnly){
        token.ThrowIfCancellationRequested();
        if(!Id(expectedSite))throw new InvalidDataException("请先指定 1–64 位字母数字站点 ID。");
        var folder=Folder(directory);
        var file=Path.Combine(folder,"catalog.json");
        try{
            using var guard=Index(file);
            var bytes=new byte[(int)guard.Length];guard.ReadExactly(bytes);
            var digest=SHA256.HashData(bytes);
            var index=Validate(bytes,expectedSite,now);
            token.ThrowIfCancellationRequested();
            // Fresh per probe: a repaired detail can change even if the index
            // time is unchanged. Both lanes share one 200-read cache and breaker.
            var reader=new LocalCatalog();
            var zone=TimeSpan.FromHours(8);
            fastOnly=fastOnly&&index.BlockReason==null&&index.Days.Length==7&&index.Entries.Length>0&&
                index.Captured.ToOffset(zone).Date==now.ToOffset(zone).Date;
            var weekday=((int)now.ToOffset(zone).DayOfWeek+6)%7+1;
            var expected=fastOnly?index.Entries.Where(x=>x.Weekday==weekday).ToArray():index.Entries;
            var main=reader.Load(folder,fastOnly,token);
            if(main.Site!=expectedSite||main.Captured!=index.Captured||main.Entries.Length!=expected.Length)
                throw new IOException("读目录时索引已变化，请重新核对。");
            for(int i=0;i<main.Entries.Length;i++){
                var declared=expected[i];var observed=main.Entries[i];
                if(observed.Status=="ok"&&declared.Status is "failed" or "unchecked" or "skipped")
                    main.Entries[i]=declared with{Episodes=[],Local=[],Rendered=[],Published=[],Review=[]};
            }
            // Only RecordScan may decide how to retain previous good details.
            // A fast-lane slice must never promote a partial or held main scan.
            SiteScan? today=null;
            if(!fastOnly&&main.BlockReason==null&&main.Days.Length==7&&main.Entries.Length>0&&
               main.Entries.All(x=>x.Status=="ok")&&main.Captured.ToOffset(zone).Date==now.ToOffset(zone).Date)
                today=reader.Load(folder,true,token);

            using var fingerprint=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            fingerprint.AppendData(digest);
            // Repeated identical index rows share the exact same cached detail.
            var seen=new HashSet<SiteDetail>(ReferenceEqualityComparer.Instance);
            foreach(var detail in main.Entries){
                token.ThrowIfCancellationRequested();
                if(!seen.Add(detail))continue;
                fingerprint.AppendData(JsonSerializer.SerializeToUtf8Bytes(detail));
                fingerprint.AppendData([0]);
            }
            token.ThrowIfCancellationRequested();
            using var confirm=Index(Path.Combine(Folder(folder),"catalog.json"));
            if(!SHA256.HashData(confirm).AsSpan().SequenceEqual(digest))
                throw new IOException("本轮目录文件已变化，不能混用前后快照。");
            token.ThrowIfCancellationRequested();
            return new(main,today,Convert.ToHexString(fingerprint.GetHashAndReset()));
        }catch(JsonException ex){throw new InvalidDataException("catalog.json 格式错误、字段重复或缺失。",ex);}
    }
}

