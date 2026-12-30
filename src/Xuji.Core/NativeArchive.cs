using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// View-only projection. A row without a video number still represents an account-visible
// resource. Unknown membership is never represented as an empty or missing collection.
public sealed record NativeArchiveItem(long? Aid,string Bvid,string ResourceId,string Title,
    int? State,string Status,string Reason,string Membership,bool PossibleGap,bool Uncertain){
    public string Label=>State.HasValue?$"{Status} ({State})":Status;
    public bool Matches(string filter,string text){
        bool pass=filter switch{
            "锁定"=>State==-4||Status.Contains("锁定")&&!Status.Contains("未锁定"),
            "退回"=>State==-2||Status.Contains("退回"),
            "审核中"=>State is -30 or -1||Status.Contains("审核中"),
            "处理中"=>State is -6 or -60,
            "仅自见"=>State==-50,
            "公开"=>State==0,
            "公开限流"=>State==0&&NativeReview.TrafficAffected(0,Reason),
            "疑似漏集"=>PossibleGap,
            "归属待核"=>Uncertain,
            "有原因"=>!string.IsNullOrWhiteSpace(Reason),
            _=>true
        };
        if(!pass||text.Length==0)return pass;
        bool Has(string value)=>value.Contains(text,StringComparison.OrdinalIgnoreCase);
        return Has(Title)||Has(Status)||Has(Reason)||Has(Bvid)||Has(ResourceId)||Has(Membership)||
            Aid is {} aid&&Has("av"+aid)||State is {} code&&Has(code.ToString());
    }
}

public sealed record NativeArchiveMember(int Position,long Aid,string Title,string Bvid,string Status){
    public string? MemberTitle {get;init;}
    public bool TitleMismatch=>MemberTitle!=null&&MemberTitle!=Title;
    public string TitleCheck=>MemberTitle==null?"展示名未知":TitleMismatch?"名称不一致":"名称一致";
    public string DisplayLabel=>TitleMismatch?"≠ "+MemberTitle:MemberTitle??"未核 · "+Title;
}
public sealed record NativeArchiveGroup(long Id,string Title,int? State,int? Count,bool Complete,NativeArchiveMember[] Members){
    public string Check=>Complete?"已核对":"待核";
    public string Size=>$"{Members.Length} / {Count?.ToString()??"?"}";
    public bool Matches(string text)=>text.Length==0||Id.ToString().Contains(text)||Check.Contains(text)||
        Title.Contains(text,StringComparison.OrdinalIgnoreCase)||Members.Any(m=>m.Aid.ToString().Contains(text)||
            m.Title.Contains(text,StringComparison.OrdinalIgnoreCase)||m.MemberTitle?.Contains(text,StringComparison.OrdinalIgnoreCase)==true||
            m.Bvid.Contains(text,StringComparison.OrdinalIgnoreCase));
}

public sealed record NativeArchive(NativeArchiveItem[] Videos,NativeArchiveGroup[] Groups){
    static string Status(int code,string reason)=>code switch{
        0 when NativeReview.TrafficAffected(code,reason)=>"公开限流",
        0=>"公开",-4=>"锁定",-2=>"退回",-30 or -1=>"审核中",-60=>"转码中",-6=>"处理中",-50=>"仅自见",_=>"状态待核"
    };
    public static NativeArchive Open(CreatorOpenVideo[] data)=>new(data.Select(v=>new NativeArchiveItem(
        v.Aid,v.Bvid,v.ResourceId,v.Title,v.State,v.Status,v.Reason,"未同步合集",false,false)).ToArray(),[]);
    public static NativeArchive List(DirectoryVideo[] data)=>new(data.Select(v=>new NativeArchiveItem(
        v.Aid,v.Bvid,"",v.Title,v.State,Status(v.State,v.Reason),v.Reason,"未同步合集",false,false)).ToArray(),[]);

    static readonly Regex Noise=new(@"周[一二三四五六日天]更新|全\s*\d+\s*[集话話]|【[^】]*字幕\s*】|[\s【】《》『』「」\[\]]",RegexOptions.NonBacktracking);
    static readonly Regex Episode=new(@"第\s*[0-9]+\s*[集话話]",RegexOptions.NonBacktracking);
    static string Key(string name)=>Noise.Replace(name.Normalize(NormalizationForm.FormKC),"");

    public static NativeArchive Directory(CreatorDirectory data){
        var lookup=data.Videos.ToDictionary(v=>v.Aid);
        var owners=data.Seasons.SelectMany(s=>s.Members.Select(a=> (Aid:a,Group:s))).ToLookup(x=>x.Aid,x=>x.Group);
        var titles=data.Seasons.ToLookup(s=>Key(s.Title),StringComparer.OrdinalIgnoreCase);
        var groups=data.Seasons.Select(s=>{
            bool complete=s.Complete&&s.Count==s.Members.Length;
            var members=s.Members.Select((a,i)=>{
                var v=lookup.GetValueOrDefault(a);
                complete&=v!=null&&owners[a].Count()==1;
                return new NativeArchiveMember(i+1,a,v?.Title??"稿件目录未返回",v?.Bvid??"",v==null?"待核":Status(v.State,v.Reason)){
                    MemberTitle=NativeMemberTitles.Read(data,s,v)};
            }).ToArray();
            return new NativeArchiveGroup(s.Id,s.Title,s.State,s.Count,complete,members);
        }).ToArray();
        bool reliable=groups.Length>0&&groups.All(g=>g.Complete);
        var byId=groups.ToDictionary(g=>g.Id);
        var rows=data.Videos.Select(v=>{
            var matches=owners[v.Aid];
            NativeArchiveItem Row(string label,bool gap=false,bool review=false)=>new(
                v.Aid,v.Bvid,"",v.Title,v.State,Status(v.State,v.Reason),v.Reason,label,gap,review);
            if(matches.Count()>1)return Row("成员重复或多重归属",review:true);
            if(matches.FirstOrDefault() is {} group){
                var known=byId[group.Id].Complete;
                return Row($"{group.Title} · {group.Id}"+(known?"":"（待核）"),review:!known);
            }
            if(!reliable)return Row("合集证据不足",review:true);
            var normalized=Key(v.Title);
            if(v.State==0&&Episode.Matches(normalized).Count==1){
                var key=Episode.Replace(normalized,"");
                var candidates=titles[key];
                if(key!=""&&candidates.Count()==1){
                    var owner=candidates.Single();
                    return Row($"疑似漏集 · {owner.Title} · {owner.Id}",gap:true);
                }
            }
            return Row("未见入集");
        }).ToArray();
        return new(rows,groups);
    }
}

// Only files written by CreatorDirectoryView's report writer in this user's local
// report folder. History is deliberately projected to view rows, never to a live queue.
public sealed record NativeArchiveHistory(long Uid,DateTimeOffset Captured,NativeArchive View){
    sealed record Envelope(long Uid,CreatorDirectory Snapshot);
    // Diagnostic only. A missing AID is never proof of deletion or authority to repost.
    internal static string? Changes(CreatorDirectory old,CreatorDirectory data){
        if(old.Captured>data.Captured)return null;
        static Dictionary<long,DirectoryVideo>? Index(DirectoryVideo[] rows){
            var map=new Dictionary<long,DirectoryVideo>();
            foreach(var v in rows)if(v==null||v.Aid<=0||!map.TryAdd(v.Aid,v))return null;
            return map;
        }
        if(Index(old.Videos) is not {} before||Index(data.Videos) is not {} after)return null;
        var missing=before.Keys.Except(after.Keys).ToArray();
        int added=after.Count-before.Count+missing.Length;
        int changed=after.Values.Count(v=>before.TryGetValue(v.Aid,out var prior)&&v!=prior);
        string collections="";
        if(NativeRepairPlan.StructurallyComplete(old)&&NativeRepairPlan.StructurallyComplete(data)){
            var now=data.Seasons.ToDictionary(g=>g.Id);
            int absent=0,outside=0,joined=0;
            foreach(var group in old.Seasons){
                if(!now.TryGetValue(group.Id,out var next)){absent++;continue;}
                outside+=group.Members.Except(next.Members).Count();
                joined+=next.Members.Except(group.Members).Count();
            }
            int created=now.Count-old.Seasons.Length+absent;
            if(absent>0)collections+=$" · 本轮未见合集 {absent}，待核对";
            if(created>0)collections+=$" · 新见合集 {created}";
            if(outside>0)collections+=$" · 原合集内未见 {outside} 条";
            if(joined>0)collections+=$" · 新入集 {joined} 条";
        }
        if(added+changed+missing.Length==0&&collections.Length==0)return null;
        int newlyLocked=after.Values.Count(v=>v.State==-4&&before.TryGetValue(v.Aid,out var prior)&&prior.State==0&&prior.Bvid==v.Bvid);
        if(newlyLocked>0)collections+=$" · 公开转锁定 {newlyLocked}";
        int locked=missing.Count(a=>before[a].State==-4);
        return $"稿件 {before.Count} → {after.Count} · 新见 {added} · 信息变化 {changed} · 本轮未见 {missing.Length}（原锁定 {locked}）"+collections+
            (missing.Length==0?"":" · 尚未判定删除 · AID "+string.Join("、",missing.Take(8))+(missing.Length>8?" 等":""));
    }
    internal static async Task<bool> SaveChangedAsync(string root,long uid,CreatorDirectory data,CancellationToken ct,Action<string>? observe=null){
        ct.ThrowIfCancellationRequested();
        string? changes=null;
        MediaEngine.RejectLinks(root);
        System.IO.Directory.CreateDirectory(root);
        var folder=ShelfFiles.Folder(root);
        var previous=System.IO.Directory.EnumerateFiles(folder,$"{uid}-*.json")
            .Where(path=>Name(Path.GetFileName(path),out var id)&&id==uid)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        if(previous!=null){
            try{
                using var input=File.OpenRead(ShelfFiles.Manifest(folder,Path.GetFileName(previous)));
                if(input.Length is >0 and <=16777216&&
                    await JsonSerializer.DeserializeAsync<Envelope>(input,cancellationToken:ct).ConfigureAwait(false)
                        is {Snapshot:{Videos:not null,Seasons:not null} old} prior&&prior.Uid==uid&&
                    old.Captured<=data.Captured){
                    if(old.Pages==data.Pages&&old.Videos.SequenceEqual(data.Videos)&&
                    old.Seasons.Length==data.Seasons.Length&&old.Seasons.Zip(data.Seasons).All(pair=>
                        pair.First?.Members is {} members&&members.SequenceEqual(pair.Second.Members)&&
                        (pair.First with{Members=pair.Second.Members})==pair.Second))
                    return false;
                    if(observe!=null)changes=Changes(old,data);
                }
            }catch(Exception e)when(e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException){}
        }
        var file=Path.Combine(folder,$"{uid}-{Guid.NewGuid():N}.json");
        var temp=file+".tmp";
        try{
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                await JsonSerializer.SerializeAsync(output,new Envelope(uid,data),cancellationToken:ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(temp,file);
        }finally{if(File.Exists(temp))File.Delete(temp);}
        if(changes!=null)observe?.Invoke(changes);
        return true;
    }
    static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xuji","CreatorReports");
    static bool Name(string name,out long uid){
        uid=0;
        var sep=name.IndexOf('-');
        return sep>0&&ArchiveCapture.Id(name[..sep])&&long.TryParse(name[..sep],out uid)&&
            name.Length==sep+38&&name.EndsWith(".json",StringComparison.Ordinal)&&Guid.TryParseExact(name.AsSpan(sep+1,32),"N",out _);
    }
    public static string[] Reports(){
        if(!System.IO.Directory.Exists(Root))return [];
        var folder=ShelfFiles.Folder(Root);
        return System.IO.Directory.EnumerateFiles(folder,"*.json")
            .Select(path=>Path.GetFileName(path)).Where(name=>Name(name,out _)&&
                (File.GetAttributes(Path.Combine(folder,name))&(FileAttributes.ReparsePoint|FileAttributes.Offline))==0)
            .OrderByDescending(name=>File.GetLastWriteTimeUtc(Path.Combine(folder,name))).ToArray();
    }
    public static NativeArchiveHistory Load(string name){
        if(!Name(name,out var uid))throw new InvalidDataException("不是本机目录报告。");
        using var input=File.OpenRead(ShelfFiles.Manifest(Root,name));
        return Read(input,uid);
    }
    internal static NativeArchiveHistory Read(Stream input,long expected){
        if(input.Length is <2 or >64*1024*1024)throw new InvalidDataException("报告为空或超过 64 MiB。");
        var options=new JsonSerializerOptions{AllowDuplicateProperties=false,MaxDepth=10,
            RespectRequiredConstructorParameters=true,RespectNullableAnnotations=true,
            UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
        var report=JsonSerializer.Deserialize<Envelope>(input,options);
        static bool Invalid(string value)=>string.IsNullOrWhiteSpace(value)||value.Length>1024||value.Any(char.IsControl);
        static bool BadId(long id)=>id is <=0 or >9007199254740991;
        if(report==null||report.Uid!=expected||BadId(expected)||report.Snapshot is not {} data||
           data.Captured<DateTimeOffset.UnixEpoch||data.Captured>DateTimeOffset.UtcNow||
           data.Videos.Length>10000||data.Seasons.Length>2000||data.Pages!=Math.Max(1,(data.Videos.Length+49)/50))
            throw new InvalidDataException("报告账号、时间或页数异常。");
        var videoIds=new HashSet<long>();
        var bvids=new HashSet<string>();
        foreach(var v in data.Videos)
            if(v==null||BadId(v.Aid)||!videoIds.Add(v.Aid)||Invalid(v.Title)||v.Bvid.Length!=12||
                !v.Bvid.StartsWith("BV",StringComparison.Ordinal)||!v.Bvid.All(char.IsAsciiLetterOrDigit)||
                !bvids.Add(v.Bvid)||v.Reason.Length>4096)
                throw new InvalidDataException("报告稿件身份重复或字段异常。");
        var seasons=new HashSet<long>();
        int members=0;
        foreach(var group in data.Seasons)
            if(group==null||BadId(group.Id)||!seasons.Add(group.Id)||Invalid(group.Title)||
               group.Count is <0 or >ArchiveCapture.MaxRows||group.Complete&&group.Count!=group.Members.Length||
               (members+=group.Members.Length)>ArchiveCapture.MaxRows||group.Members.Any(BadId))
                throw new InvalidDataException("报告合集字段异常或成员数不符。");
        return new(expected,data.Captured,NativeArchive.Directory(data));
    }
}
