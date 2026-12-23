using System.Security.Cryptography;
namespace Xuji.Core;

public sealed record InboxItem(long Id,DiscoveryEpisode Gap,string Folder,string Tail,string TailHash,bool Bind,long Generation,
    string Status,string Note,long Due,long IntakeId,string Signature){
    public string Label=>$"{Gap.Id} · S{Gap.Season} 第 {Gap.Episode} 集";
    public string Filename=>NameFor(Gap);
    public string ExpectedPath=>Path.Combine(Folder,Filename);
    public string Next=>Due==0?"—":DateTimeOffset.FromUnixTimeMilliseconds(Due).ToLocalTime().ToString("HH:mm:ss");
    public string Action=>Bind?"出片后模拟投稿":"只准备";
    public static string NameFor(DiscoveryEpisode g)=>NameFor(g.Id,g.Season,g.Episode);
    internal static string NameFor(string show,int season,int episode)=>FormattableString.Invariant($"{show}-S{season:00}E{episode:00}.mp4");
}
public sealed partial class Store {
    void InitInbox()=>Exec("""
      CREATE TABLE IF NOT EXISTS local_inbox(
        id INTEGER PRIMARY KEY,site TEXT NOT NULL,show_id TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
        kind TEXT NOT NULL,first_seen INTEGER NOT NULL,folder TEXT NOT NULL,tail TEXT NOT NULL,tail_hash TEXT NOT NULL,
        bind INTEGER NOT NULL,generation INTEGER NOT NULL,state TEXT NOT NULL,note TEXT NOT NULL,
        due INTEGER NOT NULL DEFAULT 0,intake_id INTEGER NOT NULL DEFAULT 0,signature TEXT NOT NULL DEFAULT '');
      CREATE TABLE IF NOT EXISTS inbox_archive_guard(
        inbox_id INTEGER PRIMARY KEY REFERENCES local_inbox(id),batch TEXT NOT NULL,
        revision INTEGER NOT NULL,oldest INTEGER NOT NULL);
      CREATE UNIQUE INDEX IF NOT EXISTS inbox_one_open ON local_inbox(show_id,season,episode)
        WHERE state='等待' OR state='复检';
      """);
    public List<InboxItem> Inbox()=>ReadInbox(null);
    List<InboxItem> ReadInbox(long? id){
        InitInbox();
        var items=new List<InboxItem>();
        using var c=id.HasValue?Cmd("SELECT * FROM local_inbox WHERE id=$0",id.Value):Cmd("SELECT * FROM local_inbox ORDER BY id DESC");
        using var r=c.ExecuteReader();
        long gen=Control().Generation;
        while(r.Read()){
            string status=r.GetString(12);
            var expired=(status=="等待"||status=="复检")&&gen!=r.GetInt64(11);
            items.Add(new(r.GetInt64(0),new(r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetInt32(4),r.GetString(5),
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(6))),r.GetString(7),r.GetString(8),r.GetString(9),r.GetBoolean(10),
                r.GetInt64(11),expired?"已失效":status,expired?"已停止或切换版本，须重新确认。":r.GetString(13),
                expired?0:r.GetInt64(14),r.GetInt64(15),r.GetString(16)));
        }
        return items;
    }
    static string InboxFolder(string folder){
        if(!Path.IsPathFullyQualified(folder)||folder.StartsWith(@"\\")||folder.AsSpan(2).Contains(':')||
           new DriveInfo(Path.GetPathRoot(folder)!).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("请选择本机固定磁盘目录。");
        folder=Path.GetFullPath(folder);
        MediaEngine.RejectLinks(folder);
        if(!Directory.Exists(folder)||folder==Path.GetPathRoot(folder))throw new InvalidDataException("请选择独立的收件目录。");
        return folder;
    }
    // Managed output lives below the database directory. Reject a deterministic
    // path conflict before registering watches, and retire any pre-upgrade ones.
    public static string? InboxLayoutIssue(string database,string folder,string tail){
        static string Dir(string value)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        static bool Within(string parent,string path){
            var prefix=Path.EndsInDirectorySeparator(parent)?parent:parent+Path.DirectorySeparatorChar;
            return path.Equals(parent,StringComparison.OrdinalIgnoreCase)||path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
        }
        try{
            if(!Path.IsPathFullyQualified(database)||!Path.IsPathFullyQualified(folder)||!Path.IsPathFullyQualified(tail))
                return "请选择完整的本机收件目录和尾段路径。";
            var output=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(database))!,"offline-intake");
            var library=string.Equals(Path.GetFullPath(database),Path.GetFullPath(RuntimePaths.Database),StringComparison.OrdinalIgnoreCase)
                &&MediaLibraryPaths.Enabled?MediaLibraryPaths.Read().Output:null;
            bool Overlap(string dir)=>Within(dir,output)||Within(output,dir)||
                library!=null&&(Within(dir,library)||Within(library,dir));
            if(Overlap(Dir(folder)))return "收件目录与受管输出目录重叠，请改用独立的本机投递文件夹。";
            if(Overlap(Dir(Path.GetDirectoryName(Path.GetFullPath(tail))!)))
                return "尾段所在目录与受管输出目录重叠，请将测试尾段副本放入独立文件夹后重选。";
            return null;
        }catch(Exception ex)when(ex is ArgumentException or IOException or NotSupportedException or InvalidDataException){
            return "无法核对收件和尾段路径，请重选独立本机目录。";
        }
    }
    public long[] WatchInbox(DiscoveryEpisode[] selected,string folder,string tail,bool bind,long generation,EpisodePick? pick=null)=>
        RegisterInbox(selected,folder,tail,bind,generation,pick,null);
    long[] RegisterInbox(DiscoveryEpisode[] selected,string folder,string tail,bool bind,long generation,EpisodePick? pick,Action<long[]>? validate){
        var gaps=selected.ToArray();
        if(gaps.Length is 0 or >200||gaps.Distinct().Count()!=gaps.Length||
           gaps.Select(x=>(x.Site,x.Id,x.Season)).Distinct().Count()!=1)throw new InvalidOperationException("一次选择同一番季的 1 至 200 集。");
        folder=InboxFolder(folder);
        if(!Path.IsPathFullyQualified(tail)||tail.StartsWith(@"\\")||tail.AsSpan(2).Contains(':'))throw new InvalidDataException("须选择本机尾段。");
        tail=Path.GetFullPath(tail);IntakePath(tail);
        if(InboxLayoutIssue(db.DataSource,folder,tail) is {} conflict)throw new InvalidOperationException(conflict);
        using var held=File.OpenRead(tail);
        if(held.Length==0||held.Length>1024L*1024*1024)throw new InvalidDataException("尾段为空或大于 1 GiB。");
        var ending=Convert.ToHexString(SHA256.HashData(held));
        var encoder=ConfiguredEncoder();
        if(encoder==null||!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请先在环境与路径指定 FFmpeg。");
        InitInbox();InitArrivalGuards();
        return Atomic(()=>RegisterInboxCore(gaps,folder,tail,ending,bind,generation,pick,validate));
    }
    long[] RegisterInboxCore(DiscoveryEpisode[] gaps,string folder,string tail,string ending,bool bind,long generation,
        EpisodePick? pick,Action<long[]>? validate,CancellationToken token=default){
            if(gaps.Length is <1 or >200||gaps.Select(x=>(x.Site,x.Id,x.Season)).Distinct().Count()!=1)
                throw new InvalidOperationException("收件须按番季逐一核对。");
            if(Control()!=("simulation",generation)||!Dispatch().Receive)throw new InvalidOperationException("队列已停止、代次变化或模式不接收。");
            var show=gaps[0].Id;
            if(bind&&(!Dispatch().Upload||!Shows().Any(x=>x.Id==show&&x.Upload)||!CanRunScope("upload",show)))
                throw new InvalidOperationException("尚未开启该番模拟投稿，或已暂停。");
            var current=Discoveries(DateTimeOffset.UtcNow).SingleOrDefault(x=>x.Id==show&&x.Site==gaps[0].Site&&x.Season==gaps[0].Season);
            if(current?.Status!="可信")throw new InvalidOperationException("请核准身份、开启追踪和下载并更新证据。");
            var oldest=pick==null?null:ValidateEpisodePick(pick,current,gaps,bind,generation);
            var open=ReadGaps().ToHashSet();var blocked=IneligibleEpisodes();
            var taken=Intakes().Select(x=>(x.Show,x.Season,x.Episode)).Concat(Deliveries().Select(x=>(x.Show,x.Season,x.Episode))).ToHashSet();
            var occupied=Inbox().Where(i=>i.Status is "等待" or "复检").Select(i=>(i.Gap.Id,i.Gap.Season,i.Gap.Episode)).ToHashSet();
            Exec("UPDATE local_inbox SET state='已失效',due=0,note='已停止或切换版本' WHERE generation<>$0 AND state IN ('等待','复检')",generation);
            var ids=new List<long>();
            foreach(var g in gaps){
                token.ThrowIfCancellationRequested();
                var ticket=CheckArrival(g,pick?.Stamp.Target.Account??"");
                var key=(g.Id,g.Season,g.Episode);
                if(MirrorPending(g.Id,g.Season,g.Episode)||!open.Contains(g)||blocked.Contains(key)||taken.Contains(key)||!occupied.Add(key)||
                    string.Equals(Path.Combine(folder,InboxItem.NameFor(g)),tail,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("缺集、成片或收件任务已变化，或正片与尾段同名。请刷新。");
                Exec("""
                  INSERT INTO local_inbox(site,show_id,season,episode,kind,first_seen,folder,tail,tail_hash,bind,generation,state,note)
                  VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,'等待','待检查文件')
                  """,g.Site,g.Id,g.Season,g.Episode,g.Kind,g.FirstSeen.ToUnixTimeMilliseconds(),folder,tail,ending,bind,generation);
                using var last=Cmd("SELECT last_insert_rowid()");ids.Add((long)last.ExecuteScalar()!);
                RegisterFullInbox(ids[^1],pick);
                Exec("INSERT INTO arrival_watch VALUES($0,$1)",ids[^1],System.Text.Json.JsonSerializer.Serialize(ticket));
                if(oldest is {} first)
                    Exec("INSERT INTO inbox_archive_guard VALUES($0,$1,$2,$3)",ids[^1],pick!.Stamp.Batch!,pick.Stamp.Revision,first.UtcTicks);
            }
            validate?.Invoke(ids.ToArray());
            Event("INBOX_ARMED",$"{show} · {ids.Count} 集，模拟绑定={bind}");return ids.ToArray();
    }
    public bool CancelInbox(long id){
        InitInbox();
        return Atomic(()=>CancelInboxCore(id));
    }
    bool CancelInboxCore(long id){
            using var c=Cmd("UPDATE local_inbox SET state='已取消',due=0,note='未改动原件' WHERE id=$0 AND state IN ('等待','复检') AND generation=(SELECT generation FROM control)",id);
            if(c.ExecuteNonQuery()!=1)return false;
            Event("INBOX_CANCEL",id.ToString());return true;
    }
    // A changed account round must stop a previously confirmed file watch, even after restart.
    bool CurrentInboxArchive(long id){
        using var lookup=Cmd("SELECT batch,revision,oldest FROM inbox_archive_guard WHERE inbox_id=$0",id);
        string batch;long revision;long first;
        using(var r=lookup.ExecuteReader()){
            if(!r.Read())return true;
            batch=r.GetString(0);revision=r.GetInt64(1);first=r.GetInt64(2);
        }
        var now=DateTimeOffset.UtcNow.UtcTicks;
        if(first>now||first<now-TimeSpan.FromMinutes(40).Ticks)return false;
        using var check=Cmd("""
           SELECT 1 FROM capture_rounds a WHERE a.id=$0 AND a.revision=$1
             AND NOT EXISTS(SELECT 1 FROM capture_rounds b WHERE b.account=a.account AND b.seq>a.seq)
             AND NOT EXISTS(SELECT 1 FROM capture_unread u WHERE u.batch=a.id)
           """,batch,revision);
        return check.ExecuteScalar()!=null;
    }
    sealed class ArchiveChangedException:InvalidOperationException {}
    public async Task<bool> PollInbox(CancellationToken token,long? expectedGeneration=null){
        token.ThrowIfCancellationRequested();
        var start=Control();
        if(start.Intent!="simulation"||expectedGeneration!=null&&start.Generation!=expectedGeneration||!Dispatch().Receive)return false;
        InitInbox();
        long Now()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var due=Cmd("SELECT id FROM local_inbox WHERE state IN ('等待','复检') AND generation=$0 AND due<=$1 ORDER BY due,id LIMIT 1",start.Generation,Now());
        if(due.ExecuteScalar() is not long id)return false;
        var item=ReadInbox(id).SingleOrDefault();
        if(item==null||item.Status is not ("等待" or "复检")||item.Generation!=start.Generation)return false;
        var gap=item.Gap;
        void Mark(string state,string note,int seconds=0,string signature=""){
            Exec("""
                UPDATE local_inbox SET state=$0,note=$1,due=$2,signature=$3 WHERE id=$4 AND state IN ('等待','复检')
                  AND generation=(SELECT generation FROM control WHERE intent='simulation')
                """,state,note,seconds==0?0:Now()+seconds*1000,signature,id);
        }
        try{
            if(InboxLayoutIssue(db.DataSource,item.Folder,item.Tail) is {} conflict){
                Mark("待核实",conflict);return true;
            }
            var ticket=ReadArrival(id,true);
            if(!IsCurrentFullInbox(id)||!CurrentInboxArchive(id)||ticket!=null&&(ticket.Gap!=gap||!ArrivalFresh(ticket)))throw new ArchiveChangedException();
            if(PriorArrival(gap.Id,gap.Season,gap.Episode) is {} hold){Mark("待核实",hold);return true;}
            if(!DiscoveryQueue(DateTimeOffset.UtcNow).Contains(gap)){
                if(Intakes().Any(x=>x.Show==gap.Id&&x.Season==gap.Season&&x.Episode==gap.Episode)||
                   IneligibleEpisodes().Contains((gap.Id,gap.Season,gap.Episode))||!ReadGaps().Contains(gap))
                    Mark("已关闭","已有任务、回执、剔除或缺集依据已变化。");
                else Mark("等待","等待更新目录证据、恢复权限或解除暂停。",10);
                return true;
            }
            CheckWatchedRoute(item);
            InboxFolder(item.Folder);
            var source=item.ExpectedPath;IntakePath(source);IntakePath(item.Tail);
            var file=new FileInfo(source);
            if(!file.Exists){Mark("等待","尚未看到指定文件。",5);return true;}
            if(file.Length>16L*1024*1024*1024){Mark("待核实","样片超过本机批量收件 16 GiB 限制。");return true;}
            var stamp=$"{file.Length}:{file.LastWriteTimeUtc.Ticks}";
            if(file.Length==0||stamp!=item.Signature){Mark("复检","等待文件大小与修改时间稳定。",2,stamp);return true;}
            using var held=File.OpenRead(source);
            using var ending=File.OpenRead(item.Tail);
            file.Refresh();
            if(stamp!=$"{file.Length}:{file.LastWriteTimeUtc.Ticks}"){Mark("复检","内容仍在变化。",2);return true;}
            var tailHash=Convert.ToHexString(await SHA256.HashDataAsync(ending,token));
            if(tailHash!=item.TailHash){Mark("待核实","尾段已变化，须重新选择。");return true;}
            using var digestor=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer=new byte[256*1024];
            var lastCheck=Environment.TickCount64;
            while(true){
                var n=await held.ReadAsync(buffer,token);
                if(n==0)break;
                digestor.AppendData(buffer,0,n);
                if(Environment.TickCount64-lastCheck<350)continue;
                if(Control()!=start||!CanRunScope("preparation",gap.Id)||
                   !Shows().Any(x=>x.Id==gap.Id&&x.Download&&x.Tracking)||
                   ReadInbox(id).SingleOrDefault()?.Status!="复检")return true;
                lastCheck=Environment.TickCount64;
            }
            var digest=Convert.ToHexString(digestor.GetHashAndReset());
            if(digest==tailHash){Mark("待核实","正片与尾段内容相同。");return true;}
            await MediaEngine.CheckSourceIdentity(source,token);
            token.ThrowIfCancellationRequested();
            CommitIntake(gap,source,item.Tail,item.Bind,start.Generation,digest,tailHash,intake=>{
                token.ThrowIfCancellationRequested();
                if(!IsCurrentFullInbox(id)||!CurrentInboxArchive(id))throw new ArchiveChangedException();
                using var c=Cmd("UPDATE local_inbox SET state='已交接',note='在样片接收中跟踪',intake_id=$0,due=0 WHERE id=$1 AND state='复检' AND signature=$2",intake,id,stamp);
                if(c.ExecuteNonQuery()!=1)throw new InvalidOperationException("收件已取消或文件发生变化。");
                CheckWatchedRoute(item,intake);
                Event("INBOX_HANDOFF",$"{id} → {intake}");
            },ticket,id);
        }catch(DuplicateWeekClipException){
            Mark("待核实","其他周收件已接收相同内容，请核对番名和集号，不重复出片。");
        }catch(AmbiguousSourceException ex){
            Mark("待核实",ex.Message);
        }catch(ArchiveChangedException){
            Mark("待核实","档案已变化、过期或缺页，请回到「快照分集明细」重新核对。");
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){
            Mark("等待","本机文件暂不可读或仍被占用，稍后重试。",15);
        }catch(Exception ex)when(ex is InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException){
            Mark("待核实","路径、授权、媒体工具或缺集依据已变化，请刷新后重新选择。");
        }
        return true;
    }
}
