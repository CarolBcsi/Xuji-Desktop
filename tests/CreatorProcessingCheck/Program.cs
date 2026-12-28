using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;
using static Fake;

internal static partial class Program {
    const string Name="inspect_creator_processing";
    const BindingFlags Flags=BindingFlags.NonPublic|BindingFlags.Instance;
    static readonly DirectoryVideo Target=new(Aid,Bv,Title,-60,"转码中");
    static int passed;
    static void Check(bool ok,string description){
        if(!ok)throw new Exception(description);
        Console.WriteLine($"PASS {++passed}  {description}");
    }
    static async Task Invalid(Func<Task> action,string description){
        try{await action();}
        catch(Exception e)when(e is InvalidDataException or ArgumentException or OperationCanceledException){
            Check(true,description);return;
        }
        throw new Exception(description);
    }
    static void Assign(NativeCreator creator,string name,object? value)=>
        typeof(NativeCreator).GetProperty(name)!.SetValue(creator,value);
    static CreatorDirectory Data()=>new(DateTimeOffset.UtcNow,[Target],[],1);
    static NativeCreator Active(Fake remote,FakeTime? clock=null){
        var c=new NativeCreator(remote,remote){ProcessingTime=clock??TimeProvider.System};
        Assign(c,"Account",new NativeIdentity(Uid,"离线-SENSITIVE"));
        Assign(c,"Directory",Data());
        return c;
    }
    static JsonElement Json(object value)=>JsonSerializer.SerializeToElement(value,JsonSerializerOptions.Web);

    [STAThread]static void Main(string[] args){
        if(!Path.GetTempPath().StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))throw new Exception("请在 E 盘运行隔离测试");
        var root=Directory.CreateTempSubdirectory("Xuji-Processing-");
        RuntimePaths.TestDirectory=root.FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        try{
            app.Resources.MergedDictionaries.Add(new ResourceDictionary{
                Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            var run=Run(args);
            var frame=new DispatcherFrame();
            run.ContinueWith(_=>app.Dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            run.GetAwaiter().GetResult();
            Console.WriteLine($"PASS {passed} 项，隔离 WPF、临时账号数据库、模拟 HTTP，未连接平台。");
        }finally{
            app.Shutdown();
            RuntimePaths.TestDirectory=null;
            SqliteConnection.ClearAllPools();
            if(root.Parent?.FullName.TrimEnd('\\')==Path.GetTempPath().TrimEnd('\\')&&
               root.Name.StartsWith("Xuji-Processing-",StringComparison.Ordinal)&&!root.Attributes.HasFlag(FileAttributes.ReparsePoint))
                root.Delete(true);
        }
    }
    static async Task Run(string[] args){
        using var db=new Store(RuntimePaths.Database);
        var remote=new Fake();
        var time=new FakeTime();
        using(var creator=Active(remote,time)){
            var result=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>creator.InspectProcessingAsync(Aid,1,801,default)));
            var first=result.First();
            Check(remote.Reads.Count==4&&result.Count(x=>x.Cached&&x.DetailCached)==3,"同页同 CID 并发读取只发四次必要请求");
            Check(first is {Total:21,HasMore:true,ArchiveCid:800,Audit:{State:1,Archive:2,Business:1}}&&
                first.Parts.Length==20&&first.Parts.First().Index==1&&first.Parts.Last().Index==20,"核实原稿、分 P 索引和审核阶段");
            Check(first.Detail?.Resolutions is [{Percent:100},{Percent:52,Estimated:false},{Percent:33,Estimated:true},
                {Percent:null,Failure:"编解码异常"},{Format:"其他清晰度",Status:"unknown"}],"清晰度、明确百分比和时间估计分别处理，未知不猜测");
            var data=Json(first).GetRawText();
            Check(!data.Contains("SENSITIVE")&&!data.Contains("https")&&!data.Contains("example.org")&&!data.Contains("token"),
                "不回显账号、原始提示、地址或凭据");
            await Invalid(()=>creator.InspectProcessingAsync(Aid,1,821,default),"其他页 CID 不触发越页查询");
            await Invalid(()=>creator.InspectProcessingAsync(123,1,null,default),"陌生稿件不触发联网");
            Check(remote.Reads.Count==4,"被拒绝的查询没有产生额外网络请求");
            time.Advance(2);
            var second=await creator.InspectProcessingAsync(Aid,2,null,default);
            Check(second is {HasMore:false,Parts:[{Index:21,Cid:821}],Detail:null}&&remote.Reads.Count==7,
                "只读所选分页，不向所有 CID 扇出请求");
            time.Advance(3);remote.WrongCid=810;
            var wrong=await creator.InspectProcessingAsync(Aid,2,821,default);
            Check(wrong is {Detail:null,DetailIssue:not null,Audit:not null}&&remote.Reads.Count==8,
                "选中 CID 与响应不符，保留已核实列表，不显示错 P 详情");
            remote.WrongCid=null;time.Advance(30);remote.AuditCode=-400;
            var partial=await creator.InspectProcessingAsync(Aid,1,null,default);
            Check(!partial.Cached&&partial.Audit==null&&partial.Parts.Length==20,"缓存到期后重读，审核不可用时保留分 P");
            Assign(creator,"Directory",Data() with{Captured=DateTimeOffset.UtcNow.AddHours(-1)});
            await Invalid(()=>creator.InspectProcessingAsync(Aid,1,null,default),"过期目录不能复用现有缓存");
        }
        var foreign=new Fake{Owner=9991};
        using(var creator=Active(foreign)){
            await Invalid(()=>creator.InspectProcessingAsync(Aid,1,null,default),"账号错误时终止查稿");
            Check(foreign.Reads.Count==1,"归属不符不查询审核、分 P 或清晰度");
        }
        var changed=new Fake();
        using(var creator=Active(changed)){
            changed.During=_=>{Assign(creator,"Account",new NativeIdentity(77,"新登录"));return Task.CompletedTask;};
            await Invalid(()=>creator.InspectProcessingAsync(Aid,1,null,default),"读取中切换账户立即丢弃旧响应");
            Check(changed.Reads.Count==1,"账号切换没有其他读取");
        }
        var rate=new Fake{Status=429};
        using(var creator=Active(rate,time)){
            await Invalid(()=>creator.InspectProcessingAsync(Aid,1,null,default),"平台限频停止详情读取");
            time.Advance(1850);
            await Invalid(()=>creator.InspectProcessingAsync(Aid,1,null,default),"遵守比本机等待更久的 Retry-After");
            Check(rate.Reads.Count==1,"平台要求暂缓时不自动重试");
        }
        var malformed=Json(new{page=new{total=2,pn=1,ps=20},videos=new[]{new{index=1,cid=88},new{index=2,cid=88}}});
        await Invalid(()=>Task.FromResult(ProcessingData.Parts(malformed,Target,Uid,1)),"同页重复 CID 拒绝");
        var detail=ProcessingData.Detail(Json(new{cid=55,transcode_list=new object[]{
            new{resolution="1080P",status="processing",start_time=50,estimated_time=50,time_now=50},
            new{resolution="4K",status="processing",progress=100},
            new{resolution="4K",status="processing",progress=-2}
        }}),Target,Uid,55);
        Check(detail.Resolutions is [{Percent:null},{Percent:99},{Percent:null}],"无有效时间不估算，转码中不报 100%");
        string[] names=["360P 流畅","480P 标清","720P 准高清","720P 高清","1080P 高清","1080P 高码率","1080P 60帧","4K 超高清","杜比视界"];
        var labels=ProcessingData.Detail(Json(new{cid=55,transcode_list=names.Append("360P 流畅 SENSITIVE")
            .Select(x=>new{resolution=x,status="success"})}),Target,Uid,55);
        Check(labels.Resolutions.Select(r=>r.Format).SequenceEqual(names.Append("其他清晰度")),
            "工作台显示平台标准清晰度文字，含额外私密内容的名称只显示通用标签");
        await Pending(db,args);
        await Workspace(args);
        await OwnerChecks(db);
    }

    static async Task Pending(Store db,string[] args){
        var t=new NativePost(Uid,72,8,Title,"8".PadLeft(64,'0'),0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(t);
        db.AdvancePost(db.AdvancePost(t,"提交待核"),"已受理",Aid,Bv);
        var saved=db.NativePosts(Uid).Single();
        var row=new NativeReview(Uid,72,8,Aid,Bv,Title,0,false,NativeReview.First,"审核退回",
            @"E:\SENSITIVE\result.mp4","C".PadLeft(64,'0')){Input=new(@"E:\SENSITIVE\video.mkv",1920,1080,"A".PadLeft(64,'0'))};
        typeof(Store).GetMethod("WriteReview",Flags)!.Invoke(db,[row]);
        var pending=db.BeginOriginalEdit(saved,row,801,800);
        var evidence=new NativeArchiveReadback(Uid,Aid,Bv,Title,-60,"转码中","",1,605,800,1,1,false,true){OwnerConfirmed=true};
        var http=new Fake{Total=1};
        using var creator=Active(http);
        var report=await creator.InspectProcessingAsync(Aid,1,801,default,evidence);
        var receipt=pending.PendingEdit!;
        Check(http.Reads.Count==3&&http.Reads.All(p=>!p.EndsWith("archive/view"))&&report is {ArchiveCid:800,Detail:{Cid:801}},
              "编辑待核复用同账号刚取得的原稿，不再读取原稿或全部账号目录");
        var panel=new CreatorProcessingPanel(Aid,Bv,Title,async(aid,page,cid,ct)=>{
            var data=await creator.InspectProcessingAsync(aid,page,cid,ct);
            return data with{PendingEditObservation=Store.DescribeProcessing(data,receipt)};
        },CreatorWorkspace.ProcessingError,()=>{}){FontFamily=new FontFamily("Microsoft YaHei UI"),FontSize=14,UseLayoutRounding=true};
        await panel.Load(1,null);
        Check(panel.Last is {Total:1,Detail.Cid:801,ArchiveCid:800}&&
            panel.Last.PendingEditObservation?.EndsWith("仍需原稿回读确认")==true&&http.Reads.Count==3,
            "单 P 已匹配编辑目标，界面仍显示原稿待回读，不重复联网");
        if(args.Length>0)Picture(panel,args[0],"processing-original",570,332);
        await OldResponse(report);
        Check(db.ProcessingPending(Uid,Target)==receipt&&db.RecordProcessingObservation(Uid,Target,receipt,report)&&
            !db.RecordProcessingObservation(Uid,Target,receipt,report)&&db.Events().Count(x=>x.Kind=="NATIVE_EDIT_PROCESSING")==1,
            "待核进度只保存一次脱敏观察，不重复刷屏");
        Check(!db.MatchOriginalEdit(saved,pending,evidence)&&db.NativeReviews(Uid).Single()==pending&&!receipt.Accepted&&
              db.NativePosts(Uid).Single()==saved,"转码分 P 匹配不能替代新 CID 原稿回读或提交受理");
        var stale=new Fake{Total=1};
        using var other=Active(stale);
        await Invalid(()=>other.InspectProcessingAsync(Aid,1,801,default,evidence with{OwnerConfirmed=false}),
            "未经核实的原稿不能为额外请求授权");
        Check(stale.Reads.Count==0,"身份不足时零操作");
        Legacy(db,pending,report);
        await Automatic(db,pending,saved);
    }

    static async Task OldResponse(ProcessingReport latest){
        var old=new TaskCompletionSource<ProcessingReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed=new TaskCompletionSource<ProcessingReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        int count=0;
        Task<ProcessingReport> Response(long aid,int page,long? cid,CancellationToken ct)=>++count switch{
            1=>old.Task,2=>Task.FromResult(latest with{Detail=null}),3=>Task.FromResult(latest),
            4=>delayed.Task,_=>throw new InvalidOperationException("意外的二次请求")
        };
        var pane=new CreatorProcessingPanel(Aid,Bv,Title,Response,CreatorWorkspace.ProcessingError,()=>{});
        var stale=pane.Load(1,null);
        await pane.Load(1,null);
        old.SetResult(latest with{ArchiveState=-2,ArchiveCid=777});
        await stale;
        Check(count==3&&pane.Last==latest,"旧的分 P 列表迟到不会覆盖当前页面或再次查清晰度");
        var changed=pane.Load(1,801);
        pane.Cancel();
        delayed.SetResult(latest with{ArchiveState=-4});
        await changed;
        Check(count==4&&pane.Last==latest,"返回稿件后丢弃迟到的转码详情");
    }

    static void Legacy(Store db,NativeReview row,ProcessingReport report){
        void Save(NativeReview item)=>typeof(Store).GetMethod("WriteReview",Flags)!.Invoke(db,[item]);
        var pending=row.PendingEdit! with{BeforeCid=null,PayloadRevision=0};
        var traffic=new NativeTrafficEdit(Uid,Aid,Bv,row.Collection,row.Episode,row.Digest,800,1965,5144,
            NativeTrafficEdit.Editing,pending.Sent.AddMinutes(-4));
        var legacy=row with{Edit=traffic,PendingEdit=pending};
        var original=report with{Parts=[new(1,800,2)],Detail=null};
        try{
            Save(legacy);
            Check(db.ProcessingPending(Uid,Target,out var prior)==pending&&prior==800&&
                Store.DescribeProcessing(original,pending,prior).Contains("仍显示原视频"),
                "旧版流量稿的原 CID 从同稿修订证据读取，不改写旧回执");
            Check(db.RecordProcessingObservation(Uid,Target,pending,original)&&
                db.Events().Any(e=>e.Kind=="NATIVE_EDIT_PROCESSING"&&e.Detail.Contains("仍显示原视频"))&&
                db.NativeReviews(Uid).Single()==legacy,"在旧 CID 上完成转码只更新观察，不算换片成功");
            foreach(var other in new[]{traffic with{Aid=Aid+1},traffic with{Owner=Uid+1},traffic with{BeforeCid=pending.Cid},
                traffic with{FirstDigest=new string('9',64)},traffic with{Started=pending.Sent.AddSeconds(1)}}){
                Save(legacy with{Edit=other});
                Check(db.ProcessingPending(Uid,Target,out var invalid)==pending&&invalid==null,
                    "其他稿件、账号、CID、成片或时间的证据不能用于识别原视频");
            }
        }finally{Save(row);}
    }

    static async Task Automatic(Store db,NativeReview row,NativePost saved){
        const BindingFlags fields=Flags|BindingFlags.Public;
        static void Set(object obj,string key,object? value)=>obj.GetType().GetField(key,fields)!.SetValue(obj,value);
        static T Get<T>(object obj,string key)=>(T)obj.GetType().GetField(key,fields)!.GetValue(obj)!;
        var host=(MainWindow)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        var board=new SourceWorkspace();
        var watch=Get<object>(board,"watch");
        using var accepting=new CancellationTokenSource();
        using var cycle=new CancellationTokenSource();
        Set(host,"SourceHost",new ContentControl{Content=board});
        Set(watch,"accepting",accepting);Set(watch,"cycle",cycle);Set(watch,"joined",true);
        var clock=new FakeTime();
        var blocked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var http=new Fake{Total=1,AuditCode=-400,DuringParts=ct=>blocked.Task.WaitAsync(ct)};
        using var creator=Active(http,clock);
        var pane=new CreatorWorkspace();
        try{
            var observations=db.Events().Count(e=>e.Kind=="NATIVE_EDIT_PROCESSING");
            db.UpsertLibraryShow("statusfixture","星港","星港",[],"72");
            db.SaveBangumiCalendar([new BangumiEntry(501,"星港","星港",1,2026)]);
            db.BindBangumi("statusfixture",501);
            foreach(string setting in new[]{"tracking","download","upload"})db.SetPermission("statusfixture",setting,true);
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();
            var grant=NativeAutoSlot.Arm(db,Uid,null,true,DateTimeOffset.UtcNow,true);
            Set(pane,"client",creator);pane.AttachFlow(host);Set(pane,"slot",grant);
            Check(!board.IsLoaded&&host.PreparingFlow&&grant.HasCollection(72),"隔离全流程授权已生效，没有启用真实查集、传输或定时器");
            Task Read(){
                Get<Dictionary<long,DateTimeOffset>>(pane,"editReadAfter").Clear();
                return (Task)typeof(CreatorWorkspace).GetMethod("ReadPendingEdit",Flags)!
                    .Invoke(pane,[creator,creator.Account,grant,cycle.Token,null])!;
            }
            await Read();
            Check(http.Reads.Count==1&&http.Reads.Single().EndsWith("archive/view"),"发送未满一分钟只执行原稿定点回读");
            var aged=row with{PendingEdit=row.PendingEdit! with{Sent=DateTimeOffset.UtcNow.AddMinutes(-3)}};
            typeof(Store).GetMethod("WriteReview",Flags)!.Invoke(db,[aged]);
            await Read().WaitAsync(TimeSpan.FromSeconds(3));
            Check(!blocked.Task.IsCompleted&&http.Reads.Count(x=>x.EndsWith("archive/view"))==2&&
                http.Reads.Count(x=>x.EndsWith("videos"))==1,"补查分 P 阻塞时原稿调度已经返回，不等待处理进度");
            blocked.TrySetResult();
            for(int i=0;i<100&&db.Events().Count(e=>e.Kind=="NATIVE_EDIT_PROCESSING")<=observations;i++)await Task.Delay(35);
            Check(http.Reads.Count==5&&db.Events().Count(e=>e.Kind=="NATIVE_EDIT_PROCESSING")==observations+1&&
                db.NativeReviews(Uid).Single()==aged&&db.NativePosts(Uid).Single()==saved,
                "新观察只补一条记录，原稿、编辑和待核状态均未变");
            clock.Advance(40);
            Set(pane,"nextProcessingObservation",DateTimeOffset.MinValue);
            await Read();
            Check(http.Reads.Count==6&&http.Reads.Last().EndsWith("archive/view"),
                "进度缓存过期和工作台间隔到期后，同一目标十五分钟内不重复补查");
        }finally{
            blocked.TrySetResult();
            cycle.Cancel();accepting.Cancel();
            Set(watch,"joined",false);Set(pane,"slot",null);
            pane.EndSession();
            typeof(Store).GetMethod("WriteReview",Flags)!.Invoke(db,[row]);
        }
    }

    static async Task Workspace(string[] args){
        var remote=new Fake();
        var clock=new FakeTime();
        using var creator=Active(remote,clock);
        var pane=new CreatorWorkspace();
        Task<CreatorReply> Call(object args)=>pane.HandleCommandAsync(CreatorControlProtocol.Encode(Name,Json(args)));
        Check((await Call(new{aid=Aid})).State=="loginRequired","未登录不打开第二个登录入口");
        typeof(CreatorWorkspace).GetField("client",Flags)!.SetValue(pane,creator);
        foreach(var arg in new object[]{new{},new{aid=Aid,page=0},new{aid=Aid,page=501},new{aid=Aid,cid=0},new{aid=Aid,other=true}})
            Check((await Call(arg)).State=="invalid"&&remote.Reads.Count==0,"拒绝无效或额外参数");
        using var duplicate=JsonDocument.Parse("""{"aid":112233,"aid":112233}""");
        Check((await pane.HandleCommandAsync(CreatorControlProtocol.Encode(Name,duplicate.RootElement))).State=="invalid","拒绝重复 AID");
        var initial=await Call(new{aid=Aid});
        Check(initial is {Ok:true,Snapshot:ProcessingReport{Total:21,Detail:null}}&&remote.Reads.Count==3,
            "桌面控制仅在需要时读取指定稿件");
        using var listener=new CreatorCommandServer(Dispatcher.CurrentDispatcher,pane.HandleCommandAsync);
        async Task<JsonElement> Pipe(bool envelope){
            var args=new{aid=Aid,page=1,cid=801};
            MethodInfo Method(string name)=>typeof(CreatorMcpServer).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Static)!;
            Task<object> pending;
            if(envelope)pending=(Task<object>)Method("DesktopControlCallAsync").Invoke(null,
                [Json(new{arguments=new{operation=Name,arguments=args}})])!;
            else{
                var encoded=(string)Method("BuildDesktopOperationCommand").Invoke(null,[Name,Json(new{arguments=args})])!;
                pending=(Task<object>)Method("QueueMutationAsync").Invoke(null,[encoded,true])!;
            }
            return Json(await pending.WaitAsync(TimeSpan.FromSeconds(12))).GetProperty("snapshot");
        }
        clock.Advance(2);
        var direct=await Pipe(false);
        var enveloped=await Pipe(true);
        Check(direct.GetProperty("detail").GetProperty("cid").GetInt64()==801&&enveloped.GetProperty("detailCached").GetBoolean()&&
            remote.Reads.Count==4&&!enveloped.GetRawText().Contains("SENSITIVE"),"MCP 直接工具和 desktop_control 使用同一份缓存及脱敏数据");
        var library=(NativeArchivePanel)typeof(CreatorWorkspace).GetField("library",Flags)!.GetValue(pane)!;
        library.FontFamily=new FontFamily("Microsoft YaHei UI");library.FontSize=14;library.UseLayoutRounding=true;
        library.SetDirectory(creator.Directory);
        library.Locate(Bv);
        if(args.Length>0)Picture(library,args[0],"archive-compact",570,332);
        await library.ShowProcessing();
        var details=(CreatorProcessingPanel)library.Content;
        Check(details.Last is {Page:1,Detail:{Cid:801},DetailCached:true}&&remote.Reads.Count==4,"原生稿件页选中分 P，复用 MCP 缓存");
        if(args.Length>0){
            Picture(library,args[0],"processing-compact",570,332);
            Picture(library,args[0],"processing-standard",895,525);
            Picture(library,args[0],"processing-maximized",1325,720);
            Picture(library,args[0],"processing-full",1375,795);
        }
        clock.Advance(2);
        await details.Load(2,null);
        Check(details.Last is {Page:2,Parts:[{Index:21}],Detail:{Cid:821}},"下一页定位到真正的第 21 个 P");
        library.Locate(Bv);
        Check(library.Content is DockPanel,"返回稿件列表，无浏览器和第二个窗口");
        library.SetDirectory(null);
        listener.Dispose();
        await listener.Completion;
        pane.EndSession();
    }

    static void Picture(FrameworkElement item,string folder,string name,int width,int height){
        var bounds=new Rect(0,0,width,height);
        item.Measure(bounds.Size);item.Arrange(bounds);item.UpdateLayout();
        var canvas=new DrawingVisual();
        using(var dc=canvas.RenderOpen()){
            dc.DrawRectangle(Brushes.White,null,bounds);
            dc.DrawRectangle(new VisualBrush(item),null,bounds);
        }
        var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var dest=Directory.CreateDirectory(folder);
        using var stream=File.Create(Path.Combine(dest.FullName,name+".png"));encoder.Save(stream);
    }
}
