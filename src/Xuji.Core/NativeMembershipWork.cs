using System.Text.Json;

namespace Xuji.Core;

// Independent membership journal. Never creates or advances an upload receipt.
internal sealed record NativeMembershipWork(int Format,NativeMembershipItem Item,long Section,string Title,
    long[] Before,long[] Expected,long[] Sorts,string Stage){
    public string Identity {get;init;}="";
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
                work.Identity==Fingerprint(data,item.Collection,work.Expected);
        }catch(Exception e)when(e is IOException or JsonException or InvalidDataException or InvalidOperationException or NotSupportedException){return false;}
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
        void Guard(){
            ct.ThrowIfCancellationRequested();
            var current=NativeMembershipAudit.Plan(db,item.Uid,batch).SingleOrDefault(x=>x.Video.Aid==item.Video.Aid);
            if(Account?.Uid!=item.Uid||!ReferenceEquals(Directory,batch)||!grant.SameScope(db,item.Uid,DateTimeOffset.UtcNow)||
                !grant.HasCollection(item.Collection)||current is not {Ready:true}||current.ShowId!=item.ShowId||current.Subject!=item.Subject||
                current.Collection!=item.Collection||current.Episode!=item.Episode||current.Video!=item.Video||
                db.ManualSeasonExclusions(item.Uid).Contains((item.Collection,item.Video.Aid)))
                throw AutomationPause("账号、完整目录或当前上传授权已变化，暂停入集核序。");
        }
        Guard();
        var season=batch.Seasons.Single(x=>x.Id==item.Collection);
        var videos=batch.Videos.ToDictionary(x=>x.Aid);
        // Do not require optional ptime/ctime fields from the paged archive API.
        // The live view below verifies the target is public, owned, and single-P;
        // existing members are checked against the live section and full directory.
        await Identity(ct);
        var view=await Get(Api+"view?aid="+item.Video.Aid,ct);
        if(N(view,"aid")!=item.Video.Aid||S(view,"bvid")!=item.Video.Bvid||S(view,"title")!=item.Video.Title||N(view,"state")!=0||
            N(Field(view,"owner"),"mid")!=item.Uid||N(view,"cid") is not long cid||cid<=0||
            N(view,"season_id") is >0&&N(view,"season_id")!=item.Collection||
            Field(view,"pages") is not {ValueKind:JsonValueKind.Array} pages||pages.GetArrayLength()!=1||N(pages[0],"cid")!=cid)
            throw new InvalidDataException("公开稿身份、公开状态、单P或合集归属待核。");
        var live=await ReadMembers(item.Collection,ct);
        if(live.Title!=season.Title||live.OnlySection is not long section||live.Members==null||live.Count!=live.Members.Length)
            throw new InvalidDataException("合集标题、小节或成员不完整。");
        var original=live.Members;
        var detail=await Section(section,ct);
        var title=ValidateSection(detail,section,item.Collection);
        if(work!=null&&(work.Item.Uid!=requested.Uid||work.Item.Collection!=requested.Collection||work.Section!=section||work.Title!=title))
            throw new InvalidDataException("持久待办与当前合集不符。");
        if(work!=null&&!original.ToHashSet().SetEquals(work.Expected))return "上次写入尚未回读确认，保留围栏，不重发。";
        if(work==null&&!original.SequenceEqual(season.Members))throw new InvalidDataException("合集成员已变，需重新同步。");
        if(!original.Contains(item.Video.Aid)){
            if(work!=null)return "入集结果待核，不重发。";
            if(original.Length>0)ExistingSection(detail,section,item.Uid,season,videos,original);
            else NativeOrder.RequireEmpty(detail);
            if(N(view,"season_id") is >0)
                throw new InvalidDataException("公开稿身份、单P或合集归属待核。");
            Guard();
            work=new(1,item,section,title,original,original.Append(item.Video.Aid).ToArray(),[],"入集待核");
            work.Save(path,true);
            await Post("/x2/creative/web/season/section/episodes/add",_=>new{sectionId=section,
                episodes=new[]{new{aid=item.Video.Aid,cid,title=item.Video.Title,charging_pay=0,member_first=0,limited_free=false}}},ct);
            return "已请求补入合集，下次独立回读后核序。";
        }
        var before=ExistingSection(detail,section,item.Uid,season,videos,original);
        var desired=before.Rows.OrderBy(x=>x.Episode).ToArray();
        var expected=desired.Select(x=>x.Aid).ToArray();
        var sorts=desired.Select(x=>x.Id).ToArray();
        if(work?.Stage=="排序待核"){
            if(!original.SequenceEqual(work.Expected)||!sorts.SequenceEqual(work.Sorts)||!original.SequenceEqual(expected))
                return "排序结果待核，保留围栏，不重发。";
        }else if(!original.SequenceEqual(expected)){
            Guard();
            work=new(1,item,section,title,original,expected,sorts,"排序待核");work.Save(path,!File.Exists(path));
            await Post("/x2/creative/web/season/section/edit",_=>new{section=new{id=section,type=1,seasonId=item.Collection,title},
                sorts=sorts.Select((id,i)=>new{id,sort=i+1}).ToArray(),captcha_token=""},ct);
            return "已请求按集号排序，下次独立回读核实。";
        }
        Guard();
        // A second independent section/member read must agree before clearing the fence.
        var verified=ExistingSection(await Section(section,ct),section,item.Uid,season,videos,expected);
        var membersAfter=await ReadMembers(item.Collection,ct);
        if(verified.Section!=title||!verified.Rows.SequenceEqual(desired)||membersAfter.Title!=season.Title||
            membersAfter.OnlySection!=section||membersAfter.Members==null||!membersAfter.Members.SequenceEqual(expected))
            throw new InvalidDataException("独立回读不一致，保留待核记录。");
        Guard();
        if(work==null)work=new(1,item,section,title,original,expected,sorts,"等待核序");
        work=work with{Identity=NativeMembershipWork.Fingerprint(batch,item.Collection,expected)};
        work.Save(path,!File.Exists(path));
        File.Move(path,path[..^8]+".membership-latest.verified",true);
        return "已公开稿入集与数值集号顺序均已独立回读确认。";
    }
}
