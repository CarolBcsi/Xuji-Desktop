using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static partial class DeletedReceiptChecks {
    // The only HTTP handler is Probe. It throws on writes and external URLs.
    internal static async Task SplitRevisionRecovery(string path,Action<bool,string> check){
        var root=RuntimePaths.TestDirectory??throw new InvalidOperationException();
        if(Path.GetDirectoryName(path)!=root||File.Exists(path))throw new InvalidOperationException();
        using var db=new Store(path);
        const int ep=7;
        const string show="90312",generic="退回仅自见 · 稿件中发现问题。";
        db.UpsertLibraryShow(show,"星港","星港",[],"72");
        db.SaveBangumiCalendar([new(100,"星港","星港",3,2026)]);
        db.BindBangumi(show,100);
        foreach(string key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        var empty=new CreatorDirectory(DateTimeOffset.UtcNow,[new(1,Code(1),Title(1),0,"开放浏览")],
            [new(72,"星港",0,1,[1],true)],1);
        void Sql(string text,params object[] values){
            using var conn=new SqliteConnection("Data Source="+path);
            conn.Open();
            using var cmd=conn.CreateCommand();
            cmd.CommandText=text;
            for(int i=0;i<values.Length;i++)cmd.Parameters.AddWithValue("$"+i,values[i]);
            cmd.ExecuteNonQuery();
        }
        db.SetSeriesSplit(Uid,show,100,72,empty,EpisodeSplit.DefaultSeries);
        var token=db.SeriesSplitSettings(Uid).Single().Token;
        var folder=Path.Combine(NativeReviewMedia.OutputFolder(Uid),"split-recovery");
        if(!Path.GetFullPath(folder).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("仅限隔离输出");
        Directory.CreateDirectory(folder);
        string FileFor(int i)=>Path.Combine(folder,$"P{i:D3}.mp4");
        EpisodePart[] Parts(int start)=>Enumerable.Range(1,3).Select(i=>new EpisodePart(i,"分段"+i,FileFor(i),
            (start+i).ToString("X64"),120*(i-1),120)).ToArray();
        var parts=Parts(200);
        var oldParts=Parts(100).Select(x=>x with{UploadedCid=400+x.Number}).ToArray();
        foreach(var part in parts)File.WriteAllBytes(part.File,[1,2,3,4]);
        var source=Path.Combine(root,"source-fixture.mp4");
        File.WriteAllBytes(source,[9]);
        var previous=new NativePost(Uid,72,ep,Title(ep),oldParts[0].Sha256,0,"","传输中",DateTimeOffset.UtcNow.AddMinutes(-1));
        db.ClaimPost(previous);
        var old=db.AdvancePost(previous,"已受理",ep,Code(ep));
        var original=db.NativeReviews(Uid).Single();
        var round=new NativeSeriesRound(token,show,100,1,source,new string('A',64),EpisodeSplit.DefaultSeries,
            0,old.Sha256,"[401,402,403]");
        var customized=round with{Level=1,Base=new EpisodeSplit(2,AutoTailKind.Quick){
            Seconds=8,JitterSeconds=3,TailFile=source,PartTails=[new(2,AutoTailKind.Quick,true)]}};
        var plain=customized.WithoutEndings();
        check(plain.Base==customized.Base&&plain.Recipe(0) is {NoTail:true,PartTails:null,TailFile:null,
            Minutes:2,Seconds:8,JitterSeconds:3}&&plain.Recipe(1) is {NoTail:false,PartTails:null,TailFile:null}&&
            JsonSerializer.Deserialize<NativeSeriesRound>(JsonSerializer.Serialize(plain))==plain,
            "本稿已通过再退回只重置片尾，保留分段长度、浮动和原自定义方案，重启后仍可还原");
        typeof(Store).GetMethod("WritePartManifest",BindingFlags.Instance|BindingFlags.NonPublic)!
            .Invoke(db,[old,new[]{ep},oldParts,round.SourceHash]);
        var listed=new DirectoryVideo(ep,Code(ep),Title(ep),-2,generic);
        var directory=empty with{Captured=DateTimeOffset.UtcNow,Videos=[..empty.Videos,listed]};
        var row=original with{Attempt=-1,Action=NativeReview.ReplacedAction,RestartAid=ep,Reason=generic,SeriesRound=round,
            Split=round.Recipe(1),Input=new(source,0,0,round.SourceHash),Output=parts[0].File,Digest=parts[0].Sha256,
            PartList=JsonSerializer.Serialize(parts)};
        void Save(NativeReview record)=>Sql("UPDATE native_reviews SET record=$1 WHERE aid=$0",ep,JsonSerializer.Serialize(record));
        Save(row);
        db.StartDrill();
        var account=new NativeIdentity(Uid,"测试");
        var category=new NativeCategory(27,"动画","动画综合");
        NativeAutoSlot Arm()=>NativeAutoSlot.Arm(db,Uid,category,true,DateTimeOffset.UtcNow,true);
        var grant=Arm();
        using var probe=new Probe();
        using var client=new NativeCreator(probe,probe);
        void Set(string property,object value)=>typeof(NativeCreator).GetProperty(property,
            BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)!.SetValue(client,value);
        Set("Account",account);
        Set("MemberChecks",(1,0));
        Set("Directory",directory);
        object Reply(string reason,bool edit=true,int[]? ids=null,bool pending=false)=>new{code=0,data=new{
            archive=new{mid=Uid,aid=ep,bvid=Code(ep),title=Title(ep),state=-2,state_desc="退回仅自见",
                reject_reason=reason,season_id=72,tid=27,copyright=1,can_edit=edit,is_auditing=pending},
            videos=(ids??[401,402,403]).Select((cid,i)=>new{cid,page=i+1,mid=Uid,aid=ep})}};
        Task<SplitReturnRead?> Read()=>client.ReadSplitReturnAsync(db,old,row,directory,()=>true,default);
        check(row.NewSplitSubmission&&!original.NewSplitSubmission&&!(row with{SeriesRound=null}).NewSplitSubmission&&
            !(row with{Action=NativeReview.First,Split=null}).NewSplitSubmission&&db.AuthorizedSeriesRevision(row),
            "仅已经受理的分 P 再退回才走新稿，普通和首次转换仍分开");
        probe.Answer=_=>Reply("请修改后重新投稿",ids:[401,403,402]);
        check(await Read()==null&&!db.HasCorrectableSplitProof(old,row),"旧 P 顺序变化，不能直接新投");
        probe.Answer=_=>Reply("请修改后重新投稿",pending:true);
        check(await Read()==null&&!db.HasCorrectableSplitProof(old,row),"本人稿件还在审理，不得新投");
        probe.Answer=_=>Reply("稿件中发现问题。");
        check(await Read()==null&&!db.HasCorrectableSplitProof(old,row),"通用提示不能自动决定是否可再投");
        foreach(bool editable in new[]{true,false}){
            probe.Answer=_=>Reply("请修改后重新投稿",editable);
            check(await Read() is {Deleted:false}&&db.HasCorrectableSplitProof(old,row),
                $"本人可修订，编辑权限 {editable} 都保留原稿，准备一份新稿");
        }
        probe.Answer=_=>Reply("稿件中发现问题。");
        check(await Read()==null&&!db.HasCorrectableSplitProof(old,row),
            "同一回执后续详情不再明确可修，撤销旧决定，防止删稿后沿用");
        probe.Answer=_=>Reply("请修改后重新投稿");
        check(await Read()!=null&&db.HasCorrectableSplitProof(old,row),"重新确认可修后可恢复");
        probe.Answer=_=>Reply("请修改后重新投稿",ids:[401,403,402]);
        check(!await client.ReviewBeforePreparationAsync(db,row,directory,()=>true,new OwnerReadPace(),default)&&!db.HasCorrectableSplitProof(old,row),
            "出片前查到原稿视频编号变化，撤销旧决定");
        probe.Answer=_=>Reply("请修改后重新投稿");
        check(await Read()!=null&&db.HasCorrectableSplitProof(old,row),"原稿视频编号与可修原因重新核实");
        var item=new CreatorQueueItem(707,"72","星港",ep,row.Title,row.Output,"done","pending",false,false,false,false,null,true)
            {Revision=row,Parts=parts};
        var missing=empty with{Captured=DateTimeOffset.UtcNow};
        Set("Directory",missing);
        db.ObserveReviews(Uid,missing);
        check(db.NativeReviews(Uid).Single()==row&&!db.EligibleReview(row,missing),
            "单次目录消失保留已出片的 3 P、旧 CID 和下一档，暂停领取");
        probe.Answer=_=>new{code=0,data=new{archive=new{mid=Uid,aid=ep,bvid=Code(ep),title=Title(ep),state=-100,state_desc="已删除"}}};
        var removal=await db.RecoverDeletedReceiptsAsync(client,Uid,missing,grant,default);
        check(removal is {Read:1,Released:0}&&db.ConfirmedRemovedSplit(old,row,missing)&&
            db.EligibleReview(row,missing)&&db.NativeReviews(Uid).Single()==row&&db.NativePosts(Uid).Single()==old,
            "本人 -100 和先前可修改证明只开放新稿核验，原档位与旧稿不变");
        var conflict=missing with{Videos=[..missing.Videos,new(88,Code(88),row.Title,-1,"审核中")]};
        check(!db.EligibleReview(row,conflict)&&!db.EligibleReview(row with{SeriesRound=round with{Level=1}},missing),
            "同集新在审或旧轮次变了，删除凭据不可用");
        var otherName=missing with{Videos=[..missing.Videos,new(89,Code(89),row.Title.Replace("简中","繁中"),-1,"审核中")]};
        check(!db.EligibleReview(row,otherName),"同集稿件可能改过字幕名，在出片前排除");
        var protectedPath=Path.Combine(root,"last-removal.db");
        using(var live=new SqliteConnection("Data Source="+path))
        using(var copy=new SqliteConnection("Data Source="+protectedPath)){
            live.Open();
            copy.Open();
            live.BackupDatabase(copy);
        }
        using(var changed=new Store(protectedPath)){
            var deletedAnswer=probe.Answer;
            probe.Answer=_=>new{code=-404,message="稿件不存在"};
            check(await client.ReadSplitReturnAsync(changed,old,row,missing,()=>true,default)==null&&
                changed.ConfirmedRemovedSplit(old,row,missing),"复核只返回 -404 时阻止领取，保留原删除记录");
            probe.Answer=_=>new{code=0,data=new{archive=new{mid=Uid,aid=ep,bvid=Code(ep),title=Title(ep),
                state=-100,state_desc="已删除",reject_reason="版权原因，建议获取版权方授权或更换创作题材"}}};
            check(await client.ReadSplitReturnAsync(changed,old,row,missing,()=>true,default)==null&&
                !changed.HasCorrectableSplitProof(old,row)&&!changed.ConfirmedRemovedSplit(old,row,missing)&&
                changed.NativeReviews(Uid).Single().Reason==NativeReview.OriginalCopyrightRestriction,
                "已确认删除之后本人端又补充版权限制，撤回旧决定并保存新原因");
            probe.Answer=deletedAnswer;
        }
        using(var restarted=new Store(protectedPath)){
            check(!restarted.EligibleReview(row,missing)&&restarted.RemovedCopyrightProtected(old)&&
                restarted.NativePosts(Uid).Single()==old,"再次启动仍保护后来核实的限制，原档位保留");
        }
        var proof=await client.ReadSplitReturnAsync(db,old,row,missing,()=>true,default)??throw new Exception("缺少删除核验");
        check(proof.Deleted&&!grant.IsEditUnavailable(row),"删稿核验不制造编辑被拒记录");
        grant.AllowSplitSubmission(item,proof);
        grant.Take(db,Uid,item,category,DateTimeOffset.UtcNow);
        check(grant.SplitApproval(row)==proof&&!grant.IsEditUnavailable(row),"新稿占用本次选择，编辑权限与另投授权分离");
        NativePost Claim(){
            var next=new NativePost(Uid,72,ep,item.Title,row.Digest,0,"","传输中",DateTimeOffset.UtcNow);
            using var lease=NativeTransferLease.Begin(path,Uid);
            db.ClaimPost(next,row,grant,item,lease);
            return next;
        }
        var first=Claim();
        var journal=new NativePartJournal(db,first,parts);
        journal.Merge(0,501,"split-first",false);
        journal.Merge(0,501,"split-first",true);
        journal.Refused(1,null);
        var stalled=db.InterruptSplitRevision(first,row);
        check(db.InterruptedSplitMatch(stalled,row)&&db.PreviousForCleanup(Uid).Single()==old&&
            db.PartRefusalUntil(stalled)>DateTimeOffset.UtcNow,"P2 申请 406，保留旧稿、已合并的 P1、原档位和复核时间");
        grant.Cancel();
        grant=Arm();
        int Recover(){
            missing=empty with{Captured=DateTimeOffset.UtcNow};
            Set("Directory",missing);
            return db.RecoverUnsubmitted(client,Uid,missing,grant);
        }
        check(Recover()==0&&db.NativePosts(Uid).Single()==stalled,"406 到期前不能恢复");
        Sql("UPDATE native_part_refusal SET due=$0",DateTimeOffset.UtcNow.AddSeconds(-1).UtcTicks);
        check(Recover()==1&&db.NativePosts(Uid).Single()==old&&db.NativeReviews(Uid).Single()==row&&
            db.PreviousForCleanup(Uid).Length==0,"到期后独立目录核对恢复原稿和档位，不释放成首投空位");
        var second=Claim();
        var resumed=new NativePartJournal(db,second,parts);
        List<long> ids=[];
        check(resumed.Restore(ids,new string[3])==1&&ids.SequenceEqual([501L]),"新稿绑定完全相同，仅从 P2 接续");
        Sql("UPDATE native_transfer_owner SET session=$0",Guid.NewGuid().ToString("N"));
        check(db.MarkInterruptedTransfers(client,account,grant,()=>true,default)==1&&
            db.NativePosts(Uid).Single().Stage=="未提交，待复核"&&Recover()==1&&db.NativePosts(Uid).Single()==old,
            "关机重启只复原不同会话、同一构建的未提交分 P 修订");
        var third=Claim();
        try{
            db.RecordPartCids(third,parts,[701,402,703]);
            throw new Exception("旧稿 CID 被当成了新的分 P");
        }catch(InvalidDataException){
            check(db.NativePosts(Uid).Single()==third,"中间一段与旧稿使用同一编号，禁止提交");
        }
        db.RecordPartCids(third,parts,[701,702,703]);
        var boundary=db.AdvancePost(third,"提交待核");
        check(Recover()==0&&db.MarkInterruptedTransfers(client,account,grant,()=>true,default)==0&&
            db.NativePosts(Uid).Single()==boundary,"已提交待核，即使目录为空、重启，仍坚决保留占位");
        var origin=db.ReplacementOrigin(row,db.Shows().Single(s=>s.Id==show),100,grant);
        var accepted=db.AdvancePost(boundary,"已受理",47,Code(47),row,origin);
        var latest=db.NativeReviews(Uid).Single(x=>x.Aid==47);
        check(accepted.Aid!=old.Aid&&latest is {Attempt:1,SeriesRound:{Level:1,Cids:"[701,702,703]"},Replaces:{OriginalAid:7,
            EditUnavailable:false}}&&db.PreviousForCleanup(Uid).Single()==old&&db.PriorSeriesParts(old,row)?.Length==3&&
            db.NativeReviews(Uid).Single(r=>r.Aid==ep)==row,"获得独立新 AID 后只前进一档，全部原 P 与历史仍留存");
        var published=accepted with{Stage="已公开入集并核序"};
        var member=UploadPriorityDirectory.Parse(new(accepted.Aid,accepted.Bvid,accepted.Title,0,"开放浏览"));
        var prior=UploadPriorityDirectory.Parse(listed);
        var verified=latest with{Action=NativeReview.Public,Passed=true};
        bool Related(NativePost current,NativeReview child,NativeReview parent,DirectoryVideo previous)=>
            db.VerifiedSplitPredecessor([current],[child,parent],new Dictionary<long,NativePost>{{old.Aid,old}},
                member,UploadPriorityDirectory.Parse(previous));
        check(Related(published,verified,row,listed),"新稿已公开入集并核序，关联明确的原退回稿不阻塞整部优先");
        check(!Related(accepted,verified,row,listed)&&!Related(published,verified with{Replaces=null},row,listed)&&
            !Related(published,verified,row,listed with{Bvid=Code(145)})&&
            !Related(published,verified,row with{SeriesRound=round with{Cids="[401,403,402]"}},listed)&&
            !Related(published,verified,row,listed with{State=0})&&!Related(published,verified,row,listed with{Reason="不同"}),
            "仅受理、断链、换 BV、错 P、公开旧稿、审核原因变化均继续核对");
        // Public at level 1, then public at level 0. Both return to the
        // original cut without endings. Later AIDs have history only.
        var currentPost=accepted;
        var publicDirectory=empty with{Captured=DateTimeOffset.UtcNow,Videos=[..empty.Videos,member.Video]};
        db.ObserveReviews(Uid,publicDirectory);
        check(db.NativeReviews(Uid).Single(r=>r.Aid==currentPost.Aid).Passed,"已有单次本人公开回执");
        int sequence=0;
        foreach(int level in new[]{0,0,1,2,3,0,1}){
            ++sequence;
            if(sequence==2){
                var liveVideo=member.Video with{Aid=currentPost.Aid,Bvid=currentPost.Bvid,Title=currentPost.Title};
                db.ObserveReviews(Uid,empty with{Captured=DateTimeOffset.UtcNow,Videos=[..empty.Videos,liveVideo]});
                check(db.NativeReviews(Uid).Single(r=>r.Aid==currentPost.Aid).Passed,"无尾版也有独立公开回执");
            }
            var actual=listed with{Aid=currentPost.Aid,Bvid=currentPost.Bvid,Title=currentPost.Title};
            var returned=empty with{Captured=DateTimeOffset.UtcNow,Videos=[..empty.Videos,actual]};
            db.ObserveReviews(Uid,returned);
            var ready=db.NativeReviews(Uid).Single(r=>r.Aid==currentPost.Aid);
            check(ready.NewSplitSubmission&&ready.NextAttempt==level&&ready.HadPublicReceipt,
                $"第 {sequence} 轮以本稿审核为准，下一档 {level}，实际 {ready.NextAttempt}，{ready.Summary}");
            check(ready.Split!.NoTail==(level==0)&&db.AuthorizedSeriesRevision(ready),"审核与所选配方及当前授权相符");
            db.ObserveReviews(Uid,returned with{Captured=DateTimeOffset.UtcNow});
            check(ready==db.NativeReviews(Uid).Single(r=>r.Aid==currentPost.Aid),"重复读取同一条已退回分 P 不跨档");
            var clips=Parts(100*(level+1));
            var planned=ready with{Digest=clips[0].Sha256,PartList=JsonSerializer.Serialize(clips),Output=clips[0].File};
            Sql("UPDATE native_reviews SET record=$1 WHERE aid=$0",planned.Aid,JsonSerializer.Serialize(planned));
            var chosen=item with{Revision=planned,Parts=clips};
            var release=Arm();
            var observed=new NativeArchiveReadback(Uid,currentPost.Aid,currentPost.Bvid,currentPost.Title,-2,
                "退回仅自见","请修改后重新投稿",3,360,null,27,1,true,true){
                    PartCids=ready.SeriesRound!.Cids,OwnerConfirmed=true,Auditing=false};
            check(db.NoteCorrectableSplit(currentPost,planned,returned,observed),"本人详情明确允许修改");
            if(sequence==1){
                // The user may remove the returned AID before the new upload starts.
                var gone=empty with{Captured=DateTimeOffset.UtcNow};
                string fork=Path.Combine(root,"removed-after-approval.db");
                using(var live=new SqliteConnection("Data Source="+path))
                using(var copy=new SqliteConnection("Data Source="+fork)){
                    live.Open();
                    copy.Open();
                    live.BackupDatabase(copy);
                }
                var savedAnswer=probe.Answer;
                Set("Directory",gone);
                try{
                    using var removed=new Store(fork);
                    var owner=NativeAutoSlot.Arm(removed,Uid,category,true,DateTimeOffset.UtcNow,true);
                    probe.Answer=_=>new{code=0,data=new{archive=new{mid=Uid,aid=currentPost.Aid,
                        bvid=currentPost.Bvid,title=currentPost.Title,state=-100,state_desc="已删除"}}};
                    Set("Directory",returned);
                    check(await client.ReadSplitReturnAsync(removed,currentPost,planned,returned,()=>true,default)==null&&
                        removed.HasCorrectableSplitProof(currentPost,planned),
                        "目录仍显示退回但本人已删，暂停领取且不丢上次明确可修回执");
                    check(!await client.ReviewBeforePreparationAsync(removed,planned,returned,()=>true,new OwnerReadPace(),default)&&
                        removed.HasCorrectableSplitProof(currentPost,planned),
                        "出片前读到本人已删，不抢跑也不抹去同稿决定");
                    removed.RevokeChangedDecision(currentPost,planned,observed with{State=-100,Status="已删除",
                        Explanation="版权限制，需取得授权"});
                    check(!removed.HasCorrectableSplitProof(currentPost,planned)&&
                        removed.NoteCorrectableSplit(currentPost,planned,returned,observed),
                        "删稿信号附权利限制时撤销可修结论，恢复须重新取得本人确认");
                    Set("Directory",gone);
                    removed.ObserveReviews(Uid,gone);
                    var result=await removed.RecoverDeletedReceiptsAsync(client,Uid,gone,owner,default);
                    var back=await client.ReadSplitReturnAsync(removed,currentPost,planned,gone,()=>true,default);
                    check(result is {Read:1,Released:0}&&back is {Deleted:true}&&planned.RestartPublishedSplit&&
                        planned.Split is {NoTail:true}&&removed.NativeReviews(Uid).Contains(planned)&&
                        removed.NativePosts(Uid).Single()==currentPost,
                        $"曾公开再退回、本人删除后仍接续无片尾新稿，不编辑、不改档 · {result}");
                    probe.Answer=_=>new{code=0,data=new{archive=new{mid=Uid,aid=currentPost.Aid,
                        bvid=Code(2345),title=currentPost.Title,state=-100,state_desc="已删除"}}};
                    check(await client.ReadSplitReturnAsync(removed,currentPost,planned,gone,()=>true,default)==null,
                        "再投前删除详情与原 BVID 不符仍须等待");
                    owner.Cancel();
                }finally{
                    probe.Answer=savedAnswer;
                    Set("Directory",missing);
                }
            }
            release.AllowSplitSubmission(chosen,new(currentPost,observed));
            release.Take(db,Uid,chosen,category,DateTimeOffset.UtcNow);
            var link=db.ReplacementOrigin(planned,db.Shows().Single(s=>s.Id==show),100,release);
            var claim=new NativePost(Uid,72,ep,chosen.Title,planned.Digest,0,"","传输中",DateTimeOffset.UtcNow);
            using var lease=NativeTransferLease.Begin(path,Uid);
            if(level==0){
                var linkRow=db.NativeReviews(Uid).Single(r=>r.Aid==accepted.Aid);
                void ChangeLink(NativeReview saved)=>Sql("UPDATE native_reviews SET record=$1 WHERE aid=$0",saved.Aid,JsonSerializer.Serialize(saved));
                ChangeLink(linkRow with{Replaces=null});
                try{
                    db.ClaimPost(claim,planned,release,chosen,lease);
                    throw new Exception("未核实旧版本链");
                }catch(InvalidDataException){
                    check(db.NativePosts(Uid).Single()==currentPost&&db.PriorSeriesParts(old,row)?.First().UploadedCid==401,
                        "历史链缺失时不能复用同一成片，不改动旧分 P");
                }finally{ChangeLink(linkRow);}
            }
            db.ClaimPost(claim,planned,release,chosen,lease);
            if(sequence==2){
                check(claim.Sha256==currentPost.Sha256&&db.PriorSeriesParts(currentPost,planned)?.First().UploadedCid==901,
                    "基础版相同文件重新领取，先固定本稿全部视频编号");
                try{
                    db.RecordPartCids(claim,clips,[13001,902,13003]);
                    throw new Exception("同一组分 P 重复使用旧编号");
                }catch(InvalidDataException){
                    check(db.NativePosts(Uid).Single()==claim,"复用基础版时同样禁止旧稿中的任一分段编号");
                }
            }
            if(level==0){
                try{
                    db.RecordPartCids(claim,clips,[5001,401,5003]);
                    throw new Exception("旧 CID 被重复使用");
                }catch(InvalidDataException){
                    check(db.PriorSeriesParts(old,row)?.First().UploadedCid==401,"可以复用成片，不能复用第一轮视频编号");
                }
            }
            var cids=Enumerable.Range(1,3).Select(i=>800L+sequence*100+i).ToArray();
            db.RecordPartCids(claim,clips,cids);
            var sent=db.AdvancePost(claim,"提交待核");
            currentPost=db.AdvancePost(sent,"已受理",50+sequence,Code(50+sequence),planned,link);
            release.Complete(db,currentPost);
            var activeRecord=db.NativeReviews(Uid).Single(r=>r.Aid==currentPost.Aid);
            check(activeRecord.SeriesRound?.Level==level&&db.PriorSeriesParts(currentPost,activeRecord)?.Select(p=>p.UploadedCid)
                .SequenceEqual(cids)==true&&db.PriorSeriesParts(old,row)?.First().UploadedCid==401&&
                db.PriorSeriesParts(accepted,latest)?.First().UploadedCid==701,
                $"第 {sequence} 轮受理，同档成片可复用，各自的 AID 与 CID 完整保留");
            release.Cancel();
        }
    }
}
