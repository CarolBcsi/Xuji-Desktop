using System.Text.Json;

namespace Xuji.Core;

// Independent membership journal. Never creates or advances an upload receipt.
internal sealed record NativeMembershipWork(int Format,NativeMembershipItem Item,long Section,string Title,
    long[] Before,long[] Expected,long[] Sorts,string Stage){
    public string Identity {get;init;}="";
    public long? TargetCid {get;init;}
    public string? MembersProof {get;init;}
    internal static string Proof(IEnumerable<NativeMembershipEntry> entries)=>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(entries.OrderBy(e=>e.Aid).ToArray())));
    internal static string Fingerprint(CreatorDirectory data,long collection,long[] members)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{
        title=data.Seasons.Single(x=>x.Id==collection).Title,
        videos=members.Select(a=>data.Videos.Single(v=>v.Aid==a)).ToArray()
    })));
    internal static NativeMembershipWork[] Pending(string database,long uid){
        var full=Path.GetFullPath(database);
        return System.IO.Directory.EnumerateFiles(Path.GetDirectoryName(full)!,Path.GetFileName(full)+$".order-{uid}-*.pending")
            .Select(p=>{try{return Read(p);}catch(Exception e)when(e is IOException or JsonException or InvalidDataException or NotSupportedException){return null;}})
            .Where(w=>w!=null&&w.Item.Uid==uid).Cast<NativeMembershipWork>().ToArray();
    }
    internal static bool Completed(string database,NativeMembershipItem item,CreatorDirectory data){
        try{
            var path=PathFor(database,item.Uid,item.Collection);
            if(File.Exists(path)||!item.Ready||!NativeRepairPlan.Complete(data))return false;
            var file=path[..^8]+".membership-latest.verified";
            var work=Read(file);
            var group=data.Seasons.SingleOrDefault(s=>s.Id==item.Collection);
            return work!=null&&work.Item.Uid==item.Uid&&work.Item.ShowId==item.ShowId&&work.Item.Subject==item.Subject&&
                work.Item.Collection==item.Collection&&group!=null&&group.Members.Contains(item.Video.Aid)&&
                data.Videos.Single(v=>v.Aid==item.Video.Aid)==item.Video&&group.Members.SequenceEqual(work.Expected)&&
                work.Identity==Fingerprint(data,item.Collection,work.Expected)&&work.TargetCid is >0&&
                work.MembersProof!=null&&VerifiedMembers(work,data,group);
        }catch(Exception e)when(e is IOException or JsonException or InvalidDataException or InvalidOperationException or NotSupportedException){return false;}
    }
    static bool VerifiedMembers(NativeMembershipWork work,CreatorDirectory data,DirectorySeason group){
        var videos=data.Videos.ToDictionary(v=>v.Aid);
        var entries=new List<NativeMembershipEntry>();
        foreach(long aid in group.Members){
            if(!videos.TryGetValue(aid,out var video)||
               NativeMemberTitles.Evidence(data,group,video,work.Item.Uid) is not {Id:>0,Cid:>0} label||
               label.Section!=work.Section||aid==work.Item.Video.Aid&&label.Cid!=work.TargetCid)return false;
            entries.Add(new(aid,label.Id,label.Cid,label.Display,video.Bvid,video.Title));
        }
        return Proof(entries)==work.MembersProof;
    }
    internal static string PathFor(string database,long uid,long collection)=>Path.GetFullPath(database)+$".order-{uid}-{collection}.pending";
    internal static NativeMembershipWork? Read(string path){
        if(!File.Exists(path))return null;
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length>1048576)throw new InvalidDataException("入集待办异常。");
        var row=JsonSerializer.Deserialize<NativeMembershipWork>(file);
        return row is {Format:1,Item:{Uid:>0,Collection:>0,Video:{Aid:>0}},Section:>0,Title:{Length:>0},Before:not null,Expected:not null,Sorts:not null,
            Stage:"入集待核" or "等待核序" or "排序待核"}?row:throw new InvalidDataException("本合集存在其他未确认写入。");
    }
    internal void Save(string path,bool create){
        if(create){using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);JsonSerializer.Serialize(file,this);file.Flush(true);return;}
        var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(file,this);file.Flush(true);}
            File.Move(temporary,path,true);
        }finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
}

public sealed partial class NativeCreator {
    // One call either adds, or independently verifies membership and orders it.
    // An uncertain write remains fenced on disk and is never blindly repeated.
    internal async Task<string> ReconcileMembership(string database,NativeMembershipItem requested,NativeAutoSlot grant,CancellationToken ct){
        if(Account?.Uid!=requested.Uid||Directory is not {} batch||!File.Exists(database))throw new InvalidDataException("需要本次账号完整同步。");
        using var db=new Store(database);
        var path=NativeMembershipWork.PathFor(database,requested.Uid,requested.Collection);
        using var exclusive=new FileStream(path+".membership-lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var work=NativeMembershipWork.Read(path);
        // Resume the journal's exact member, even when another episode was selected.
        var item=work?.Item??requested;
        if(item.Uid!=requested.Uid||item.Collection!=requested.Collection)
            throw MembershipMismatch("任务交接","持久回执归属");
        bool resuming=work!=null;
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(!resuming&&NativeMembershipAudit.ReceiptPriority(db,item.Uid,batch).Contains(item.Collection)||
               db.NativeReviews(item.Uid).Any(r=>r.Collection==item.Collection&&r.PendingEdit!=null)||
               db.PendingHistoricalEdits(item.Uid).Any(e=>e.Target.Collection==item.Collection))
                throw MembershipMismatch("任务交接","本机投稿或编辑回执");
            var current=NativeMembershipAudit.PlanForWorkflow(db,item.Uid,batch,grant).SingleOrDefault(x=>x.Video.Aid==item.Video.Aid);
            if(Account?.Uid!=item.Uid||!ReferenceEquals(Directory,batch)||!grant.SameWorkflow(db,item.Uid,DateTimeOffset.UtcNow)||
                !grant.HasCollection(item.Collection))
                throw AutomationPause("账号、完整目录或当前上传授权已变化，暂停入集核序。");
            if(current is not {Ready:true}||current.ShowId!=item.ShowId||current.Subject!=item.Subject||
               current.Collection!=item.Collection||current.Episode!=item.Episode||current.Video!=item.Video||
               db.ManualSeasonExclusions(item.Uid).Contains((item.Collection,item.Video.Aid))||
               ObservedCollections.Contains(item.Collection))
                throw MembershipMismatch("任务交接","目录、成员或本集授权");
        }
        Guard();
        var season=batch.Seasons.Single(x=>x.Id==item.Collection);
        var videos=batch.Videos.ToDictionary(x=>x.Aid);
        var original=season.Members;
        var phase=work?.Stage??(original.Contains(item.Video.Aid)?"核序前":"补入前");
        await Identity(ct);
        var before=await ReadMembershipSnapshot(batch,item,season,videos,phase,ct);
        long cid=before.Cid,section=before.Section;
        var title=before.Name;
        if(work!=null){
            if(work.Section!=section||work.Title!=title)throw MembershipMismatch(phase,"持久回执归属");
            bool adding=work.Stage=="入集待核";
            if(work.Expected.Distinct().Count()!=work.Expected.Length||work.Before.Distinct().Count()!=work.Before.Length||
               !work.Expected.Contains(item.Video.Aid)||(adding?
                work.Sorts.Length!=0||!work.Expected.SequenceEqual(work.Before.Append(item.Video.Aid)):
                work.Sorts.Length!=work.Expected.Length||!work.Expected.ToHashSet().SetEquals(work.Before)))
                throw MembershipMismatch(phase,"回执成员列表");
            if(!original.ToHashSet().SetEquals(work.Expected))return "上次写入尚未回读确认，保留围栏，不重发。";
            if(work.TargetCid==null||work.MembersProof==null)throw MembershipMismatch(phase,"旧回执缺少视频编号");
            if(work.TargetCid!=cid)throw MembershipMismatch(phase,"回执 video.cid");
            var prior=before.Entries.Where(e=>!adding||e.Aid!=item.Video.Aid).ToArray();
            if(!prior.Select(e=>e.Aid).ToHashSet().SetEquals(work.Before)||
               NativeMembershipWork.Proof(prior)!=work.MembersProof)throw MembershipMismatch(phase,"原成员编号、CID 或展示名");
        }
        async Task Verify(string stage){
            Guard();
            await Identity(ct);
            var second=await ReadMembershipSnapshot(batch,item,season,videos,stage,ct);
            if(second.Cid!=cid)throw MembershipMismatch(stage,"video.cid");
            if(!before.Same(second))throw MembershipMismatch(stage,"成员、顺序或展示名");
            Guard();
        }
        NativeMembershipWork Journal(long[] order,long[] ids,string stage)=>
            new(1,item,section,title,original,order,ids,stage){
                TargetCid=cid,MembersProof=NativeMembershipWork.Proof(before.Entries)};
        if(!original.Contains(item.Video.Aid)){
            if(work!=null)return "入集结果待核，不重发。";
            await Verify("补入前复查");
            work=Journal(original.Append(item.Video.Aid).ToArray(),[],"入集待核");
            work.Save(path,true);
            await Post("/x2/creative/web/season/section/episodes/add",_=>new{sectionId=section,
                episodes=new[]{new{aid=item.Video.Aid,cid,title=item.Video.Title,charging_pay=0,member_first=0,limited_free=false}}},ct);
            return "已请求补入合集，下次独立回读后核序。";
        }
        var desired=before.Rows.OrderBy(x=>x.Episode).ToArray();
        var expected=desired.Select(x=>x.Aid).ToArray();
        var sorts=desired.Select(x=>x.Id).ToArray();
        if(work?.Stage=="排序待核"){
            if(!original.SequenceEqual(work.Expected)||!sorts.SequenceEqual(work.Sorts)||!original.SequenceEqual(expected))
                return "排序结果待核，保留围栏，不重发。";
        }else if(!original.SequenceEqual(expected)){
            await Verify("排序前复查");
            work=Journal(expected,sorts,"排序待核");work.Save(path,!resuming);
            await Post("/x2/creative/web/season/section/edit",_=>new{section=new{id=section,type=1,seasonId=item.Collection,title},
                sorts=sorts.Select((id,i)=>new{id,sort=i+1}).ToArray(),captcha_token=""},ct);
            return "已请求按集号排序，下次独立回读核实。";
        }
        await Verify("核序独立回读");
        work=Journal(expected,sorts,"等待核序") with{Identity=NativeMembershipWork.Fingerprint(batch,item.Collection,expected)};
        work.Save(path,!resuming);
        File.Move(path,path[..^8]+".membership-latest.verified",true);
        ObserveMembers(batch,item.Uid,item.Collection,original);
        return "已公开稿入集与数值集号顺序均已独立回读确认。";
    }
}
