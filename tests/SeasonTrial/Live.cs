#if STUDIO
using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

internal static partial class Trial {
    sealed class UploadProgress:IProgress<NativeProgress>{
        string last="";
        public void Report(NativeProgress p){
            string note=p.Total>0?$"分片上传 {p.Bytes*10/p.Total*10}%":p.Step;
            if(note==last||note.Contains("://")||note.Length>100)return;
            last=note;Log(note);
        }
    }
    static async Task Live(string operation,string folder,string path,int subject,long uid,CreatorDirectory previous,CancellationToken ct){
        Require(subject==638081&&RuntimePaths.TestDirectory==null&&Path.GetFileName(RuntimePaths.Data)=="Studio"&&
            !string.Equals(path,RuntimePaths.Database,StringComparison.OrdinalIgnoreCase)&&CreatorProfile.Exists&&!CreatorProfile.Paused,
            "仅允许此次核实的新番和已登录工作台。");
        using var db=new Store(path);
        var owner=db.Shows().Single();
        var rows=db.Intakes().OrderBy(j=>j.Episode).ToArray();
        Require(db.BangumiFor(owner.Id)==subject&&owner.Site=="小狸猫与小狐狸"&&db.Control().Intent=="stopped"&&
            rows.Select(j=>j.Episode).SequenceEqual([1,2])&&rows.All(j=>j.Show==owner.Id&&j.State=="ready"&&j.Season==1)&&
            db.Dispatch().Mode==WorkMode.Prepare,"不是本次专用的两集验证库");
        int ep=operation switch{"--publish-2"=>2,"--publish-1"=>1,"--follow"=>0,_=>throw new ArgumentException()};
        var posts=db.NativePosts(uid);
        Require(posts.All(p=>p.Collection.ToString()==owner.Season&&p.Episode is 1 or 2),"回执不属于本次测试");
        if(ep==0)Require(posts.Length>0&&posts.All(p=>p.Aid>0),"没有可回查的已受理回执");
        if(ep==2)Require(posts.Length==0,"第二话已有记录，禁止重投");
        if(ep==1)Require(posts is [{Episode:2,Aid:>0,Stage:"已公开入集并核序" or "等待排序"}],"请先确认第 2 话实际入集");
        PreviewRecord? review=null;
        if(ep!=0){
            foreach(int num in new[]{1,2}){
                var job=rows.Single(x=>x.Episode==num);
                var meta=JsonSerializer.Deserialize<PreviewRecord>(await File.ReadAllTextAsync(PreviewFile(folder,num),ct))!;
                var cover=await File.ReadAllBytesAsync(Path.Combine(folder,$"E{num}-1.jpg"),ct);
                Require(meta.Subject==subject&&meta.Episode==num&&meta.Title==$"第{num}话【小狸猫与小狐狸】【繁中字幕】"&&
                    meta.Caption=="繁中"&&meta.Seconds>0&&meta.Seconds<meta.RawSeconds&&meta.RawSeconds is >99 and <103&&
                    meta.Jpeg.SequenceEqual(cover)&&meta.Jpeg.Length>1024,"本次视频标题、时长或封面预览不相符");
                using var proof=await db.VerifyDeskClip(job.Show,job.Season,num,job.Id,true,ct);
                Require(proof.Sha256==meta.Digest&&proof.File==job.Output,"文件或提交预览已变化。");
                if(num==ep)review=meta;
            }
            Require((await JapanSeason.VerifyAsync(subject,ct)).IsJapan,"产地未核实");
        }
        using var profile=new CreatorProfile();
        using var client=new NativeCreator();
        try{
            var user=await client.RestoreRemembered(profile,ct);
            Require(user.Uid==uid,"登录账号与此前核准的账号不符。");
            Log("PASS 登录恢复，账号一致，开始同步全部稿件和合集");
            async Task<CreatorDirectory> Sync(){
                var data=await client.Sync(null,ct);
                Require(data.Pages==Math.Max(1,(data.Videos.Length+49)/50)&&data.Seasons.All(s=>s.Complete&&s.Count==s.Members.Length),
                    "当前账号返回不完整，不能执行写入");
                Log($"账号回读 {data.Pages} 页 · {data.Videos.Length} 稿件 · {data.Seasons.Length} 合集");
                var file=Path.Combine(folder,"account-"+DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+".json");
                await using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                await JsonSerializer.SerializeAsync(output,new{user.Uid,Snapshot=data},cancellationToken:ct);
                return data;
            }
            var current=await Sync();
            void Inspect(CreatorDirectory data,NativePost[] receipts,long season){
                var group=data.Seasons.Single(s=>s.Id==season);
                Require(group.Title=="小狸猫与小狐狸 周日更新"&&group.Members.All(id=>receipts.Any(r=>r.Aid==id)),
                    "合集标题已变化或含其他稿件，请人工核实");
                foreach(var record in receipts){
                    var video=data.Videos.SingleOrDefault(x=>x.Aid==record.Aid);
                    var state=NativeReceiptView.From(record,data);
                    Log($"第 {record.Episode} 话 {record.Bvid} · {state.Online} · {record.Stage} · {state.Message}");
                    if(video!=null)Require(video.Bvid==record.Bvid&&video.Title==record.Title,"线上身份不一致。");
                }
                Log($"合集 {group.Id} 真实回读顺序 [{string.Join(",",group.Members.Select(id=>receipts.Single(r=>r.Aid==id).Episode))}]");
            }
            long season=string.IsNullOrEmpty(owner.Season)?0:long.Parse(owner.Season);
            if(season>0)Inspect(current,posts,season);
            if(ep==0){
                db.ObserveReviews(uid,current);
                if(!posts.Any(post=>current.Videos.Any(v=>v.Aid==post.Aid&&v.State==0)&&post.Stage!="已公开入集并核序"))return;
            }else if(ep==1){
                var prior=posts.Single();
                Require(current.Videos.Single(v=>v.Aid==prior.Aid).State==0&&
                    current.Seasons.Single(x=>x.Id==prior.Collection).Members.SequenceEqual([prior.Aid]),"第 2 话未公开并入集");
            }
            if(ep!=0)await client.LoadCategories(ct);
            var category=ep==0?null:NativeCreator.Preferred(client.Categories,client.Details);
            if(ep!=0){
                Require(category is {Animation:true},"未取得真实动画分区");
                Log($"选定 {category!.Label} · {category.Tid}/{category.ModernId} · 自制 · {review!.Title} · 单集简介 {review.Description.Length} 字");
            }
            db.StartDrill();
            try{
                var slot=NativeAutoSlot.Arm(db,uid,category,true,DateTimeOffset.UtcNow,true);
                void Guard(){
                    ct.ThrowIfCancellationRequested();
                    Require(slot.Count==1&&slot.SameScope(db,uid,DateTimeOffset.UtcNow)&&db.BangumiFor(owner.Id)==subject,"授权范围已变化。");
                }
                Guard();
                if(ep==0){
                    foreach(var saved in posts.OrderBy(x=>x.Episode)){
                        if(saved.Stage=="已公开入集并核序"||!current.Videos.Any(v=>v.Aid==saved.Aid&&v.State==0))continue;
                        Guard();
                        Log(await client.Reconcile(path,saved,ct,slot));
                        if(db.NativePosts(uid).Single(x=>x.Aid==saved.Aid).Stage!=saved.Stage)break;
                    }
                    var after=db.NativePosts(uid);
                    if(!after.SequenceEqual(posts))Inspect(await Sync(),after,season);
                    return;
                }
                if(season==0){
                    Require(ep==2&&posts.Length==0,"首建只对应第 2 话");
                    var target=db.UnboundSeasons().Single();
                    target.CheckDirectory(previous);
                    var same=current.Seasons.SingleOrDefault(s=>s.Id==NewCollection);
                    Require(same is {Complete:true,Count:0,Members.Length:0,State:0}&&same.Title==target.Title,
                        "上次返回的合集尚未读到，不重建。");
                    target.CheckDirectory(current with{Seasons=current.Seasons.Where(s=>s.Id!=NewCollection).ToArray()});
                    Require(target.Title=="小狸猫与小狐狸 周日更新"&&target.Subject==subject&&
                        db.FirstSeasonItem(owner.Id,uid,ct)?.FreshSha256==review!.Digest,"所有权或默认选集变化");
                    var summary=await BangumiSynopsis.SeasonAsync(subject,ct);
                    Require(summary.Length>0,"合集介绍未确认");
                    var confirmation=await client.ReadSeasonInfoAsync(NewCollection,ct);
                    Require(confirmation.State==0&&confirmation.Title==target.Title&&confirmation.Section==11070925&&
                        confirmation.MemberCount==0&&BangumiSynopsis.Clean(confirmation.Description,500)==summary&&
                        NativeCreator.FirstSeasonTarget(current,target,db.FirstSeasonItem(owner.Id,uid,ct)!)?.Id==NewCollection,
                        "此前的合集回读存在差异，禁止新建。");
                    Log($"查重通过，复核并沿用已有空合集 {NewCollection} · {target.Title} · {summary.Length} 字简介");
                    var made=await SeasonCreationWindow.EnsureFirstSeasonAsync(client,path,uid,slot.Pending,Guard,ct);
                    Require(made.HasValue&&made.Value.Show==owner.Id&&made.Value.Collection==NewCollection,"已建合集未绑定");
                    season=made!.Value.Collection;
                    slot.Bound(db,uid,owner.Id,season,DateTimeOffset.UtcNow);
                    Log($"PASS 沿用并绑定合集 {season}，开始二次回读");
                    Guard();
                    current=await Sync();
                    Inspect(current,posts,season);
                    await client.LoadCategories(ct);
                }
                Require(season>0&&slot.HasCollection(season)&&current.Seasons.Single(x=>x.Id==season).State is not <0,"合集不可用。");
                var snapshot=CreatorAutoSnapshot.ForWorkspace(AppContext.BaseDirectory).WithFresh(db).ApplyLibrary(db);
                var pick=CreatorSelection.Pick(snapshot.Queue,snapshot.Titles.Plans,snapshot.Titles.History,DateTimeOffset.UtcNow,
                    directory:current,cancellation:ct,byCollection:NativeAlias.Index(db),receipts:db.NativePosts(uid));
                var item=pick.Next??throw new InvalidDataException("没有合格新片。"+string.Join("，",pick.Excluded.Keys.Take(5)));
                Require(item.Episode==ep&&item.Title==review!.Title&&item.Collection==season.ToString()&&item.Fresh is {} fresh&&
                    fresh.Subject==subject&&fresh.ShowId==owner.Id&&fresh.Verify(ct)&&fresh.Digest==review.Digest&&
                    fresh.Caption==review.Caption&&slot.Includes(item),"实际排片与核实的唯一候选不一致");
                Guard();
                slot.Take(db,uid,item,category!,DateTimeOffset.UtcNow);
                var submission=client.PrepareSubmission(item,category!,review!.Digest,true,"");
                var receipt=await submission.SubmitAsync(path,new UploadProgress(),ct,review.Jpeg);
                slot.Complete(db,receipt);
                Log($"PASS 第 {ep} 话已受理 · {receipt.Bvid} AID {receipt.Aid} · 合集 {season} · 等待平台审核，未确认公开");
            }finally{db.Stop();}
        }catch(Exception e){
            if(NativeCreator.RequiresPause(e)){profile.Pause();Log("平台要求暂停，已按应用规则停止。");}
            if(NativeCreator.NeedsLogin(e))Log("工作台登录已失效。");
            throw;
        }
    }
}
#endif
