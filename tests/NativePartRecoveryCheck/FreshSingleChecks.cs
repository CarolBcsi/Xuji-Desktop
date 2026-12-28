using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static class FreshSingleChecks {
    internal static async Task Run(Store db,MediaFolders folders,string quick,string raw,string output,string ff,
        Func<string,int,bool,Task> clip,Action<bool,string> check,CancellationToken ct){
        const long uid=927;
        const string show="星港",id="90312";
        var now=DateTimeOffset.UtcNow;
        var hold=new NativeSeriesHold(uid,72,id,100,show,"其他三集均退回",now,0);
        _=db.NativeSeriesHolds(uid);
        using(var fixture=new SqliteConnection("Data Source="+RuntimePaths.Database)){
            fixture.Open();
            using var command=fixture.CreateCommand();
            command.CommandText="""
                INSERT INTO native_series_holds VALUES($uid,72,$id,1,0,$record);
                UPDATE shows SET upload=0 WHERE id=$id;
                """;
            command.Parameters.AddWithValue("$record",JsonSerializer.Serialize(hold));
            command.Parameters.AddWithValue("$uid",uid);
            command.Parameters.AddWithValue("$id",id);
            command.ExecuteNonQuery();
        }
        await clip(MediaLibraryPaths.EpisodePath(folders.Download,show,3),550,false);
        File.WriteAllText(raw+".download.json",JsonSerializer.Serialize(new{ok=true,status="downloaded-validated",title=show,output=raw,
            playUrl="https://www.fsdm03.com/vodplay/90312-1-2.html",media=new{duration=1440}}));
        var data=new CreatorDirectory(DateTimeOffset.UtcNow,
            [new(1,"BV1234567801","第1话『星港』【简中字幕】",0,"")],
            [new(72,"全12集【星港】【简中字幕】周三更新",0,1,[1],true)],1);
        var series=db.PostingHolds(uid).Single();
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        bool Held()=>db.Shows().Single(x=>x.Id==id).Upload==false&&db.NativeSeriesHolds(uid).Single()==hold;
        static bool Blocked(Action action){
            try{action();return false;}catch(Exception ex)when(ex is InvalidOperationException or InvalidDataException){return true;}
        }
        check(Held()&&NativeAutoSlot.Preview(db,uid).Count==0&&NativeAutoSlot.PreviewSingleSplits(db,uid).Count==0&&
            db.FreshSingleSplitEpisodes(uid,series,data,ct).SequenceEqual([2,3]),"停投整部只列有本地原片且无历史的单集");
        var recipe=new EpisodeSplit(1,AutoTailKind.First){NoTail=true};
        foreach(var (state,reason) in new[]{(0,"已公开"),(-2,"退回"),(-2,"权利人投诉"),(-6,"在审")}){
            var changed=data with{Videos=[..data.Videos,new(33,"BV0000000033","第2话『星港』【简中字幕】",state,reason)]};
            check(!db.FreshSingleSplitEpisodes(uid,series,changed,ct).Contains(2),reason+"稿件不计未投稿集");
        }
        var digest=await db.FreshSingleSplitDigestAsync(uid,series,2,data,ct);
        try{await db.ResumeFreshSingleSplitAsync(uid,series,2,data,recipe,ct,expectedDigest:new('0',64));throw new Exception("错误原片");}
        catch(InvalidDataException){check(Held()&&NativeAutoSlot.PreviewSingleSplits(db,uid).Count==0,"原片指纹变化不生效");}
        await db.ResumeFreshSingleSplitAsync(uid,series,2,data,recipe,ct,expectedDigest:digest);
        using var read=new Store(RuntimePaths.Database);
        var grant=NativeAutoSlot.Arm(read,uid,null,true,DateTimeOffset.UtcNow,true);
        bool Current()=>grant.SameScope(read,uid,DateTimeOffset.UtcNow);
        var previousGrant=grant.CleanupRevision;
        check(!grant.AllowCleanup&&!grant.SetCleanup(read,uid+1,previousGrant,true)&&!grant.AllowCleanup&&
            grant.SetCleanup(read,uid,previousGrant,true)&&grant.AllowCleanup&&
            !grant.SetCleanup(read,uid,previousGrant,false)&&grant.SetCleanup(read,uid,grant.CleanupRevision,false)&&!grant.AllowCleanup,
            "自动清理仅限本轮，账号或授权代次变化不生效，支持立即关闭");
        var single=grant.ApprovedSingleSplits.Single();
        check(Current()&&Held()&&single.Episode==2&&single.Aid==0&&!grant.HasCollection(72)&&
            grant.CoversEpisode(72,2)&&!grant.CoversEpisode(72,3)&&NativeAutoSlot.PreviewSingleSplits(read,uid+1).Count==0,
            "重启后仅放行 E2，其他集与账号仍未授权");
        grant.DeferOrigin(100,DateTimeOffset.UtcNow.AddMinutes(5));
        check(!grant.OriginReady(100,DateTimeOffset.UtcNow)&&
            grant.VerifyOrigin(100,new(new(100,show,show,3,2026),2,"","TV","","",JapanOrigin.Japan),DateTimeOffset.UtcNow)&&
            Blocked(()=>grant.DeferOrigin(101,DateTimeOffset.UtcNow.AddMinutes(5))),"精确授权核实 Bangumi 类型，拒绝其他条目");
        var plan=NativeLibraryQueue.Build(read,data,uid,ct);
        var item=plan.Snapshot.Queue.Items.Single();
        var selection=CreatorSelection.Pick(plan.Snapshot.Queue,plan.Snapshot.Titles.Plans,plan.Snapshot.Titles.History,
            DateTimeOffset.Now,directory:data,cancellation:ct);
        check(selection.Next==item&&selection.Eligible==1,"从工作台排片入口选中原片分 P，不当作未出片");
        var picked=item.Fresh!.Local!;
        check(picked.Raw.Episode==2&&picked.HeldSplit?.Digest==digest&&plan.Pending.Length==0&&
            grant.CoversFresh(picked)&&!grant.CoversFresh(picked with{Raw=picked.Raw with{Episode=3}}),
            "只排受权的 E2，原片、条目和停投代次一致");
        check(item.Episode==2&&item.File==raw&&!File.Exists(output)&&item.Fresh.Verify(ct)&&grant.Includes(item)&&
            read.SeriesSplitFor(uid,item)==recipe,"单集直接用已核实原片切分，不生成多余的整集或片尾");
        await read.RequirePublishQualityAsync(item,ct);
        grant.Take(read,uid,item,new(1,"动画","动画"),DateTimeOffset.UtcNow);
        var parts=await NativePartRender.RenderFreshAsync(RuntimePaths.Database,uid,item,recipe,null,ct,ct.ThrowIfCancellationRequested);
        var bound=grant.BindSeriesParts(read,uid,item,recipe,parts);
        var upload=bound with{ContinuousReview=(grant,[])};
        check(parts.Length==2&&grant.OwnsClaim(upload)&&Blocked(()=>grant.BindSeriesParts(read,uid,item,recipe,parts)),
            "真 NVENC 分两 P 后仅接管同一领取，拒绝重复绑定");
        var permission=typeof(NativeCreator).GetMethod("Permission",BindingFlags.NonPublic|BindingFlags.Static)!;
        bool Valid(CreatorQueueItem? current,NativePost? saved=null){
            try{return permission.Invoke(null,[read,"72",2,current,saved==null?null:grant,saved]) is ShowRow;}
            catch(TargetInvocationException e)when(e.InnerException is InvalidDataException){return false;}
        }
        check(Valid(upload)&&!Valid(item)&&!Valid(bound)&&!Valid(null),"只能提交授权后的分 P，拒绝直发初片和未领取任务");
        var post=new NativePost(uid,72,2,item.Title,parts[0].Sha256,0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(post,multipart:upload);
        var copy=Path.Combine(RuntimePaths.TestDirectory!,"split-recovery.db");
        using(var source=new SqliteConnection("Data Source="+RuntimePaths.Database))
        using(var target=new SqliteConnection("Data Source="+copy)){
            source.Open();target.Open();source.BackupDatabase(target);
            using var change=target.CreateCommand();
            change.CommandText="UPDATE native_posts SET title='『星港！』第2话【简中字幕】' WHERE season=72 AND ep=2 AND uid=927";
            check(change.ExecuteNonQuery()==1,"模拟中断的已领取单集");
        }
        using(var interrupted=new Store(copy))
        using(var session=new NativeCreator()){
            var old=post with{Title="『星港！』第2话【简中字幕】"};
            var journal=new NativePartJournal(interrupted,old,parts);
            journal.Merge(0,12345,"fileOne",false);
            journal.Merge(0,12345,"fileOne",true);
            // No 406 here: cancellation between P1 and P2 must already
            // have a durable checkpoint from the confirmed merge alone.
            interrupted.AdvancePost(old,"未提交，待复核");
            var again=NativeAutoSlot.Arm(interrupted,uid,null,true,DateTimeOffset.UtcNow,true);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(session,new NativeIdentity(uid,"本地测试"));
            typeof(NativeCreator).GetProperty("MemberChecks",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(session,(1,0));
            var fresh=data with{Captured=DateTimeOffset.UtcNow,Videos=[data.Videos[0] with{Title="『星港！』第3话【中文字幕】"}]};
            int Recover(CreatorDirectory snapshot){
                typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(session,snapshot);
                return interrupted.RecoverUnsubmitted(session,uid,snapshot,again);
            }
            check(Recover(fresh with{Videos=[..fresh.Videos,new(88,"BV0000000088","第2话『星港！』【繁中字幕】",-30,"")]})==0&&
                Recover(fresh)==1&&Recover(fresh)==0&&interrupted.FreshSplitRows(uid).Single().Raw.Episode==2,
                "已领取单集重启先拦在审同集，通用字幕成员核实后只释放一次");
            var retry=old with{Updated=DateTimeOffset.UtcNow};
            interrupted.ClaimPost(retry,multipart:upload with{Title=old.Title});
            var resumed=new NativePartJournal(interrupted,retry,parts);
            List<long> ids=[];
            var names=new string[2];
            check(resumed.Restore(ids,names)==1&&ids.Single()==12345&&names[0]=="fileOne"&&
                interrupted.TakeMergedPrefix(retry,parts)==null,"完整复核后仅一次接续已确认的首段，不复用第二段");
        }
        void Manifest(string source,string first){
            using var fixture=new SqliteConnection("Data Source="+RuntimePaths.Database);
            fixture.Open();
            using var command=fixture.CreateCommand();
            command.CommandText="UPDATE native_part_manifest SET original=$source,parts=$parts WHERE uid=$uid AND season=72 AND head=2";
            command.Parameters.AddWithValue("$source",source);
            command.Parameters.AddWithValue("$parts",JsonSerializer.Serialize(parts.Select((p,i)=>i==0?p with{Sha256=first}:p).ToArray()));
            command.Parameters.AddWithValue("$uid",uid);
            if(command.ExecuteNonQuery()!=1)throw new Exception("单集分 P 领取清单缺失");
        }
        Manifest(post.Sha256,post.Sha256);
        check(read.FreshSplitRows(uid).Length==0&&!Valid(upload),"首段正确但原片指纹被替换，拒绝继续传输");
        Manifest(digest,digest);
        check(read.FreshSplitRows(uid).Length==0&&!Valid(upload),"原片正确但首段指纹被替换，拒绝继续传输");
        Manifest(digest,post.Sha256);
        var active=NativeLibraryQueue.Build(read,data,uid,ct,upload).Snapshot.Queue.Items.Single();
        check(active.Fresh?.Local==item.Fresh?.Local&&Current()&&Valid(upload)&&
            NativeLibraryQueue.Build(read,data,uid,ct).Snapshot.Queue.Items.Length==0,
            "传输期间可精确重建原片关联，不重复排片");
        db.RecordPartCids(post,parts,[10001,10002]);
        var receipt=db.AdvancePost(db.AdvancePost(post,"提交待核"),"已受理",31,"BV0000000031");
        grant.Complete(read,receipt);
        check(Current()&&Held()&&grant.Accepted==1&&!Valid(upload)&&Valid(null,receipt)&&
            Blocked(()=>grant.Complete(read,receipt))&&Blocked(()=>grant.Take(read,uid,item,new(1,"动画","动画"),DateTimeOffset.UtcNow)),
            "模拟受理后只核查 E2，不能重复登记或重新领取");
        db.ObserveReviews(uid,data with{Captured=DateTimeOffset.UtcNow,
            Videos=[..data.Videos,new(receipt.Aid,receipt.Bvid,receipt.Title,-2,"审核退回")]});
        check(Held()&&NativeAutoSlot.PreviewSingleSplits(read,uid).Count==0&&!Current()&&
            read.PostingHolds(uid).Any(x=>x.Episode==2),"分 P 退回只停本集，其他集保持整部停投");
    }
}
