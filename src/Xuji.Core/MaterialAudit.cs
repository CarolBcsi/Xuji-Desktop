using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

public sealed record MaterialLine(int Season,int Episode,string Kind,string Origin,string Path,long? Bytes,
    string Digest,string Status,string Advice,bool Added,bool Manual);
public sealed record MaterialAudit(string Show,bool Tracking,bool Download,bool Upload,MaterialLine[] Lines,string Advice);

public sealed partial class Store {
    public void PauseMaterials(string show,ShowRow? expected=null)=>Atomic(()=>{
        if(expected!=null&&Shows().SingleOrDefault(x=>x.Id==show)!=expected)
            throw new InvalidOperationException("身份或权限已变化，未关闭。");
        using var change=Cmd("""
            UPDATE shows SET tracking=0,download=0,upload=0
            WHERE id=$0 AND (tracking<>0 OR download<>0 OR upload<>0)
            """,show);
        if(change.ExecuteNonQuery()==1){RevokeMirrors(show);Event("MATERIAL_PAUSED",show);return true;}
        using var exists=Cmd("SELECT 1 FROM shows WHERE id=$0",show);
        if(exists.ExecuteScalar()==null)throw new InvalidOperationException("找不到番剧。");
        return false;
    });

    sealed record MaterialProof(int Season,int Episode,string Kind,string Origin,string Path,string Digest,
        long? Bytes,bool Created,bool Unclear,string Absent);
    static bool LocalMaterial(string path){
        if(!Path.IsPathFullyQualified(path)||path.StartsWith('\\')||path.StartsWith('/')||path.AsSpan(2).Contains(':')||
           path.Any(char.IsControl)||Path.GetFullPath(path)!=path||
           new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable))return false;
        MediaEngine.RejectLinks(path);
        return true;
    }
    static bool MaterialError(Exception e)=>e is IOException or UnauthorizedAccessException or InvalidDataException
        or ArgumentException or NotSupportedException or InvalidOperationException or FormatException or OverflowException;

    // Optional business tables are read only if they exist. Do not call queue initializers
    // or hold a SQLite transaction during long-running media hashing.
    public async Task<MaterialAudit> AuditMaterials(string show,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        var home=Path.GetDirectoryName(Path.GetFullPath(db.DataSource))!;
        var lines=new List<MaterialLine>();
        var proofs=new List<MaterialProof>();
        void Note(int s,int ep,string kind,string origin,string state,string advice,bool manual=true)=>
            lines.Add(new(s,ep,kind,origin,"",null,"",state,advice,false,manual));
        void FileProof(int s,int ep,string kind,string origin,string path,string digest="",long? bytes=null,
            bool created=false,bool unclear=false,string absent="文件缺失")=>
            proofs.Add(new(s,ep,kind,origin,path,digest,bytes,created,unclear,absent));
        void Fragments(int s,int ep,string origin,string folder,string pattern){
            try{
                if(!LocalMaterial(folder))throw new InvalidDataException();
                if(!Directory.Exists(folder))return;
                foreach(var file in Directory.EnumerateFiles(folder,pattern,SearchOption.TopDirectoryOnly)){
                    token.ThrowIfCancellationRequested();
                    FileProof(s,ep,"分片",origin,file,unclear:true);
                }
            }catch(Exception e)when(MaterialError(e)){
                Note(s,ep,"分片",origin,"目录待核","无法安全读取分片目录，保留现场。");
            }
        }
        ShowRow selected;
        Exec("SAVEPOINT material_audit");
        try{
            selected=Shows().SingleOrDefault(x=>x.Id==show)??throw new InvalidOperationException("找不到番剧。");
            var tables=new HashSet<string>();
            using(var cmd=Cmd("SELECT name FROM sqlite_master WHERE type='table'"))
            using(var r=cmd.ExecuteReader())while(r.Read())tables.Add(r.GetString(0));
            void Read(string table,string sql,Action<SqliteDataReader> visit){
                if(!tables.Contains(table))return;
                try{
                    using var cmd=Cmd(sql,show);
                    using var r=cmd.ExecuteReader();
                    while(r.Read()){
                        token.ThrowIfCancellationRequested();
                        try{visit(r);}
                        catch(Exception ex)when(MaterialError(ex)||ex is InvalidCastException){
                            Note(0,0,"待核","本机记录","证据异常","记录字段不完整，保留文件并核实来源。");
                        }
                    }
                }catch(SqliteException){Note(0,0,"待核","本机记录","证据不可读","请核对数据库结构，暂不恢复处理。");}
            }
            var feeds=new List<(int S,int E,string Site,string Url)>();
            Read("feed_observation","SELECT season,episode,source,mp4 FROM feed_observation WHERE show_id=$0",
                r=>feeds.Add((r.GetInt32(0),r.GetInt32(1),r.GetString(2),r.GetString(3))));
            var feedPaths=new Dictionary<(int,int),string>();
            foreach(var group in feeds.GroupBy(x=>(x.S,x.E))){
                token.ThrowIfCancellationRequested();
                var (s,ep)=group.Key;
                var valid=group.Where(x=>FeedMonitor.IsDirectMp4(x.Url)).ToArray();
                var key=FeedKey(new{Show=show,Season=s,Episode=ep})[..32];
                FeedFiles files;
                try{files=LocateFeed(key,show,s,ep);}
                catch(Exception ex)when(MaterialError(ex)||ex is SqliteException or InvalidCastException){
                    Note(s,ep,"待核","订阅","下载目录登记异常","核对原片目录和下载凭据。");
                    continue;
                }
                var folder=files.Cache;
                var source=files.Final;
                feedPaths[group.Key]=source;
                var site=valid.Length==1&&ArchiveCapture.Site(valid[0].Site)?valid[0].Site:"来源待核";
                string origin="订阅 · "+site;
                string digest="",attachment="";long? bytes=null;
                if(tables.Contains("feed_receipt")){
                    try{
                        using var cmd=Cmd("SELECT request_key,digest,bytes FROM feed_receipt WHERE episode_key=$0",key);
                        using var row=cmd.ExecuteReader();
                        if(row.Read()){attachment=row.GetString(0);digest=row.GetString(1);bytes=row.GetInt64(2);}
                    }catch(Exception ex)when(MaterialError(ex)||ex is SqliteException or InvalidCastException){
                        Note(s,ep,"待核",origin,"下载凭据异常","不能凭文件名认定下载成功。");
                    }
                }
                bool verified=valid.Length==1&&site!="来源待核"&&bytes>0&&s>0&&ep>0&&
                    attachment==AttachmentKey(new(show,s,ep,new Uri(valid[0].Url),true,0));
                FileProof(s,ep,verified?"新下载":"待核",origin,source,digest,bytes,verified,!verified,
                    bytes==null?"仅观察":"文件缺失");
                Fragments(s,ep,origin,folder,"*.part");
            }
            var inbox=new Dictionary<long,(int S,int E,string Site,string Source,string Tail,string Hash)>();
            Read("local_inbox","""
                SELECT id,season,episode,site,folder,tail,tail_hash,state,intake_id,generation
                FROM local_inbox WHERE show_id=$0 ORDER BY id
                """,r=>{
                int s=r.GetInt32(1),ep=r.GetInt32(2);
                string origin="批量收件 #"+r.GetInt64(0),state=r.GetString(7);
                if(state is "等待" or "复检"&&r.GetInt64(9)!=Control().Generation)state="已失效";
                long intake=r.GetInt64(8);
                bool linked=state=="已交接"&&intake>0;
                Note(s,ep,"收件",origin,linked?"已交接":state is "等待" or "复检" or "已失效" or "已关闭" or "已取消"?state:"待核实",
                    linked?"沿用交接记录，勿重复接收。":"复核原收件安排，不自动重开。",!linked);
                if(!ArchiveCapture.Site(show))throw new InvalidDataException();
                string name=InboxItem.NameFor(new("",show,s,ep,"",default)),source=Path.Combine(r.GetString(4),name);
                if(linked&&inbox.TryAdd(intake,(s,ep,r.GetString(3),source,r.GetString(5),r.GetString(6))))return;
                FileProof(s,ep,"原有素材",origin,source,unclear:true,absent:"尚未到件");
                FileProof(s,ep,"尾段",origin,r.GetString(5),r.GetString(6));
            });
            var jobs=new Dictionary<long,RenderJob>();
            Read("render_jobs","SELECT * FROM render_jobs WHERE show_id=$0 ORDER BY id",r=>{
                long id=r.GetInt64(0);
                jobs.Add(id,new(id,show,r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetString(6),
                    r.GetString(7),r.GetString(8),r.GetString(9),r.GetInt64(10),r.GetString(11),r.GetString(12)));
            });
            var bindings=new Dictionary<long,(int S,int E,string Hash)>();
            Read("sample_delivery","SELECT render_id,season,episode,digest FROM sample_delivery WHERE show_id=$0",
                r=>bindings.Add(r.GetInt64(0),(r.GetInt32(1),r.GetInt32(2),r.GetString(3))));
            var links=new Dictionary<long,(long Id,string Site,string Source,int S,int E,bool Valid)>();
            Read("local_intake","""
                SELECT id,site,season,episode,source,tail,local_file,output,encoder,digest,tail_hash,size,state,render_id
                FROM local_intake WHERE show_id=$0 ORDER BY id
                """,r=>{
                long id=r.GetInt64(0),size=r.GetInt64(11),render=r.GetInt64(13);
                int s=r.GetInt32(2),ep=r.GetInt32(3);
                string site=r.GetString(1),source=r.GetString(4),tail=r.GetString(5),local=r.GetString(6),output=r.GetString(7),
                    hash=r.GetString(9),tailHash=r.GetString(10),state=r.GetString(12);
                bool bulk=inbox.Remove(id,out var item);
                bool fromFeed=feedPaths.TryGetValue((s,ep),out var path)&&path==source;
                string origin=(bulk?"批量收件":fromFeed?"订阅交接":"手动接收")+" #"+id;
                bool valid=s>0&&ep>0&&size>0&&(!bulk||item==(s,ep,site,source,tail,tailHash));
                bool ready=state=="ready";
                if(!fromFeed)FileProof(s,ep,"原有素材",origin,source,hash,size,unclear:!valid);
                else if(!proofs.Any(x=>x.Path==source&&x.Digest==hash&&x.Bytes==size&&x.Created))
                    Note(s,ep,"待核",origin,"交接证据不符","核对下载凭据与接收记录。");
                FileProof(s,ep,"尾段",origin,tail,tailHash);
                var root=IntakeRoot(id,show,s,ep,local,output);
                bool linked=valid&&root!=null&&ready&&jobs.TryGetValue(render,out var j)&&j.Source==local&&j.Tail==tail&&
                    j.Output==output&&j.Ffmpeg==r.GetString(8)&&j.SourceHash==hash&&j.TailHash==tailHash;
                if(render>0)links.Add(render,(id,site,source,s,ep,linked));
                Note(s,ep,"接收",origin,linked?"已接收":state switch{
                    "queued"=>"等待接收","copying"=>"复制中","retry"=>"等待重试",_=>"接收待核"},
                    linked?"沿用已登记接收，不重复安排。":"复核接收任务、权限和断点。",!linked);
                if(root==null){Note(s,ep,"待核",origin,"受管路径异常","无法确认目录归属，未打开副本。");return;}
                if(local!=source){
                    FileProof(s,ep,"受管副本",origin,local,hash,size,linked,!linked,ready?"文件缺失":"尚未完成");
                    Fragments(s,ep,origin,Path.Combine(root,"input"),"source.mp4.part");
                }
                Fragments(s,ep,"渲染临时件",Path.Combine(root,"render"),".xuji-render-*.mp4");
            });
            foreach(var info in inbox.Values){
                FileProof(info.S,info.E,"原有素材","批量交接异常",info.Source,unclear:true);
                FileProof(info.S,info.E,"尾段","批量交接异常",info.Tail,info.Hash);
            }
            foreach(var job in jobs.Values){
                token.ThrowIfCancellationRequested();
                bool hasLink=links.TryGetValue(job.Id,out var link),bound=bindings.TryGetValue(job.Id,out var binding);
                int season=hasLink?link.S:binding.S,episode=hasLink?link.E:binding.E;
                string origin="渲染 #"+job.Id;
                if(!hasLink){
                    FileProof(season,episode,"原有素材",origin,job.Source,job.SourceHash);
                    FileProof(season,episode,"尾段",origin,job.Tail,job.TailHash);
                }
                string digest="";
                bool valid=season>0&&episode>0&&(!hasLink||link.Valid);
                if(job.State=="completed"){
                    try{
                        if(!LocalMaterial(job.Output))throw new InvalidDataException();
                        digest=EvidenceFor(job).OutputHash;
                        if(bound){
                            valid&=binding==(season,episode,digest);
                            if(tables.Contains("sample_delivery_proof")){
                                using var proof=Cmd("SELECT fingerprint FROM sample_delivery_proof WHERE render_id=$0",job.Id);
                                if(proof.ExecuteScalar() is string stored){
                                    var data=JsonSerializer.SerializeToUtf8Bytes(new{job.Id,job.Show,job.Source,job.Tail,job.Output,
                                        job.SourceHash,job.TailHash,season,episode,digest,Intake=hasLink?(long?)link.Id:null,
                                        intakeSite=link.Site,origin=link.Source});
                                    valid&=stored==Convert.ToHexString(SHA256.HashData(data));
                                }
                            }
                        }
                    }catch(Exception e)when(MaterialError(e)||e is SqliteException){valid=false;}
                }else valid=false;
                FileProof(season,episode,"成片",origin,job.Output,digest,created:valid,unclear:!valid,
                    absent:job.State=="completed"?"文件缺失":job.State is "queued" or "running"?"渲染未完成":"渲染待核");
            }
            foreach(var (id,b) in bindings)if(!jobs.ContainsKey(id))
                Note(b.S,b.E,"待核","本机交付","缺少渲染记录","保留绑定，请核对原成片。");
            Read("offline_submissions","SELECT season,episode,state,aid,bvid FROM offline_submissions WHERE show_id=$0",r=>{
                string state=r.GetString(2);
                bool accepted=state=="accepted"&&r.GetInt64(3)>0&&System.Text.RegularExpressions.Regex.IsMatch(r.GetString(4),@"\ABV[0-9A-Za-z]{10}\z");
                Note(r.GetInt32(0),r.GetInt32(1),"投稿","离线记录",accepted?"已有回执":state is "intent" or "unknown"?"投稿未决":"回执待核",
                    accepted?"保留受理记录，禁止重投。":"先查原尝试结果，不得直接重投。",!accepted);
            });
            Read("sample_delivery","SELECT render_id,season,episode FROM sample_delivery WHERE show_id=$0",r=>{
                if(!tables.Contains("sample_transfer"))return;
                using var cmd=Cmd("SELECT state FROM sample_transfer WHERE render_id=$0",r.GetInt64(0));
                if(cmd.ExecuteScalar() is string state)
                    Note(r.GetInt32(1),r.GetInt32(2),"传输","本机分片",state=="已传完"?"已传完":"传输未决","已传完不等于已受理，先核对回执。",state!="已传完");
            });
            Read("review_blocks","SELECT season,episode FROM review_blocks WHERE show_id=$0",
                r=>Note(r.GetInt32(0),r.GetInt32(1),"审核","审核中心","已剔除","先核对审核记录，不自动恢复。"));
            Read("migration_history","SELECT COUNT(*) FROM migration_history WHERE show_id=$0 HAVING COUNT(*)>0",
                r=>Note(0,0,"待核","迁移记录","历史记录 "+r.GetInt64(0)+" 条","历史记录不证明新增，不读取旧系统文件。"));
        }finally{Exec("RELEASE material_audit");}

        // LocalEpisodeRender writes its own receipt outside render_jobs. Include
        // these files even when no offline intake was ever queued for the show.
        if(MediaLibraryPaths.Enabled&&!IsOfflineSample(selected)){
            try{
                var folders=MediaLibraryPaths.Read();
                var owners=Shows().ToArray();
                int season=0,subject=0;
                ReadHome(()=>{
                    subject=BangumiFor(show)??0;
                    var entry=BangumiEntries().FirstOrDefault(x=>x.Id==subject);
                    if(entry!=null)season=LocalOrdinal(selected,entry);
                });
                Dictionary<int,LocalEpisodeFile> Files(string folder,string kind){
                    try{return LocalEpisodeIndex.Read(folder,owners,token).Where(x=>x.Show==show).ToDictionary(x=>x.Episode);}
                    catch(Exception e)when(MaterialError(e)){Note(season,0,kind,"本地资料","目录待核","请核对媒体目录。");return [];}
                }
                var originals=Files(folders.Download,"原片");
                var outputs=Files(folders.Output,"出片");
                var listed=proofs.Select(p=>p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach(int episode in originals.Keys.Union(outputs.Keys)){
                    token.ThrowIfCancellationRequested();
                    var raw=originals.GetValueOrDefault(episode);
                    var cut=outputs.GetValueOrDefault(episode);
                    var record=raw!=null&&cut!=null?LocalEpisodeRender.Read(raw.Path,cut.Path):null;
                    void Add(LocalEpisodeFile file,string kind,string? digest){
                        if(!listed.Add(file.Path))return;
                        if(!string.IsNullOrEmpty(digest))FileProof(season,episode,kind,"本地排片",file.Path,digest,file.Bytes,kind=="出片");
                        else lines.Add(new(season,episode,kind,"本地目录",file.Path,file.Bytes,"","有文件，凭据待核",
                            "文件名和番名匹配，不凭此判断已验片或可投稿。",false,true));
                    }
                    if(raw!=null){
                        string? digest=record?.SourceHash;
                        try{
                            if(digest==null&&subject>0&&season>0&&ReadWatch(show,season,episode) is {} saved&&
                               saved.Subject==subject&&saved.Source==raw.Path&&saved.Size==raw.Bytes)digest=saved.Digest;
                        }catch(InvalidDataException){/* retain the local file as unverified */}
                        Add(raw,"原片",digest);
                    }
                    if(cut!=null)Add(cut,"出片",record?.OutputHash);
                }
            }catch(Exception e)when(MaterialError(e)||e is JsonException){
                Note(0,0,"待核","本地资料","目录待核","请核对下载与出片目录。");
            }
        }
        var cache=new Dictionary<string,(long Bytes,string Hash)>(StringComparer.Ordinal);
        foreach(var proof in proofs){
            token.ThrowIfCancellationRequested();
            string path=proof.Path,status,hash="";
            long? bytes=null;
            bool confirmed=false;
            try{
                if(Path.GetExtension(path).ToLowerInvariant() is not (".mp4" or ".mkv" or ".part")||!LocalMaterial(path))
                    throw new InvalidDataException();
                if(!cache.TryGetValue(path,out var actual)){
                    using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,
                        FileOptions.Asynchronous|FileOptions.SequentialScan);
                    actual=(file.Length,Convert.ToHexString(await SHA256.HashDataAsync(file,token).ConfigureAwait(false)));
                    cache.Add(path,actual);
                }
                bytes=actual.Bytes;hash=actual.Hash;
                status=proof.Kind=="分片"?"未完成分片":bytes<=0?"空文件":
                    proof.Bytes.HasValue&&proof.Bytes!=bytes?"大小不符":proof.Digest==""?"缺少凭据":
                    hash!=proof.Digest?"指纹不符":proof.Unclear?"归属待核":"核验一致";
                confirmed=status=="核验一致";
            }catch(Exception e)when(e is FileNotFoundException or DirectoryNotFoundException){status=proof.Absent;}
            catch(Exception e)when(MaterialError(e)){path="";status="路径或访问异常";}
            var hint=confirmed?(proof.Created?"已核新增，保留文件，不重复处理。":"既有输入，只读保护。"):
                status=="仅观察"?"仅为来源线索，不能认定已下载。":"暂不处理，先核实来源、文件和任务。";
            lines.Add(new(proof.Season,proof.Episode,proof.Kind,proof.Origin,path,bytes,hash,status,hint,
                confirmed&&proof.Created,!confirmed&&status!="仅观察"));
        }
        token.ThrowIfCancellationRequested();
        var current=Shows().Single(x=>x.Id==show);
        if(current!=selected)throw new InvalidOperationException("核验过程中番剧权限或资料已变化，请重新对账。");
        string advice=lines.Any(x=>x.Manual)?"有未决或异常证据，先逐项核实，勿直接恢复。":
            lines.Count==0?"暂无本机证据，不能据此认定没有旧文件。":"已核实记录仅供对账，不重复下载或投稿。";
        return new(show,current.Tracking,current.Download,current.Upload,
            lines.OrderBy(x=>x.Season).ThenBy(x=>x.Episode).ThenBy(x=>x.Kind,StringComparer.Ordinal).ToArray(),
            advice+"重新勾选前核对已有文件、回执与缺集，只补核实后的缺项。所有文件只读保护。");
    }
}
