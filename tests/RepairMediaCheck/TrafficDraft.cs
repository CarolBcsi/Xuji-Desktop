using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

internal static partial class RepairCheck {
    static void GrantSnapshot(CreatorDirectory live,long uid){
        Require(NativeRepairPlan.Complete(live),"未能确认完整目录");
        var root=Path.GetFullPath(Path.GetTempPath());
        Require(Path.GetPathRoot(root)==@"E:\"&&Path.GetFileName(Path.TrimEndingDirectorySeparator(root))=="验收5512","保存位置不符");
        MediaEngine.RejectLinks(root);
        var name=Path.Combine(root,"核序-"+Guid.NewGuid().ToString("N")+".json");
        using var file=new FileStream(name,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(file,new{Uid=uid,Snapshot=live});
        file.Flush(true);
        Console.WriteLine("DIRECTORY "+name);
    }
    static async Task<int> TrafficDraft(string path,CancellationToken ct,bool optimize=false){
        using var snapshot=JsonDocument.Parse(File.ReadAllBytes(path));
        long uid=snapshot.RootElement.GetProperty("Uid").GetInt64();
        var directory=snapshot.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
        using var db=new Store(RuntimePaths.Database);
        var state=db.Control();
        var post=db.NativePosts(uid).Single(p=>p.Collection==9855959&&p.Episode==7&&p.Bvid=="BV181UszbEWz");
        var review=db.NativeReviews(uid).Single(r=>r.Aid==post.Aid&&r.Bvid==post.Bvid);
        bool Current()=>state.Intent=="stopped"&&state==db.Control()&&NativeAutoSlot.Preview(db).Contains(("3rsJJJJk",636023,"9855959"))&&
            CreatorProfile.Exists&&!CreatorProfile.Paused&&db.NativePosts(uid).Contains(post)&&db.NativeReviews(uid).Contains(review);
        Require(Current()&&Store.TrafficDirectoryMatches(review,directory,DateTimeOffset.UtcNow)&&post.Stage=="已公开入集并核序"&&
            review.Edit==null&&review.Action==NativeReview.First&&review.Restricted&&
            (optimize?review.Input?.Digest!=null&&review.Output==Path.Combine(NativeReviewMedia.OutputFolder(uid),
                "117819022837643-第一次加长-0dde9b9318e74d0ea551a7337a9c299a.mp4"):review.Output==""),"当前状态不能领取第一档，未触发操作");
        var root=Path.GetDirectoryName(MediaLibraryPaths.Read().Output)!;
        Require(root==@"E:\Snow Output","出片盘位置变化");
        var tail=Path.Combine(root,review.Tail);
        Log($"{post.Bvid} · 确认原稿限流 · 仅渲染本地第一档 · {review.Tail}");
        var cut=optimize?await OptimizeDraft():await NativeReviewMedia.RenderAsync(RuntimePaths.Database,review,directory,tail,new Feedback(),ct,Current);
        Require(cut!=null&&db.NativePosts(uid).Contains(post)&&db.NativeReviews(uid).Single(x=>x.Aid==post.Aid).Digest==cut.Sha256,"未核实修订记录");
        var encoder=db.ConfiguredEncoder()!;
        var video=await LocalProgrammeQuality.ProbeAsync(cut!.Output,encoder,ct,true);
        var raw=await LocalProgrammeQuality.ProbeAsync(cut.Source!,encoder,ct,true);
        var ending=await LocalProgrammeQuality.ProbeAsync(tail,encoder,ct,true);
        Require(video.Audio&&video.Height>=1080&&video.Width>=1920&&Math.Abs(video.Duration-raw.Duration-ending.Duration)<1,
            "修订分辨率、音轨或时长偏差超限");
        Log($"PASS 修订 {video.Width}×{video.Height} · 原片 {raw.Duration:F3} + 片尾 {ending.Duration:F3} · 成片 {video.Duration:F3} 秒 · 未提交");
        return 0;
        async Task<CutResult> OptimizeDraft(){
            var input=review.Input!;
            var folder=NativeReviewMedia.OutputFolder(uid);
            var tool=db.ConfiguredEncoder()!;
            var next=Path.Combine(folder,$"{review.Aid}-{review.Action}-{Guid.NewGuid():N}.mp4");
            var gate=Path.Combine(folder,$"{review.Aid}.lock");
            MediaEngine.RejectLinks(gate);
            MediaEngine.RejectLinks(review.Output);
            NativeReviewMedia.ValidateOutput(review,input.File,tail,next);
            using var claim=new FileStream(gate,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
            using var source=File.OpenRead(input.File);
            using var old=File.OpenRead(review.Output);
            using var ending=File.OpenRead(tail);
            Require(old.Length==3888287240L&&await Store.RevisionSourceDigestAsync(source,ct)==input.Digest&&
                await Store.RevisionSourceDigestAsync(old,ct)==review.Digest,"源文件或旧测试片发生变化");
            void Confirm(){
                ct.ThrowIfCancellationRequested();
                Require(Current()&&tool==db.ConfiguredEncoder()&&folder==NativeReviewMedia.OutputFolder(uid),"工作区已变化");
            }
            Confirm();
            var request=new CutRequest(input.File,tail,next,0,null,25){AutoQuality=true,Revision=review,BeforeRevisionSave=Confirm};
            var result=await VideoCoverFrames.RenderRevisionAsync(request,tool,ct,new Feedback(),RuntimePaths.Database);
            Confirm();
            using var complete=File.OpenRead(result.Output);
            Require(complete.Length<old.Length&&result.Media.Width==1920&&result.Media.Height==1080&&result.Media.Audio&&
                Math.Abs(result.Media.Duration-5210.347)<0.25,"新测试片未通过体积或时长校验，保留旧片");
            db.SaveRevision(review,result,input.Digest);
            Require(db.NativeReviews(uid).Single(r=>r.Aid==post.Aid) is {} saved&&saved.Output==next&&saved.Digest==result.Sha256,
                "新修订登记失败");
            Log($"PASS 新旧字节 {old.Length} -> {complete.Length}，新片 {next}");
            return result;
        }
    }
}
