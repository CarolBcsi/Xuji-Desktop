using Microsoft.Data.Sqlite;
using Xuji.Core;

static partial class Program {
    static async Task PublishQuality(string ffmpeg){
        string name="XujiPublishQuality-"+Guid.NewGuid().ToString("N");
        var folder=Directory.CreateDirectory(Path.Combine(@"E:\",name));
        RuntimePaths.TestDirectory=folder.FullName;
        try{
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
            await CheckPublishQuality(ffmpeg,timeout.Token);
        }finally{
            RuntimePaths.TestDirectory=null;
            SqliteConnection.ClearAllPools();
            if(folder.Parent?.FullName==@"E:\"&&folder.Name==name&&!folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                folder.Delete(true);
        }
    }

    static async Task CheckPublishQuality(string ffmpeg,CancellationToken ct){
        var engine=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
        async Task<string> Clip(string name,string size){
            var path=Path.Combine(RuntimePaths.Data,name+".mp4");
            await MediaEngine.Run(ffmpeg,["-v","error","-n","-f","lavfi","-i",$"testsrc2=size={size}:rate=24",
                "-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t","1","-pix_fmt","yuv420p",
                "-c:v","libx264","-preset","ultrafast","-crf","16","-c:a","aac",path],ct);
            return path;
        }
        var sd=await Clip("720p","1280x720");
        var hd=await Clip("1080p","1920x1080");
        var source=await Clip("original","1920x1080");
        var enlarged=Path.Combine(RuntimePaths.Data,"enlarged.mp4");
        await MediaEngine.Run(ffmpeg,["-v","error","-n","-i",sd,"-vf","scale=1920:1080",
            "-c:v","libx264","-preset","ultrafast","-crf","16","-c:a","copy",enlarged],ct);
        Assert((await engine.Probe(sd,ct)).Height==720&&(await engine.Probe(hd,ct)).Height==1080,"fixture dimensions");
        var database=RuntimePaths.Database;
        using var db=new Store(database);
        db.UpsertLibraryShow("test",Show,Show,[],"72");
        db.SaveBangumiCalendar([new(100,Show,Show,3,2026)]);
        db.BindBangumi("test",100);
        foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission("test",permission,true);
        db.ConfigureEncoder(ffmpeg);
        async Task Local(string input,string output,bool allowed){
            var raw=new FileInfo(input);
            var entry=new LocalQueueEntry(new("test",1,input,raw.Length,raw.LastWriteTimeUtc),100,1,72,Show,output,Label(1),"新增","简中");
            var item=new CreatorQueueItem(1,"72",Show,1,entry.Title,output,"done","pending",false,false,false,false,null,true);
            var proof=db.LocalProof(entry,item,new(output,"fixture","","fixture",await engine.Probe(output,ct)));
            using var stream=File.OpenRead(output);
            try{
                await db.RequirePublishQualityAsync(item with{Fresh=proof},ct);
                Assert(allowed,"local low-resolution clip allowed");
            }catch(InvalidDataException error)when(!allowed&&error.Message.Contains("1080p")){}
        }
        await Local(sd,enlarged,false);
        await Local(source,sd,false);
        await Local(source,hd,true);
        Console.WriteLine("PASS 本地队列原片及成片均检查，拒绝低清原片放大，允许 1080p");
        using var fixture=new Fixture{Created=1};
        using var creator=new NativeCreator(fixture,fixture);
        await creator.RestoreRemembered(new Profile(),ct);
        var directory=await creator.Sync(null,ct);
        await creator.LoadCategories(ct);
        var category=creator.Categories.Single();
        var original=new NativePost(99,72,1,Label(1),"old",0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(original);
        var old=db.AdvancePost(original,"已受理",88,Code(88));
        db.ObserveReviews(99,directory with{Videos=[new(88,Code(88),Label(1),0,"公开")]});
        db.ObserveReviews(99,directory with{Videos=[new(88,Code(88),Label(1),-2,"退回")]});
        async Task Publish(string output,string? raw,int w,int h,string? failure){
            var digest=MediaEngine.Hash(output);
            db.SaveRevision(db.NativeReviews(99).Single(),new(output,digest,await engine.Probe(output,ct)){
                Source=raw,SourceWidth=w,SourceHeight=h
            });
            var row=db.NativeReviews(99).Single();
            var item=new CreatorQueueItem(0,"72",Show,1,row.Title,output,"done","pending",false,false,false,false,null,true){Revision=row};
            using var expected=File.OpenRead(output);
            fixture.Source=expected;
            try{
                var submit=creator.PrepareSubmission(item,category,digest,true,"");
                var post=await submit.SubmitAsync(database,new Progress<NativeProgress>(),ct,Artwork);
                Assert(failure==null&&post.Stage=="已受理"&&fixture.Starts==1&&fixture.Submits==1,"expected rejection before preupload: "+failure);
                Console.WriteLine("PASS 1080p 原片及成片允许一次模拟投稿");
                var accepted=db.AdvancePost(post,"已公开入集并核序");
                var live=new CreatorDirectory(DateTimeOffset.UtcNow,[new(88,Code(88),Label(1),-2,"退回"),
                    new(post.Aid,post.Bvid,post.Title,0,"公开")],[new(72,Title,0,1,[post.Aid],true)],1);
                db.ObserveReviews(99,live);
                var linked=NativeReplacementCleanup.Preview(db,99,live).Single();
                Assert(linked.Ready&&linked.Original==old&&linked.Replacement==accepted,"replacement receipt: "+linked.Blocked);
                Console.WriteLine("PASS 模拟投稿的新回执精确关联同账号、同番季集的退回原稿");
            }catch(InvalidDataException error)when(failure!=null){
                Assert(error.Message.Contains("1080p")&&fixture.Starts==0&&fixture.Submits==0&&
                    db.NativePosts(99).Single()==old&&db.NativeReviews(99).Single()==row,"wrong rejection: "+error.Message);
                Console.WriteLine("PASS "+failure+"，未传输、未替换原回执");
            }
        }
        await Publish(sd,source,1920,1080,"拒绝 720p 成片");
        await Publish(enlarged,sd,1280,720,"拒绝由 720p 原片放大的成片");
        await Publish(enlarged,source,1280,720,"拒绝出片后原片被替换而原始记录低清的成片");
        await Publish(hd,sd,1920,1080,"按实际原片拒绝与记录不符的低清文件");
        await Publish(hd,null,0,0,"缺少原片凭据的旧修订须重新核验");
        await Publish(hd,source,1920,1080,null);
    }
}
