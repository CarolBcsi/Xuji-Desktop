using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

// Offline fixtures only. Generate the media on the isolated test drive.
static class LibraryCaptionTests {
    const string Show="星港",Id="90312";
    sealed record Saved(DiscoveryEpisode? Gap,int Subject,SourceRoute? Route,string? Source,string? Digest,long Size,string? Line);

    internal static async Task Run(Action<bool,string> check,string encoder,CancellationToken ct){
        string temp=Path.GetTempPath();
        if(!temp.StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))temp=@"E:\";
        string home=Directory.CreateDirectory(Path.Combine(temp,"Xuji-Captions-"+Guid.NewGuid().ToString("N"))).FullName;
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(home,"state")).FullName;
        using var store=new Store(RuntimePaths.Database);
        store.ConfigureEncoder(encoder);
        store.UpsertLibraryShow(Id,Show,Show,[],"72");
        store.SaveBangumiCalendar([new(100,Show,Show,3,2026)]);
        store.BindBangumi(Id,100);
        foreach(var permission in new[]{"tracking","download","upload"})store.SetPermission(Id,permission,true);
        var dirs=new MediaFolders(Path.Combine(home,"原片"),Path.Combine(home,"成片"));
        MediaLibraryPaths.Save(store,MediaLibraryPaths.ReadForEdit(),dirs);
        Directory.CreateDirectory(Path.Combine(dirs.Download,Show));
        string raw=MediaLibraryPaths.EpisodePath(dirs.Download,Show,2);
        string sidecar=raw+".download.json";
        async Task Clip(string path,string size,int seconds,int tone){
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await MediaEngine.Run(encoder,["-nostdin","-v","error","-n","-f","lavfi","-i",$"testsrc2=size={size}:rate=24",
                "-f","lavfi","-i",$"sine=frequency={tone}:sample_rate=48000","-t",seconds.ToString(),
                ..NvencPipeline.Encode(16),"-c:a","aac","-ac","2",path],ct);
        }
        await Clip(raw,"1920x1080",4,430);
        var account=new CreatorDirectory(DateTimeOffset.UtcNow,
            [new(1,"BV1234567801","第1话『星港』【简中字幕】",0,""),new(3,"BV1234567803","第3话『星港』【简中字幕】",0,"")],
            [new(72,"全12集【星港】【简中字幕】周三更新",0,2,[1,3],true)],1);
        NativeQueuePlan Build()=>NativeLibraryQueue.Build(store,account,99,ct);
        bool Caption(string text){
            var item=Build().Pending.Single();
            return item.Caption==text&&item.Title.Contains("【简中字幕】")==(text=="简中");
        }
        bool Held(){
            var plan=Build();
            return plan.Held==1&&plan.Pending.Length==0&&plan.Snapshot.Queue.Items.Length==0;
        }
        const string url="https://www.fsdm03.com/vodplay/90312-1-2.html";
        string Side(string page=url,string? output=null,string title=Show,double seconds=1440,bool ok=true,
            string state="downloaded-validated")=>JsonSerializer.Serialize(new{
                ok,status=state,title,output=output??raw,playUrl=page,media=new{duration=seconds}
            });
        void Write(string text)=>File.WriteAllText(sidecar,text);
        check(Caption("未知"),"仅有前后集简中标题不自动推断");
        Write(Side());
        check(Caption("简中"),"同剧、同集、同路径的番薯本地凭据恢复简中标题");
        var rules=PlaybackLineBlocklist.Read();
        PlaybackLineBlocklist.Save(rules,[..rules,new("FSDM","线路1","仅本次隔离测试")]);
        check(Held(),"番薯本地凭据不能绕过线路黑名单");
        PlaybackLineBlocklist.Save(PlaybackLineBlocklist.Read(),rules);
        foreach(var (bad,reason) in new (string,string)[]{
            (Side(url.Replace("-2.html","-3.html")),"错集"),(Side(url.Replace("90312","90311")),"错作品编号"),
            (Side(output:raw+".old"),"错文件"),(Side(title:"星港 第二季"),"错标题"),
            (Side(url.Replace("www.fsdm03.com","example.org")),"非原站"),(Side(url+"?extra=1"),"额外参数"),
            (Side(url.Replace("/vodplay/","/other/../vodplay/")),"跳转目录"),
            (Side(url.Replace("-1-","-0-")),"无效线路"),(Side(seconds:0),"无效时长"),(Side(ok:false),"未成功"),
            (Side(state:"pending"),"未验证"),("{\"ok\":true","JSON 截断"),(Side().Replace("\"ok\":true","\"ok\":false,\"ok\":true"),"重复字段"),
            (Side().Replace("\"duration\":1440","\"duration\":\"1440\""),"时长字段损坏"),(new string(' ',17000)+Side(),"文件过大")
        }){
            Write(bad);
            check(Caption("未知"),"番薯旁证不采信 · "+reason);
        }
        Write(Side());
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=RuntimePaths.Database,Pooling=false}.ToString());
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            CREATE TABLE IF NOT EXISTS watch_play(show TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
                receipt TEXT NOT NULL,intake INTEGER UNIQUE,PRIMARY KEY(show,season,episode));
            """;
        cmd.ExecuteNonQuery();
        cmd.CommandText="INSERT OR REPLACE INTO watch_play(show,season,episode,receipt) VALUES($id,1,2,$receipt)";
        cmd.Parameters.AddWithValue("$id",Id);
        var receipt=cmd.Parameters.Add("$receipt",SqliteType.Text);
        void SaveText(string text){receipt.Value=text;cmd.ExecuteNonQuery();}
        void Save(Saved saved)=>SaveText(JsonSerializer.Serialize(saved));
        var gap=new DiscoveryEpisode("AniCh",Id,1,2,"日历接力",DateTimeOffset.UtcNow);
        var route=new SourceRoute(Id,1,2,"AniCh","AniCh",Show,"r1",1,false){Original=2,Line="AniCh · 仅选简中（逐集待核）"};
        var good=new Saved(gap,100,route,raw,new string('A',64),new FileInfo(raw).Length,"AniCh #1 · 简中");
        Save(good with{Gap=gap with{Site="FSDM"},Route=route with{Source="FSDM",Provider="原站 FSDM",Line="线路1"},Line="线路1"});
        Write("{");
        check(Caption("简中"),"番薯本机收件记录独立于旧旁证，按来源默认简中");
        Write(Side());
        Save(good);
        check(Caption("简中"),"本地收件记录采用实际简中线路");
        Save(good with{Line="线路 5 · 繁中"});
        check(Caption("繁中"),"实际繁中线路优先于旧番薯旁证");
        Save(good with{Line="线路 5"});
        check(Caption("未知"),"AniCh 仅有推荐文字而实际线路未标时不声明简中");
        foreach(var (saved,reason) in new (Saved,string)[]{
            (good with{Source=raw+".old"},"路径变化"),(good with{Size=0},"大小变化"),
            (good with{Subject=101},"日历归属变化"),(good with{Route=route with{Episode=3}},"路线集号变化"),
            (good with{Gap=gap with{Episode=3}},"收件集号变化"),(good with{Gap=gap with{Site="FSDM"}},"来源变化"),
            (good with{Route=null},"缺路线"),(good with{Source=null},"缺路径"),(good with{Line=null},"缺线路"),
            (good with{Gap=null},"缺收件归属"),(good with{Digest="broken"},"损坏指纹")
        }){
            Save(saved);
            check(Held(),"收件凭据不符时只暂缓本集，不退回旧旁证 · "+reason);
        }
        SaveText("{");
        check(Held(),"收件 JSON 损坏时不会中断排片");
        string other=MediaLibraryPaths.EpisodePath(dirs.Download,Show,4);
        using(var sample=File.Open(other,FileMode.CreateNew,FileAccess.Write))sample.SetLength(1048576);
        var mixed=Build();
        check(mixed.Held==1&&mixed.Pending is [{Raw.Episode:4}],"一集损坏不会移除其他集");
        File.Delete(other);
        SaveText("null");
        check(Held(),"空收件值不回退旧旁证");
        SaveText(JsonSerializer.Serialize(good).Replace("\"Subject\":100","\"Subject\":110,\"Subject\":100"));
        check(Held(),"重复收件字段不采信");
        Save(good);
        string low=MediaLibraryPaths.EpisodePath(dirs.Download,Show,5);
        string broken=MediaLibraryPaths.EpisodePath(dirs.Download,Show,6);
        await Clip(low,"1280x720",4,320);
        File.Copy(raw,other);
        using(var sample=File.Open(broken,FileMode.CreateNew,FileAccess.Write))sample.SetLength(1048576);
        var scan=Build();
        check(scan.Pending.Length==4&&!LocalProgrammeQuality.TryGet(raw,out _,out _),"轻量队列刷新没有探测整库");
        var filtered=await scan.PreflightAsync(encoder,PriorityMode.Normal,false,null,ct);
        check(filtered.Next(PriorityMode.Normal,false)?.Raw.Episode==4&&filtered.Held==2&&
            filtered.Notes.Any(x=>x.Contains("第 5 集")&&x.Contains("1280×720"))&&
            filtered.Notes.Any(x=>x.Contains("第 6 集")&&x.Contains("损坏")),"坏片和 720p 分别暂缓，继续选择下一集 1080p");
        check(LocalProgrammeQuality.KnownLow(low)&&LocalProgrammeQuality.TryGet(other,out int w,out int h)&&
            w==1920&&h==1080&&!LocalProgrammeQuality.TryGet(raw,out _,out _),"找到首个合格候选后不再探测后续原片");
        check(Build().Pending.Length==2&&Build().Held==2,"重新排片不反复领取同一坏片");
        File.Delete(low);
        File.Copy(raw,low);
        check(!LocalProgrammeQuality.KnownLow(low)&&
            (await Build().PreflightAsync(encoder,PriorityMode.Normal,false,null,ct)).Next(PriorityMode.Normal,false)?.Raw.Episode==5,
            "同一路径换成高清文件后重新测量，恢复本集");
        File.Delete(other);File.Delete(low);File.Delete(broken);
        string output=Build().Pending.Single().Output;
        string tail=Path.Combine(home,"片尾","短片尾.mp4");
        await Clip(tail,"1920x1080",2,600);
        var evidence=await LocalEpisodeRender.PrepareAsync(raw,output,encoder,tail,null,ct,()=>ct.ThrowIfCancellationRequested());
        good=good with{Digest=evidence.SourceHash};
        Save(good);
        var stamp=Path.Combine(dirs.Output,".序集工作区","本地排片",Show,"E002.json");
        var receiptText=File.ReadAllText(stamp);
        File.WriteAllText(stamp,receiptText.Replace("\"Width\":1920","\"Width\":1280").Replace("\"Height\":1080","\"Height\":720"));
        check(Held()&&Build().Notes.Any(x=>x.Contains("1280×720")),"历史低清成片凭据不交付，注明分辨率");
        File.WriteAllText(stamp,receiptText);
        var ready=Build().Snapshot.Queue.Items.Single();
        var proof=ready.Fresh!;
        check(ready.Title.Contains("【简中字幕】")&&proof.Caption=="简中","本地队列和出片凭据保留实际线路字幕");
        Save(good with{Digest=evidence.OutputHash});
        check(Held()&&!proof.Verify(ct),"收件指纹与原片出片依据不一致时，排片和提交前均拒绝");
        Save(good with{Line="线路 2 · 繁中"});
        check(!proof.Verify(ct),"提交前线路字幕变化时旧凭据失效");
        Save(good);
        var sync=new BlockedUiContext();
        bool verified=false;
        Exception? failure=null;
        var thread=new Thread(()=>{
            SynchronizationContext.SetSynchronizationContext(sync);
            try{verified=proof.Verify(ct);}
            catch(Exception ex){failure=ex;}
        }){IsBackground=true};
        if(OperatingSystem.IsWindows())thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        check(thread.Join(TimeSpan.FromSeconds(10))&&failure==null&&verified&&sync.Posts==0,
            "STA 界面线程同步复核原片和成片，未等待本线程回调");
        check(store.Control().Intent=="stopped"&&store.NativePosts(99).Length==0,"仅操作隔离库，未启动任务或产生投稿回执");
        File.Delete(output);
        File.Delete(raw);
        File.Delete(tail);
    }

    // Model a dispatcher blocked by GetResult. A continuation posted back to
    // the caller could never run. The timeout keeps this regression bounded.
    sealed class BlockedUiContext:SynchronizationContext {
        internal int Posts;
        public override void Post(SendOrPostCallback callback,object? state)=>Interlocked.Increment(ref Posts);
    }
}
