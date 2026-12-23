using Xuji.Core;

public static class BatchGuardTests {
    sealed class CancelProgress(CancellationTokenSource token):IProgress<int>{
        public void Report(int n){if(n==1)token.Cancel();}
    }
    public static async Task Run(string temp,string ffmpeg,Action<bool,string> check){
        const string show="Guard36";
        void Test(bool ok,string label)=>check(ok,"批量镜像守卫 · "+label);
        static bool Denied(Action action){
            try{action();return false;}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException){return true;}
        }
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=limit.Token;
        var root=Path.Combine(temp,"batch-guard-"+Guid.NewGuid().ToString("N"));
        string Folder(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
        var path=Path.Combine(Folder("state"),"offline.db");
        var media=Folder("media");
        async Task<string> Clip(string folder,string name,int hz){
            var file=Path.Combine(folder,name+".mp4");
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n",
                "-f","lavfi","-i","color=c=green:s=320x240:r=24",
                "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000","-t","1",
                "-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",file],ct);
            return file;
        }
        var tail=await Clip(media,"尾段",220);
        var a3=await Clip(media,show+"-S01E03-FSDM",330);
        // E04 has a signed-off digest in the local manifest but has not arrived in the media folder.
        var a4=await Clip(Folder("staging"),show+"-S01E04-FSDM",440);
        var b2=await Clip(media,show+"-S01E02-AniCh",520);
        var b3=await Clip(media,show+"-S01E03-AniCh",630);
        var b4=await Clip(media,show+"-S01E04-AniCh",740);
        var original=new[]{tail,a3,a4,b2,b3,b4}.ToDictionary(x=>x,MediaEngine.Hash);
        var primary=(await BatchAuthor.Prepare(show,1,"FSDM",[a3],ct)).Files.Single();
        var late=(await BatchAuthor.Prepare(show,1,"FSDM",[a4],ct)).Files.Single();
        var secondary=(await BatchAuthor.Prepare(show,1,"AniCh",[b2,b3,b4],ct)).Files;
        string Save(string name,params BatchFile[] extra){
            var file=Path.Combine(media,name+".json");
            BatchManifest.SaveNew(file,new(show,1,[..secondary,..extra]));
            return file;
        }
        var both=Save("两源",primary,late);
        var fallback=Save("备选");
        var bad=Save("错误摘要",primary with{Sha256=new string('0',64)});
        using var db=new Store(path);
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,"星港",1,"日本",2,"ok",[1,2,3,4],[1],[],[],[]);
        db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("FSDM",show,1,now);
        db.ConfigureEncoder(ffmpeg);
        db.SetPermission(show,"tracking",true);
        db.SetPermission(show,"download",true);
        db.ImportSourcePage("FSDM",show,1,"""[{"title":"星港","link":"https://fixture.invalid/detail/36"}]""");
        db.ImportSourcePage("AniCh",show,1,"""{"data":[{"id":36,"title":"星港"}]}""");
        foreach(var hit in db.SourceCandidates(show,1))db.BindSource(hit,true);
        SourceCandidate Hit(string source)=>db.SourceCandidates(show,1).Single(x=>x.Source==source);
        void Enclosures(string source,params int[] numbers){
            var data="<rss version='2.0'><channel><title>星港</title>"+string.Concat(numbers.Select(n=>
                $"<item><title>第{n}话</title><enclosure type='video/mp4' url='https://fixture.invalid/{source}/{n}.mp4'/></item>"))+
                "</channel></rss>";
            var report=db.ImportSourceEpisodes(Hit(source),data,true);
            if(report.Status!="ok"||report.Entries.Length!=numbers.Length)throw new InvalidDataException(report.Reason);
        }
        void Start(){
            if(!db.StartOffline(db.Control().Generation,false))throw new InvalidOperationException("隔离运行未启动。");
        }
        Task<MirrorBatch> Preview(string manifest,params int[] numbers)=>db.PreviewBatch(show,1,numbers,false,manifest,tail,ct);
        bool Clean()=>db.BatchHistoryRows().Length==0&&db.MirrorJobs().Length==0&&db.Intakes().Count==0;
        db.ImportSourceEpisodes(Hit("FSDM"),"""
            <html><body><h1>星港</h1><a href="/vodplay/Guard36-1-2.html">第2话</a></body></html>
            """,false);
        Enclosures("AniCh",2,3,4);
        Start();
        var observed=(await Preview(both,2)).Lines.Single();
        Test(db.SourceRoutes(show,1).Single(x=>x.Episode==2) is {Source:"FSDM",Attachment:false}&&
            observed.Offer.Route.Source=="AniCh"&&observed.Offer.Digest==original[b2]&&observed.Reason.Contains("仅观察")&&Clean(),
            "观察仍取优先源，只有独立许可附件才参与批量选片");
        db.Stop();
        Enclosures("FSDM",3,4);
        db.PinSource(show,1,"FSDM");
        Start();
        bool pinned=false;
        try{await Preview(fallback,3);}catch(InvalidOperationException){pinned=true;}
        Test(pinned&&db.SourceOptions(show,1).All(x=>x.Source=="FSDM")&&Clean(),"锁定来源清单缺项时禁止转备选");
        db.Stop();
        db.PinSource(show,1,"");
        Start();
        var missing=(await Preview(fallback,3)).Lines.Single();
        Test(missing.Offer.Route.Source=="AniCh"&&missing.Offer.Digest==original[b3]&&missing.Reason.Contains("无清单项"),
            "解除锁定后按清单可用性选择备选并标注原因");
        bool repeated=false;
        try{await Preview(both,3,3);}catch(InvalidOperationException){repeated=true;}
        Test(repeated&&Clean(),"两源都提供同一集不代表可以重复选集");
        bool wrong=false;
        try{await Preview(bad,3);}catch(InvalidDataException){wrong=true;}
        Test(wrong&&Clean(),"优先源摘要错误时即使备选完整也不改选");
        var before=await Preview(both,4,3);
        Test(before.Lines.Select(x=>x.Offer.Route.Episode).SequenceEqual([3,4])&&before.Lines[0].Offer.Digest==original[a3]&&
            before.Lines[1].Offer.Digest==original[b4]&&before.Lines[1].Reason.Contains("缺文件")&&Clean(),
            "优先源未到件时仅该集改选备源，逆序选择按集号展示");
        var arrived=Path.Combine(media,late.Name);
        File.Copy(a4,arrived);
        Test(Denied(()=>db.QueueBatch(before,false))&&Clean(),"预检后首选件到达导致选项变化，不静默换源或部分登记");
        var editable=Save("可变清单",primary,late);
        var stale=await Preview(editable,3,4);
        File.Copy(fallback,editable,true);
        Test(Denied(()=>db.QueueBatch(stale,false))&&Clean(),"预检后清单被替换，整批拒绝");
        var swapped=Save("错集",primary with{Episode=4},late with{Episode=3});
        bool mismatch=false;
        try{await Preview(swapped,3,4);}catch(InvalidDataException){mismatch=true;}
        Test(mismatch&&Clean(),"文件名与集号不一致时拒绝整条调换的内容及摘要");
        db.SetPermission(show,"upload",true);
        var revoked=await Preview(both,3,4);
        db.SetPermission(show,"upload",false);db.SetPermission(show,"upload",true);
        Test(Denied(()=>db.QueueBatch(revoked,true))&&Clean(),"模拟投稿撤权再开不复用旧预检");
        db.SetPermission(show,"upload",false);
        var plan=await Preview(both,3,4);
        foreach(var changed in new[]{arrived,tail}){
            var bytes=File.ReadAllBytes(changed);
            var badBytes=bytes.ToArray();badBytes[^1]^=1;
            File.WriteAllBytes(changed,badBytes);
            try{Test(Denied(()=>db.QueueBatch(plan,false))&&Clean(),
                (changed==tail?"片尾":"第二集")+"预检后等长变化，整批不入库");}
            finally{File.WriteAllBytes(changed,bytes);}
        }
        using(var stop=new CancellationTokenSource()){
            bool cancelled=false;
            try{db.QueueBatch(plan,false,stop.Token,new CancelProgress(stop));}catch(OperationCanceledException){cancelled=true;}
            Test(cancelled&&Clean(),"交接前复验第一集后取消，整批未登记");
        }
        Test(plan.Lines.Select(x=>x.Offer.Digest).SequenceEqual([original[a3],original[a4]])&&
            Denied(()=>db.QueueBatch(plan with{Lines=[plan.Lines[0]]},false))&&
            Denied(()=>db.QueueMirror(plan.Lines[0].Offer,false))&&Denied(()=>db.QueueBatch(plan,true))&&Clean(),
            "不允许拆分已核准清单，也不允许越权模拟投递");
        using(var other=new Store(path)){
            var route=other.SourceRoutes(show,1).Single(x=>x.Episode==4);
            var occupied=other.QueueMirror(await other.PreviewMirror(route,arrived,tail,ct),false);
            var events=other.Events().Count(x=>x.Kind=="MIRROR_QUEUE");
            Test(Denied(()=>db.QueueBatch(plan,false))&&other.MirrorJobs().Single().Id==occupied&&
                 other.BatchHistoryRows().Length==0&&other.Events().Count(x=>x.Kind=="MIRROR_QUEUE")==events&&
                 !other.Events().Any(x=>x.Kind=="MIRROR_BATCH"),
                 "第二集被另一连接占用，第一集预约、事件和批次同事务回滚");
            if(!other.CancelMirror(occupied))throw new InvalidOperationException("占用项撤销失败。");
            var first=db.QueueBatch(await Preview(both,3,4),false);
            Test(other.CancelBatch(first)==2&&db.CancelBatch(first)==0&&db.BatchHistoryRows().Single().Jobs.All(x=>x.State=="已撤销"),
                "跨连接撤销整批只生效一次，明细保留");
        }
        var next=db.QueueBatch(await Preview(both,3,4),false);
        using(var reopened=new Store(path)){
            var history=reopened.BatchHistoryRows();
            Test(history.Length==2&&history[0].Id==next&&history[0].Jobs.Length==2&&history[0].Jobs.All(x=>x.State=="等待")&&
                 history[1].Jobs.All(x=>x.State=="已撤销")&&reopened.CancelMirror(history[0].Jobs[0].Id)&&reopened.CancelBatch(next)==1,
                "再次预检可重排，重开保留新旧批次；先单集撤销再整批只影响余项");
        }
        db.Stop();
        Test(original.All(x=>MediaEngine.Hash(x.Key)==x.Value)&&MediaEngine.Hash(arrived)==original[a4]&&
            db.Intakes().Count==0&&db.Submissions().Count==0&&db.MirrorJobs().All(x=>x.State=="已撤销"),
            "批量核准与撤销全程未改动任何样片、未收件或投稿");
    }
}
