using System.Text.Json;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    // Synthetic full-sized directory. There are 19 public unassigned videos,
    // but only one authorized, unambiguous auto-add. Never touch a live profile.
    static void CheckMembershipTiming(){
        var start=DateTimeOffset.UtcNow;
        var p=new NativePost(91,70,4,"第4话【港口】",new string('A',64),70,"BV004","已受理",start.AddDays(-1));
        var target=new DirectoryVideo(p.Aid,p.Bvid,p.Title,0,"开放浏览");
        var old=target with{Aid=68,Bvid="BV008",Reason="稿件流量受影响"};
        var season=new DirectorySeason(p.Collection,"港口",0,1,[old.Aid],true);
        var data=new CreatorDirectory(start,[target,old],[season],1);
        var delay=new MembershipReadSchedule();
        var note="两稿说明不同";
        for(int i=0;i<2;i++)
            Check(delay.Unchanged(p,data,note,start)==TimeSpan.Zero,"前两轮正常回查");
        Check(delay.Unchanged(p,data,note,start)==TimeSpan.FromMinutes(2)&&
            delay.Waiting(p,data,start.AddSeconds(95))&&!delay.Waiting(p,data,start.AddMinutes(2)),"相同旧回执反复待核只延后该稿");
        Check(!delay.Waiting(p with{Uid=92},data,start)&&!delay.Waiting(p with{Aid=71},data,start)&&
            delay.Waiting(p,data,start),"账号和稿件独立");
        Check(delay.Unchanged(p,data,note,start.AddMinutes(2))==TimeSpan.FromMinutes(5)&&
            delay.Unchanged(p,data,note,start.AddMinutes(8))==TimeSpan.FromMinutes(5),"单稿等待最长五分钟");
        Check(delay.Unchanged(p,data,"已变化",start)==TimeSpan.Zero,"原因变化按常规间隔处理");
        void Reset(string label,CreatorDirectory changed,NativePost? other=null){
            for(int i=0;i<3;i++)delay.Unchanged(p,data,note,start);
            Check(delay.Waiting(p,data,start)&&!delay.Waiting(other??p,changed,start)&&!delay.Waiting(p,data,start),label);
        }
        Reset("原稿状态变化立即解除等待",data with{Videos=[target,old with{Reason="开放浏览"}]});
        Reset("用户移出成员立即解除等待",data with{Seasons=[season with{Members=[],Count=0}]});
        Reset("本人删稿不沿用旧等待",data with{Videos=[old]});
        Reset("新完整目录不继承旧等待",data with{Captured=start.AddMinutes(1)});
        Reset("收到入集回执不推迟独立核序",data,p with{Stage="入集待核"});
        Reset("同稿新回执不继承旧延时",data,p with{Updated=start});
        for(int i=0;i<5;i++)
            Check(delay.Unchanged(p with{Updated=start},data,note,start)==TimeSpan.Zero&&
                delay.Unchanged(p with{Stage="等待排序"},data,note,start)==TimeSpan.Zero,"新稿和在途核序不受旧稿延时影响");
    }

    static async Task MembershipAuditChecks(){
        CheckMembershipTiming();
        using var db=new Store(RuntimePaths.Database);
        using var remote=new DirectoryFixture{Offline=true};
        using var creator=new NativeCreator(remote,remote);
        var pane=new CreatorWorkspace();
        Set(pane,"client",creator);
        if(string.IsNullOrEmpty(RuntimePaths.TestDirectory))throw new InvalidOperationException("隔离目录缺失");
        using var listener=new CreatorCommandServer(Dispatcher.CurrentDispatcher,pane.HandleCommandAsync);
        void Owner(NativeIdentity? owner)=>typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,owner);
        void DirectoryFor(CreatorDirectory? dir)=>typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(creator,dir);
        const string operation="list_membership_audit";
        Task<CreatorReply> Call(object args)=>pane.HandleCommandAsync(CreatorControlProtocol.Encode(operation,JsonSerializer.SerializeToElement(args)));
        async Task<JsonElement> Mcp(object args,bool envelope){
            MethodInfo Method(string name)=>typeof(CreatorMcpServer).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Static)!;
            var input=JsonSerializer.SerializeToElement(new{arguments=args});
            var wrapped=JsonSerializer.SerializeToElement(new{arguments=new{operation,arguments=args}});
            Task<object> pending;
            if(envelope)pending=(Task<object>)Method("DesktopControlCallAsync").Invoke(null,[wrapped])!;
            else{
                var command=(string)Method("BuildDesktopOperationCommand").Invoke(null,[operation,input])!;
                pending=(Task<object>)Method("QueueMutationAsync").Invoke(null,[command,true])!;
            }
            return JsonSerializer.SerializeToElement(await pending.WaitAsync(TimeSpan.FromSeconds(10)),JsonSerializerOptions.Web);
        }
        async Task<JsonElement> Page(object args){
            var reply=await Call(args);
            if(!reply.Ok)throw new Exception(reply.State+" "+reply.Message);
            return JsonSerializer.SerializeToElement(reply.Snapshot,JsonSerializerOptions.Web);
        }
        async Task<JsonElement> Row(long id)=>(await Page(new{offset=0,limit=5,aid=id})).GetProperty("items").EnumerateArray().Single();
        async Task WaitAudit(){
            var deadline=DateTimeOffset.UtcNow.AddSeconds(10);
            while(Read<bool>(pane,"membershipAuditLoading")&&DateTimeOffset.UtcNow<deadline)await Task.Delay(15);
            if(Read<bool>(pane,"membershipAuditLoading"))throw new TimeoutException("查漏计划未完成");
        }
        async Task Update(){
            typeof(CreatorWorkspace).GetMethod("UpdateJournal",Flags)!.Invoke(pane,null);
            await WaitAudit();
        }
        var firstPage=new{offset=0,limit=20};
        Check((await Call(firstPage)).State=="loginRequired","查漏未登录时不借用上一账号目录");
        var owner=new NativeIdentity(99,"测试");
        Owner(owner);
        Check((await Call(firstPage)).State=="notSynced","登录未同步时不把未知显示成零条");
        string[] shows=["星港 第二季","辰海列车","北港故事","冬风巡礼","光之余波","夏日巡礼"];
        var entries=shows.Select((name,i)=>new BangumiEntry(101+i,name,name,2,2026)).ToArray();
        db.SaveBangumiCalendar(entries);
        for(int i=0;i<shows.Length;i++){
            var show=db.TrackBangumi(entries[i]);
            db.UpsertLibraryShow(show,shows[i],shows[i],[],(72+i).ToString());
            foreach(var field in new[]{"tracking","download","upload"})
                db.SetPermission(show,field,i!=3||field!="upload");
        }
        DirectoryVideo Video(int id,int which,int ep,int state=0)=>new(id,TransferReviewApi.Bv(id),
            $"第{ep}话【{shows[which]}】【简中字幕】",state,"");
        var all=Enumerable.Range(1,560).Select(i=>Video(i,0,i,i==2?-4:0)).ToList();
        all.AddRange([Video(561,0,3),Video(562,1,1),Video(563,1,2),Video(564,1,3),Video(565,2,2),Video(566,2,1),
            Video(567,3,1),Video(568,4,1),Video(569,4,2),Video(570,5,2),Video(571,5,1)]);
        all.AddRange(Enumerable.Range(572,14).Select(i=>new DirectoryVideo(i,TransferReviewApi.Bv(i),"其他作品 "+i,0,"")));
        DirectorySeason Group(int id,params long[] members)=>new(id,shows[id-72]+" 周二更新",0,members.Length,members,true);
        var dir=new CreatorDirectory(DateTimeOffset.UtcNow.AddSeconds(-2),all.ToArray(),[
            Group(72,Enumerable.Range(1,560).Select(i=>(long)i).ToArray()),Group(73,562,563),Group(74,565,566),
            Group(75),Group(76,568),new DirectorySeason(78,"其他合集",0,1,[571],true)
        ],12);
        db.RecordSeasonRemoval(99,new(76,shows[4],2,1,569,all[568].Bvid,all[568].Title,"","","",""),568,18,101,false);
        NativePost Waiting(int ep,int id,string bv,int collection=72){
            var post=new NativePost(99,collection,ep,all[id-1].Title,new string((char)('a'+ep),64),0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(post);
            var accepted=db.AdvancePost(db.AdvancePost(post,"提交待核"),"已受理",id,bv);
            return db.AdvancePost(accepted,"等待排序");
        }
        var pending=Waiting(3,3,all[2].Bvid);
        Waiting(4,4,TransferReviewApi.Bv(995));
        DirectoryFor(dir);
        Check((await Call(firstPage)).State=="unavailable"&&!Read<bool>(pane,"membershipAuditLoading"),
            "MCP 空缓存不触发本地重算和账号扫描");
        await Update();
        var page=await Page(firstPage);
        var summary=page.GetProperty("summary");
        var counts=summary.GetProperty("stateCounts");
        Console.WriteLine(summary.GetRawText());
        Check(page.GetProperty("current").GetBoolean()&&page.GetProperty("total").GetInt32()==585&&
            page.GetProperty("expected_version").GetString()==CreatorWorkspace.DirectoryVersion(99,dir)&&
            summary.GetProperty("publicUnassignedCount").GetInt32()==19&&counts.GetProperty("not_target").GetInt32()==14&&
            counts.GetProperty("needs_add").GetInt32()==1&&summary.GetProperty("unmatchedPendingReceipts").GetInt32()==1,
            "585 稿中 19 条公开未归组、14 条非目标、仅 1 条可补，失配回执另计");
        Check(counts.EnumerateObject().Sum(x=>x.Value.GetInt32())==585&&
            summary.GetProperty("reasonCounts").EnumerateObject().Sum(x=>x.Value.GetInt32())==585,
            "所有状态和原因与目录逐行对齐，不重复追加回执");
        var add=await Page(new{offset=0,limit=1,state="needs_add",collection_id=73,query="辰海 3"});
        Check(add.GetProperty("total").GetInt32()==1&&add.GetProperty("items")[0].GetProperty("aid").GetInt64()==564&&
            add.GetProperty("items")[0].GetProperty("planReady").GetBoolean(),"状态、集号、目标合集组合只找到真实待补稿");
        var other=await Page(new{offset=15,limit=3,state="public_unassigned"});
        Check(other.GetProperty("total").GetInt32()==19&&other.GetProperty("items").GetArrayLength()==3&&other.GetProperty("has_more").GetBoolean()&&
            (await Page(new{offset=int.MaxValue,limit=50})).GetProperty("offset").GetInt32()==585,
            "公开未入集独立筛选，越界偏移夹至末页");
        string State(JsonElement row)=>row.GetProperty("state").GetString()!;
        var placed=await Row(1);
        Check(State(placed)=="ordered"&&placed.GetProperty("observedCollectionId").GetInt64()==72&&
            placed.GetProperty("observedPosition").GetInt32()==1&&!placed.GetProperty("planReady").GetBoolean()&&
            State(await Row(2))=="not_public"&&State(await Row(567))=="not_authorized"&&State(await Row(569))=="excluded",
            "已归位与他稿锁定区分，未公开、未授权、手动排除各自独立");
        Check(State(await Row(3))=="needs_order"&&(await Row(3)).GetProperty("receiptStage").GetString()=="awaiting_order"&&
            State(await Row(561))=="review"&&State(await Row(4))=="ordered"&&
            (await Row(4)).GetProperty("receiptStage").ValueKind==JsonValueKind.Null,
            "待排序只覆盖相同 AID、BV 和标题，不能套到同话别稿或同 AID 异 BV");
        var receiptReply=await pane.HandleCommandAsync(CreatorControlProtocol.Encode("list_creator_receipts",
            JsonSerializer.SerializeToElement(firstPage)));
        var receipts=JsonSerializer.SerializeToElement(receiptReply.Snapshot,JsonSerializerOptions.Web);
        var membership=receipts.GetProperty("items").EnumerateArray().ToDictionary(row=>row.GetProperty("aid").GetInt64(),
            row=>row.GetProperty("membershipState").GetString());
        Check(membership[3]=="member"&&membership[4]=="unverified"&&
            receipts.GetProperty("expected_version").GetString()==page.GetProperty("expected_version").GetString(),
            "回执页使用同一版本，已入集的 AID 也必须有匹配的 BV 和标题");
        Check((await Row(565)).GetProperty("orderState").GetString()=="out_of_order"&&State(await Row(565))=="needs_order",
            "实际乱序保留顺序与核序提示");
        var misplaced=(await Page(new{offset=0,limit=20,collection_id=78})).GetProperty("items").EnumerateArray().Single();
        Check(State(misplaced)=="review"&&misplaced.GetProperty("targetCollectionId").GetInt64()==77&&
            misplaced.GetProperty("membershipState").GetString()=="other","实际合集与目标不一致时可按实际合集查找");
        var routed=await Mcp(new{offset=0,limit=5,state="needs_add"},false);
        Check(routed.GetProperty("accepted").GetBoolean()&&routed.GetProperty("current").GetBoolean()&&
            routed.GetProperty("snapshot").GetProperty("items")[0].GetProperty("aid").GetInt64()==564,
            "直连 MCP 工具通过隔离命名管道返回同一待入集稿件");
        var grid=Read<DataGrid>(pane,"membershipAuditGrid");
        var journal=Read<DataGrid>(pane,"journal");
        var filter=Read<ComboBox>(pane,"membershipAuditFilter");
        bool matched=true;
        foreach(var code in CreatorControlProtocol.MembershipAuditStates()){
            filter.SelectedIndex=Array.IndexOf(CreatorControlProtocol.MembershipAuditStates(),code);
            var selected=await Page(new{offset=0,limit=1,state=code});
            matched&=grid.Items.Count==selected.GetProperty("total").GetInt32();
        }
        Check(matched,"工作台全部筛选与 MCP 逐项同数");
        filter.SelectedIndex=Array.IndexOf(CreatorControlProtocol.MembershipAuditStates(),"public_unassigned");
        grid.SelectedIndex=2;journal.SelectedIndex=0;
        var auditRows=grid.ItemsSource;var journalRows=journal.ItemsSource;
        await Update();
        Check(grid.Items.Count==19&&ReferenceEquals(auditRows,grid.ItemsSource)&&ReferenceEquals(journalRows,journal.ItemsSource)&&
            grid.SelectedIndex==2&&journal.SelectedIndex==0,"重复刷新保留同一过滤结果、焦点和数据源，避免闪动");
        var originalCache=Read<object>(pane,"membershipAuditCache");
        db.AdvancePost(pending,"已公开入集并核序");
        Check(ReferenceEquals(Read<object>(pane,"membershipAuditCache"),originalCache)&&State(await Row(3))=="needs_order",
            "只读接口不自行重扫数据库或绕开当前缓存");
        await Update();
        Check(State(await Row(3))=="ordered"&&ReferenceEquals(grid.ItemsSource,auditRows),
            "目录对象未变时也能跟进回执结论，未受影响筛选页不闪动");
        var shuffled=dir.Seasons[0].Members.ToArray();
        (shuffled[4],shuffled[5])=(shuffled[5],shuffled[4]);
        DirectoryFor(dir with{Seasons=[dir.Seasons[0] with{Members=shuffled},..dir.Seasons.Skip(1)]});
        await Update();
        Check(State(await Row(3))=="ordered"&&State(await Row(5))=="needs_order"&&State(await Row(6))=="needs_order",
            "同合集只有错位稿标待核序，正确位置保留已归位");
        DirectoryFor(dir);await Update();
        Task<CreatorReply> Control(string name,object args)=>pane.HandleCommandAsync(CreatorControlProtocol.Encode(name,
            JsonSerializer.SerializeToElement(args)));
        async Task<bool> SetUpload(bool enabled){
            var list=await Control("list_watchlist",firstPage);
            var watch=JsonSerializer.SerializeToElement(list.Snapshot,JsonSerializerOptions.Web);
            var version=watch.GetProperty("expected_version").GetString();
            return (await Control("set_watch_permission",new{show_id="BGM102",subject_id=102,permission="upload",enabled,expected_version=version})).Ok;
        }
        Check(await SetUpload(false)&&(await Call(firstPage)).State=="loading","权限变动立刻停用上一次查漏版本，避免旧授权误报");
        await WaitAudit();
        Check(State(await Row(564))=="not_authorized"&&ReferenceEquals(creator.Directory,dir),
            "关闭上传权限后仅本地重算，目标稿不再可补");
        bool restored=await SetUpload(true);
        await WaitAudit();
        Check(restored&&State(await Row(564))=="needs_add","重新开启权限后无需全量同步即可恢复正确分类");
        async Task<bool> SetPause(bool paused)=>(await Control("set_scope_pause",new{scope="show",key="BGM102",paused})).Ok;
        bool paused=await SetPause(true);await WaitAudit();
        Check(paused&&State(await Row(564))=="not_authorized","单番暂停及时反映在查漏名单");
        bool toggled=await SetPause(false)&&await SetPause(true)&&await SetPause(false);
        await WaitAudit();
        Check(toggled&&State(await Row(564))=="needs_add"&&ReferenceEquals(creator.Directory,dir)&&db.Control().Intent=="stopped",
            "重算期间多次切换只保留最终状态，不启动已停止的工作流");
        foreach(string input in new[]{"""{}""","""{"limit":1,"offset":0,"offset":1}""",
            """{"offset":-1,"limit":20}""","""{"offset":0,"limit":0}""","""{"offset":0,"limit":51}""",
            """{"offset":0,"limit":1,"collection_id":0}""","""{"offset":0,"limit":1,"aid":"3"}""",
            """{"offset":0,"limit":1,"state":"invalid"}""","""{"offset":0,"limit":1,"extra":false}""",
            JsonSerializer.Serialize(new{offset=0,limit=2,query=new string('字',129)})}){
            using var json=JsonDocument.Parse(input);
            var result=await pane.HandleCommandAsync(CreatorControlProtocol.Encode(operation,json.RootElement));
            Check(result.State=="invalid","查漏拒绝无效参数 "+input[..Math.Min(56,input.Length)]);
        }
        var affected=dir with{Captured=DateTimeOffset.UtcNow,
            Videos=dir.Videos.Select(v=>v.Aid is 562 or 563 or 566?v with{State=-4,Reason="已锁定 · 稿件中发现问题。"}:v).ToArray(),
            Seasons=dir.Seasons.Where(s=>s.Id!=73).ToArray()};
        DirectoryFor(affected);
        await Update();
        var issues=(await Page(firstPage)).GetProperty("summary").GetProperty("incidents");
        var group73=issues.GetProperty("groups").EnumerateArray().Single(x=>x.GetProperty("collectionId").GetInt64()==73);
        Check(group73.GetProperty("missing").GetBoolean()&&group73.GetProperty("locked").GetInt32()==2&&
            issues.GetProperty("trackedLocks").GetInt32()==4,"锁定与原合集缺失按作品聚合，各集只统计一次");
        Check(issues.GetProperty("waitingForPublic").GetInt32()==0&&group73.GetProperty("waitingForPublic").GetInt32()==0,
            "仅目录未见不能声称工作流正在跟进原稿");
        var item562=await Row(562);
        Check(item562.GetProperty("collectionMissing").GetBoolean()&&
            item562.GetProperty("lockDecision").GetString()=="lock_check"&&item562.GetProperty("label").GetString()=="已锁定"&&
            !item562.GetProperty("planReady").GetBoolean(),"原合集未见保留原稿，不误判成可补入");
        var incidentPicker=Read<ComboBox>(pane,"incidentPicker");
        Check(incidentPicker.Items.Count>=4&&incidentPicker.Visibility==System.Windows.Visibility.Visible,
            "查漏页提供可直接切换的异常作品筛选");
        var homeIssues=Read<Button>(pane,"incidentHome");
        Check(homeIssues.Visibility==System.Windows.Visibility.Visible&&homeIssues.Content.ToString()!.Contains("部")&&
            homeIssues.ToolTip!.ToString()!.Contains("锁定 4 条"),"投稿首页显示异常作品数量和锁定总量");
        homeIssues.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent,homeIssues));
        var opened=Read<TabControl>(pane,"tabs");
        Check(opened.SelectedIndex==4&&Read<Expander>(pane,"membershipAuditSection").IsExpanded,
            $"从投稿首页一键打开锁定及原合集未见的稿件，页 {opened.SelectedIndex}，可切换 {Read<ComboBox>(pane,"pagePicker").IsEnabled}，{opened.Visibility}");
        var issueRows=grid.Items.Cast<object>().Select(row=>((DirectoryVideo)row.GetType().GetProperty("Video")!.GetValue(row)!).Aid);
        Check(issueRows.Order().SequenceEqual(new long[]{2,562,563,564,566,570,571})&&db.Control().Intent=="stopped",
            "只显示锁定和两个缺失合集中受影响的原稿，包含已在其他合集的冲突项，不启动工作流");
        var targetItem=incidentPicker.Items.Cast<object>().Single(x=>x.ToString()!.Contains(shows[1]));
        filter.SelectedIndex=0;
        Read<TextBox>(pane,"membershipAuditQuery").Clear();
        incidentPicker.SelectedItem=targetItem;
        Check(issueRows.SequenceEqual(new long[]{562,563,564})&&db.Control().Intent=="stopped",
            "选中异常作品后按集号排列锁定与公开稿件，不启用工作流");
        Check((string?)grid.Items[0].GetType().GetProperty("State")!.GetValue(grid.Items[0])=="已锁定",
            "已锁定与其他未公开状态直接区分");
        var hint=Read<TextBlock>(pane,"incidentHint").Text;
        Check(hint.Contains("第 ")&&hint.Contains(" 话")&&hint.Contains("待核")&&hint.Contains("补回公开原稿"),
            "选择作品后直接显示具体集数、待核量和处理方式，不依赖悬停");
        var preview=Environment.GetEnvironmentVariable("XUJI_TEST_PREVIEW_DIR");
        if(!string.IsNullOrWhiteSpace(preview)){
            var shell=new Window{Opacity=0,ShowActivated=false,ShowInTaskbar=false,WindowStyle=WindowStyle.None,
                ResizeMode=ResizeMode.NoResize,Width=1180,Height=780,Content=pane};
            CreatorVisual.WindowStyle(shell);
            async Task Capture(string name){
                await shell.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                shell.UpdateLayout();
                var image=new RenderTargetBitmap((int)Math.Ceiling(pane.ActualWidth),(int)Math.Ceiling(pane.ActualHeight),96,96,PixelFormats.Pbgra32);
                var back=new DrawingVisual();
                using(var pen=back.RenderOpen())pen.DrawRectangle(shell.Background??Brushes.White,null,new Rect(0,0,image.PixelWidth,image.PixelHeight));
                image.Render(back);image.Render(pane);
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var stream=File.Open(Path.Combine(preview,name+".png"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                encoder.Save(stream);
            }
            try{
                shell.Show();
                await Capture("incidents-series");
                opened.SelectedIndex=0;
                await Capture("incidents-entry");
                homeIssues.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,homeIssues));
                await Capture("incidents-active");
                shell.Width=660;shell.Height=386;
                await Capture("incidents-small");
                Check(grid.ActualHeight>=76&&incidentPicker.IsVisible&&grid.Columns[1].ActualWidth>=40&&
                    grid.Columns[2].Visibility==Visibility.Collapsed&&grid.Columns[3].ActualWidth>=88&&
                    grid.Columns[4].ActualWidth>=180&&grid.Columns[5].Visibility==Visibility.Collapsed,
                    "窄窗口可查看稿件、集号、锁定状态和原因，不挤成省略号");
                shell.Width=1180;shell.Height=780;
                await Capture("incidents-wide");
                Check(grid.Columns.All(c=>c.Visibility==Visibility.Visible&&c.ActualWidth>=40),
                    "窄窗恢复宽窗后合集及稿件编号列重新可见");
            }finally{shell.Content=null;shell.Close();}
        }
        incidentPicker.SelectedIndex=0;
        var noMembers=affected with{Captured=DateTimeOffset.UtcNow,
            Seasons=affected.Seasons.Where(g=>g.Id!=72).ToArray(),
            Videos=affected.Videos.Where(v=>v.Aid>=562).ToArray(),Pages=1};
        DirectoryFor(noMembers);await Update();
        var gone=(await Page(firstPage)).GetProperty("summary").GetProperty("incidents").GetProperty("groups")
            .EnumerateArray().Single(x=>x.GetProperty("collectionId").GetInt64()==72);
        Check(gone.GetProperty("missing").GetBoolean()&&gone.GetProperty("locked").GetInt32()==0&&
            gone.GetProperty("noVisibleMembers").GetBoolean(),"用户删完可见成员后仍显示有本账号回执的缺失合集，不虚构锁定或缺集");
        DirectoryFor(affected);await Update();
        Owner(new NativeIdentity(88,"other"));
        var changed=await Call(firstPage);
        Check(!changed.Ok&&changed.State=="unavailable"&&!JsonSerializer.Serialize(changed.Snapshot).Contains("BV0000"),
            "切换账号时即使目录引用未变也不会读出上一份缓存");
        Owner(owner);
        DirectoryFor(dir with{Captured=DateTimeOffset.UtcNow.AddHours(-2)});
        Check((await Call(firstPage)).State=="unavailable","目录变更后不能复用旧快照");
        await Update();
        var stale=await Page(firstPage);
        Check(!stale.GetProperty("current").GetBoolean()&&stale.GetProperty("directory").GetProperty("state").GetString()=="stale"&&
            stale.GetProperty("summary").GetProperty("publicUnassignedCount").ValueKind==JsonValueKind.Null&&
            State(stale.GetProperty("items")[0])=="unverified"&&
            (await Page(new{offset=0,limit=4,state="needs_add"})).GetProperty("total").GetInt32()==0,
            "陈旧目录不声称已核验，不产生待补项");
        Check(stale.GetProperty("summary").GetProperty("incidents").ValueKind==JsonValueKind.Null&&
            Read<ComboBox>(pane,"incidentPicker").Visibility==System.Windows.Visibility.Collapsed&&
            homeIssues.Visibility==System.Windows.Visibility.Collapsed,"过期目录不冒充当前异常，隐藏作品入口");
        var routedStale=await Mcp(firstPage,true);
        Check(!routedStale.GetProperty("current").GetBoolean()&&!routedStale.GetProperty("snapshot").GetProperty("current").GetBoolean(),
            "desktop_control 与原生快照同时标明过期");
        DirectoryFor(dir with{Pages=1});await Update();
        var incomplete=await Page(firstPage);
        Check(incomplete.GetProperty("directory").GetProperty("state").GetString()=="incomplete"&&
            !incomplete.GetProperty("current").GetBoolean(),"缺页目录明确标识未核验");
        DirectoryFor(dir);
        typeof(CreatorWorkspace).GetMethod("UpdateJournal",Flags)!.Invoke(pane,null);
        DirectoryFor(dir with{Videos=dir.Videos.Select(v=>v.Aid==564?v with{State=-4}:v).ToArray()});
        await Update();
        Check(State(await Row(564))=="not_public","读取期间变更目录时只发布最新结果");
        var longTitle=new string('录',1024);
        DirectoryFor(new CreatorDirectory(DateTimeOffset.UtcNow,dir.Videos.Take(50).Select(v=>v with{Title=longTitle}).ToArray(),
            [new DirectorySeason(91,longTitle,0,50,Enumerable.Range(1,50).Select(i=>(long)i).ToArray(),true)],1));
        await Update();
        var large=(await Mcp(new{offset=0,limit=50},false)).GetProperty("snapshot").GetProperty("items");
        Check(large.GetArrayLength()==50&&large[0].GetProperty("titleTruncated").GetBoolean()&&
            large[0].GetProperty("observedCollectionTitleTruncated").GetBoolean()&&!listener.Completion.IsCompleted,
            "五十条超长中文标题及合集名的整页安全通过 256 KiB 管道");
        // Rebuilding a season may change its ID. Older local receipts and
        // explicit removals still refer to the former number.
        var original=dir.Seasons.Single(g=>g.Id==76);
        var oldShow=db.Shows().Single(x=>x.Season=="76");
        var originalPost=db.AdvancePost(Waiting(1,568,all[567].Bvid,76),"已公开入集并核序");
        var recovery=new MissingSeasonPlan(oldShow.Id,105,original.Title,76,76,
            [new(568,all[567].Bvid,all[567].Title,1)],"",[]);
        var changing=new ReturnState(recovery,876,"","",0,false,false);
        db.SaveReturn(99,null,changing,true);
        var more=Video(586,4,3);
        var rebound=dir with{Captured=DateTimeOffset.UtcNow,Videos=[..dir.Videos,more],
            Seasons=dir.Seasons.Select(g=>g.Id==76?g with{Id=876}:g).ToArray()};
        DirectoryFor(rebound);await Update();
        Check(!NativeMembershipAudit.Plan(db,99,rebound).Any(p=>p.Collection==876&&(p.Ready||p.TitleReady))&&
            (await Row(568)).GetProperty("reason").GetString()=="合集恢复尚未完成",
            "合集恢复尚未完成，查漏不能插队写入新合集");
        db.SaveReturn(99,changing,changing with{Done=true,Sorted=true,Confirmed=[568]});
        DirectoryFor(rebound with{Captured=DateTimeOffset.UtcNow});await Update();
        var kept=await Row(568);
        var removed=await Row(569);
        Check(State(kept)=="ordered"&&kept.GetProperty("targetCollectionId").GetInt64()==876&&
            db.NativePosts(99).Contains(originalPost),"确认恢复后原稿归位，保留原编号回执且不误报冲突");
        Check(State(removed)=="excluded"&&!removed.GetProperty("planReady").GetBoolean(),
            "旧合集手动移出不会被新合集的查漏再次加入");
        Check(State(await Row(586))=="needs_add","恢复完成后新公开的其他集仍可正常补回");
        var conflict=rebound with{Captured=DateTimeOffset.UtcNow,Seasons=[..rebound.Seasons,original with{Count=0,Members=[]}]};
        DirectoryFor(conflict);await Update();
        Check(!NativeMembershipAudit.Plan(db,99,conflict).Any(p=>p.Collection==876&&p.Ready)&&State(await Row(568))=="review",
            "历史编号重现时不自动认领旧回执或写入新合集");
        Owner(new NativeIdentity(88,"unbound"));
        var extra=new BangumiEntry(909,"晴空旅行 特別篇","晴空旅行 特别篇",7,2026);
        db.SaveBangumiCalendar([..entries,extra]);
        var off=db.TrackBangumi(extra);
        db.SetPermission(off,"tracking",false);
        DirectoryVideo Old(int id,int ep)=>new(id,TransferReviewApi.Bv(id),
            $"【晴空旅行 特别篇 全三集】第{ep}话【简中字幕】",0,"");
        CreatorDirectory Legacy(params DirectoryVideo[] videos)=>new(DateTimeOffset.UtcNow,videos,[
            new DirectorySeason(701,"【晴空旅行 特别篇】 全三集【简中字幕】",0,videos.Length,videos.Select(x=>x.Aid).ToArray(),true)
        ],1);
        var old=Legacy(Old(901,1),Old(902,2),Old(903,2),Old(904,3));
        DirectoryFor(old);await Update();
        var published=(await Page(new{offset=0,limit=20,collection_id=701})).GetProperty("items").EnumerateArray().ToArray();
        Check(published.Length==4&&published.All(r=>r.GetProperty("targetCollectionId").ValueKind==JsonValueKind.Null&&
            r.GetProperty("observedCollectionId").GetInt64()==701&&r.GetProperty("membershipState").GetString()=="assigned"&&
            r.GetProperty("orderState").GetString()=="duplicate_episodes"&&!r.GetProperty("planReady").GetBoolean())&&
            NativeMembershipAudit.Plan(db,88,old).All(p=>!p.Ready&&p.Collection==0),
            "未绑定特别篇展示历史四稿真实归属，绝不据此授予写入权限");
        var duplicate=await Page(new{offset=0,limit=5,state="duplicate_episode"});
        var copyIds=duplicate.GetProperty("items").EnumerateArray().Where(r=>r.GetProperty("duplicateEpisode").GetBoolean())
            .Select(r=>r.GetProperty("aid").GetInt64()).Order().ToArray();
        Check(copyIds.SequenceEqual([902L,903L])&&State(await Row(901))=="readonly_member"&&State(await Row(904))=="readonly_member"&&
            !Read<bool>(pane,"membershipAuditOutstanding"),"1、2、2、3 中仅两份第 2 话标重复，其他成员只读，查漏不产生任务");
        DirectoryFor(Legacy(Old(901,1),Old(902,2),Old(904,3)));await Update();
        Check(State(await Row(901))=="readonly_member"&&(await Row(901)).GetProperty("orderState").GetString()=="ascending",
            "未绑定作品顺序正确也不自行绑定");
        DirectoryFor(Legacy(Old(902,2),Old(901,1),Old(904,3)));await Update();
        Check(State(await Row(901))=="readonly_member"&&(await Row(901)).GetProperty("orderState").GetString()=="out_of_order"&&
            !Read<bool>(pane,"membershipAuditOutstanding"),"未绑定作品有错位时仅标出观察结果，不安排自动核序");
        DirectoryFor(Legacy(Old(901,1) with{Title="【晴空旅行 特别篇 全三集】【简中字幕】"},Old(902,2)));await Update();
        var unknown=await Row(901);
        Check(unknown.GetProperty("orderState").GetString()=="unverified"&&State(unknown)=="review"&&
            db.Shows().Single(x=>x.Id==off) is {Season:"",Tracking:false,Download:false,Upload:false},
            "没有唯一集号时保留待核，未改变番库开关和绑定");
        Owner(null);
        typeof(CreatorWorkspace).GetMethod("ClearJournal",Flags)!.Invoke(pane,null);
        Check(grid.ItemsSource==null&&Read<object?>(pane,"membershipAuditCache")==null&&remote.Requests==0&&remote.Writes==0,
            "登出释放缓存，整轮无平台读写请求");
    }
}
