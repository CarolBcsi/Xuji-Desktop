using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

internal static class Ui41 {
    // Never switch the interactive desktop. Only this STA's own owner-bound common dialog
    // can be addressed. Do not enumerate other processes, send keystrokes or use the mouse.
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern nint CreateDesktop(string name,nint device,nint mode,int flags,uint rights,nint sa);
    [DllImport("user32.dll")] static extern nint GetThreadDesktop(uint thread);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(nint h,int index,StringBuilder value,int length,out int needed);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct Startup{
        public int cb;
        public string? reserved,desktop,title;
        public int x,y,w,h,xc,yc,attr,flags;
        public short show,reservedSize;
        public nint reservedData,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)] struct Child {public nint process,thread;public uint pid,tid;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool CreateProcess(string app,StringBuilder args,nint pa,nint ta,bool inherit,int flags,nint env,string cwd,ref Startup startup,out Child info);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(nint h,out int code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("user32.dll")] static extern bool CloseDesktop(nint h);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    delegate bool Each(nint hwnd,nint ignored);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint thread,Each fn,nint arg);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint owner,Each fn,nint arg);
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd,int which);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint hwnd,StringBuilder sb,int cb);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(nint hwnd,StringBuilder sb,int cb);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(nint hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SetWindowText(nint hwnd,string text);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool PostMessage(nint hwnd,uint msg,nint param,nint data);
    static string Read(nint hwnd,bool cls=false){
        var b=new StringBuilder(512);
        if(cls)GetClassName(hwnd,b,b.Capacity);else GetWindowText(hwnd,b,b.Capacity);
        return b.ToString();
    }
    static bool Own(nint hwnd)=>GetWindowThreadProcessId(hwnd,out var pid)==GetCurrentThreadId()&&pid==Environment.ProcessId;
    [STAThread]
    static void Main(string[] args){
        var folder=Path.GetFullPath(args[1]);
        if(!Directory.Exists(folder)||!Guid.TryParseExact(Path.GetFileName(folder),"N",out _)||Directory.GetParent(folder)?.Name!="ui41")throw new InvalidDataException("Expected isolated fixture");
        var desktopName="Xuji_Test_"+Path.GetFileName(folder);
        var log=Path.Combine(folder,"test.txt");
        if(args.Length==3){
            var name=new StringBuilder(128);
            if(!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,name,name.Capacity*2,out int size)||name.ToString()!=desktopName)throw new InvalidOperationException("STA not on private desktop");
            using var report=new StreamWriter(new FileStream(log,FileMode.CreateNew,FileAccess.Write,FileShare.Read)){AutoFlush=true};
            Console.SetOut(report);
            try{Run(args);}catch(Exception ex){report.WriteLine(ex);Environment.ExitCode=1;}
            return;
        }
        var desktop=CreateDesktop(desktopName,0,0,0,0x00cf,0);
        if(desktop==0)throw new System.ComponentModel.Win32Exception();
        try{
            var start=new Startup{cb=Marshal.SizeOf<Startup>(),desktop=desktopName};
            var app=Environment.ProcessPath!;
            var command=new StringBuilder($"\"{app}\" \"{args[0]}\" \"{folder}\" test");
            if(!CreateProcess(app,command,0,0,false,0x08000000,0,folder,ref start,out var child))throw new System.ComponentModel.Win32Exception();
            try{
                using var proc=Process.GetProcessById((int)child.pid);
                if(!proc.WaitForExit(70000)){proc.Kill();proc.WaitForExit();throw new TimeoutException("UI did not close on private desktop");}
                Console.WriteLine(File.ReadAllText(log));
                if(!GetExitCodeProcess(child.process,out var exit)||exit!=0)throw new InvalidDataException("Private UI failed: "+exit);
            }finally{CloseHandle(child.thread);CloseHandle(child.process);}
        }finally{CloseDesktop(desktop);}
    }
    static void Check(bool ok,string label){
        if(!ok)throw new InvalidDataException(label);
        Console.WriteLine("PASS "+label);
    }
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject{
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T val)yield return val;
            foreach(var item in Find<T>(child))yield return item;
        }
    }
    static void Choose(MainWindow window,Button open,string? source){
        var main=new WindowInteropHelper(window).Handle;
        bool sent=false;
        var timer=new DispatcherTimer(DispatcherPriority.Normal){Interval=TimeSpan.FromMilliseconds(350)};
        var watch=Stopwatch.StartNew();
        timer.Tick+=(_,_)=>{
            nint dialog=0;
            EnumThreadWindows(GetCurrentThreadId(),(h,_)=>{
                if(Own(h)&&GetWindow(h,4)==main&&Read(h,true)=="#32770"&&IsWindowVisible(h)&&Read(h)=="选择素材目录（只读、不递归）")dialog=h;
                return dialog==0;
            },0);
            if(dialog==0)return;
            if(watch.Elapsed.TotalSeconds>10){
                sent=false;PostMessage(dialog,0x111,2,0);return;
            }
            if(sent){
                if(source==null)return;
                bool folder=false;
                EnumChildWindows(dialog,(h,_)=>{
                    if(Own(h)&&IsWindowVisible(h)&&Read(h).EndsWith(source,StringComparison.OrdinalIgnoreCase)){
                        if(Read(h,true)=="ToolbarWindow32")folder=true;
                    }
                    return true;
                },0);
                if(folder)PostMessage(dialog,0x111,1,0);
                return;
            }
            if(source==null){sent=PostMessage(dialog,0x111,2,0);return;}
            nint edit=0;
            EnumChildWindows(dialog,(h,_)=>{
                if(Own(h)&&IsWindowVisible(h)&&Read(h,true)=="Edit"){
                    if(GetDlgCtrlID(h)==1152)edit=h;
                }
                return true;
            },0);
            if(edit!=0&&SetWindowText(edit,source)&&Read(edit)==source)sent=PostMessage(dialog,0x111,1,0);
        };
        timer.Start();
        try{open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
        finally{timer.Stop();}
        Check(sent,"03-20.03 MSI WPF 原生目录框"+(source==null?"取消":"指定受控素材目录"));
    }
    static void Run(string[] args){
        var job=Path.GetFullPath(args[1]);
        if(!Directory.Exists(job)||!Guid.TryParseExact(Path.GetFileName(job),"N",out _)||Directory.GetParent(job)?.Name!="ui41")throw new InvalidDataException("Expected isolated fixture");
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(job,"data")).FullName;
        var source=Path.Combine(job,"受控 样片");
        Environment.CurrentDirectory=source;
        Check(Store.InstalledVersion==args[0]&&RuntimePaths.Database==Path.Combine(job,"data","offline.db"),"MSI "+args[0]+" isolated test desktop and database");
        using var db=new Store(RuntimePaths.Database);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var window=new MainWindow{ShowActivated=false,ShowInTaskbar=false,Width=900,Height=600};
        try{
            window.Show();
            T Get<T>(string id) where T:FrameworkElement=>(T)window.FindName(id);
            var nav=Get<StackPanel>("Navigation");
            var pages=Get<TabControl>("Pages");
            void Update(){
                app.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
            }
            void Pick(string label){
                var b=nav.Children.OfType<Button>().Single(x=>AutomationProperties.GetName(x)==label);
                b.BringIntoView();Update();
                if(!b.IsEnabled||!b.IsVisible||b.ActualHeight<=0)throw new InvalidDataException("Unavailable navigation "+label);
                b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Update();
                if(Get<TextBlock>("PageTitle").Text!=label||pages.SelectedItem is not TabItem {Content:FrameworkElement {ActualWidth:>0,ActualHeight:>0,IsVisible:true}})
                    throw new InvalidDataException("Missing page "+label);
            }
            Button Btn(string name)=>Find<Button>(window).Single(x=>x.Content?.ToString()==name);
            void WaitIdle(){
                var start=Stopwatch.StartNew();
                do{
                    Update();
                    if(!Get<Button>("AssetStop").IsEnabled)return;
                    Thread.Sleep(15);
                }while(start.Elapsed.TotalSeconds<15);
                throw new TimeoutException("Asset UI did not complete");
            }
            var baseline=Directory.GetFiles(source).ToDictionary(f=>Path.GetFileName(f),f=>(Digest:MediaEngine.Hash(f),Time:File.GetLastWriteTimeUtc(f)));
            bool Original()=>Directory.GetFiles(source).Length==8&&baseline.All(x=>{
                var path=Path.Combine(source,x.Key);
                return File.Exists(path)&&File.GetLastWriteTimeUtc(path)==x.Value.Time&&MediaEngine.Hash(path)==x.Value.Digest;
            });
            Pick("素材盘点");
            var grid=Get<DataGrid>("AssetRows");
            var open=Btn("选择目录并只读盘点");
            Choose(window,open,null);WaitIdle();
            Check(grid.Items.Count==0&&db.AssetWorkspaces().Count==0,"03-20.03 取消选择后未盘点或创建工作副本");
            Choose(window,open,source);WaitIdle();
            Check(Get<TextBlock>("AssetPath").Text==source&&grid.Items.Count==8,"03-20.03 受控目录八份样片成功盘点");
            const string one="桥北 第三话.mp4",two="桥北 第四话.mp4",keep="轻舟 第01集 IQ.mp4",dup="轻舟 第1话 iq (1).mp4";
            string[] chosen=[one,two,keep,dup];
            void ChooseRows(params string[] names){
                grid.UnselectAll();
                foreach(var name in names)grid.SelectedItems.Add(grid.Items.Cast<AssetPreview>().Single(r=>r.Name==name));
                Update();
            }
            void Click(string name){
                var b=Btn(name);
                b.BringIntoView();Update();
                if(!b.IsVisible||b.ActualHeight<=0||!b.IsEnabled)throw new InvalidOperationException(name+" unavailable");
                b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));WaitIdle();
                if(!Original())throw new InvalidDataException("Unexpected change to input files at "+name);
            }
            ChooseRows("灯塔 第五话.mp4");
            Check(!Btn("建立工作副本").IsEnabled&&Get<TextBlock>("AssetCount").Text.Contains("冲突"),"03-20.03 内容冲突提示并阻断工作副本");
            ChooseRows(dup);
            Check(!Btn("建立工作副本").IsEnabled&&Get<TextBlock>("AssetCount").Text.Contains("同时选择"),"03-20.03 未勾选保留项禁止单独复制同内容重复项");
            ChooseRows(chosen);
            Click("建立工作副本");
            string work=db.AssetWorkspaces().Single();
            string Copy(string name)=>Path.Combine(work,name);
            bool Restored()=>Directory.GetFiles(work,"*.mp4").Length==4&&chosen.All(name=>File.Exists(Copy(name))&&MediaEngine.Hash(Copy(name))==baseline[name].Digest);
            Check(Restored()&&baseline.Keys.Except(chosen).All(n=>!File.Exists(Copy(n))),"03-20.03 只建立四份所选工作副本，排除四份未勾选素材");
            var plan=Get<DataGrid>("AssetPlanRows");
            var consent=Get<CheckBox>("AssetConfirm");
            void Confirm(){
                if(consent.IsChecked==true||!consent.IsVisible||Btn("确认执行").IsEnabled)throw new InvalidOperationException("Missing user permission gate");
                consent.IsChecked=true;
                Click("确认执行");
            }
            // Evidence from the actual CSV export button, not the in-memory preview.
            var reports=new Dictionary<string,string>();
            string[][] ReadReport(){
                var assets=Path.Combine(RuntimePaths.TestDirectory!,"reports","assets");
                Click("导出操作清单");
                var file=Directory.GetFiles(assets,"*.csv").Except(reports.Keys).Single();
                reports.Add(file,MediaEngine.Hash(file));
                using var csv=new Microsoft.VisualBasic.FileIO.TextFieldParser(file,Encoding.UTF8);
                csv.SetDelimiters(",");
                var rows=new List<string[]>();
                while(!csv.EndOfData)rows.Add(csv.ReadFields()!);
                if(rows.Any(r=>r.Length!=14)||rows[0][0]!="阶段"||rows[0][12]!="SHA-256（空白未计算）")
                    throw new InvalidDataException("Unexpected inventory CSV");
                var origin=rows.Where(r=>r[0]=="建立副本时").ToDictionary(x=>x[5]);
                if(origin.Count!=8||baseline.Keys.Any(n=>origin[n][4]!=(chosen.Contains(n)?"已核验复制":"未选保留")||
                    (chosen.Contains(n)&&origin[n][12]!=baseline[n].Digest)))throw new InvalidDataException("Origin selection mismatch");
                if(consent.IsChecked!=false||Btn("确认执行").IsEnabled||reports.Any(r=>MediaEngine.Hash(r.Key)!=r.Value))
                    throw new InvalidDataException("Unexpected consent or previous report changed");
                return rows.Skip(1).ToArray();
            }
            var verifyReports=Version.Parse(args[0])>=new Version(0,37,1);
            string cancelledId="";
            ChooseRows(one,two);Click("预览批量改名");
            Check(plan.Items.Count==2&&plan.Items.Cast<AssetMove>().All(r=>r.Digest==baseline[r.Name].Digest)&&Restored(),"03-20.03 双项预览绑定真实素材摘要且未改名");
            consent.IsChecked=true;
            if(verifyReports){
                var previewRows=ReadReport().Where(r=>r[0]=="操作预览").ToArray();
                cancelledId=previewRows.Select(r=>r[2]).Distinct().Single();
                Check(previewRows.Length==2&&Guid.TryParseExact(cancelledId,"N",out _)&&previewRows.All(r=>r[4]=="改名"&&
                    r[12]==baseline[r[5]].Digest)&&Restored(),"03-20.03 导出双项预览后撤回同意，清单可解析并区分已选与未选原件");
                consent.IsChecked=true;
            }
            Click("取消预览");
            if(verifyReports)Check(!ReadReport().Any(r=>r[0] is "操作预览" or "批次记录"),
                "03-20.03 取消后导出无预览及执行记录，未残留过时动作");
            Check(Restored()&&db.LastAssetBatch(work)==null&&consent.IsChecked==false,"03-20.03 取消撤销本轮确认，未建立变更批次");
            ChooseRows(one,two);Click("预览批量改名");Confirm();
            Check(File.Exists(Copy("桥北 第03集.mp4"))&&File.Exists(Copy("桥北 第04集.mp4"))&&!File.Exists(Copy(one))&&!File.Exists(Copy(two)),"03-20.03 重新确认后仅两份副本改名");
            ChooseRows(dup);Click("预览隔离重复");
            Check(plan.Items.Cast<AssetMove>().Single().Keeper==keep,"03-20.03 重复预览明确保留项");
            Confirm();
            Check(File.Exists(Copy(keep))&&!File.Exists(Copy(dup))&&grid.Items.Count==3,"03-20.03 确认后只隔离重复项");
            if(verifyReports){
                var executed=ReadReport().Where(r=>r[0]=="批次记录").ToArray();
                Check(executed.Length==3&&executed.Select(r=>r[2]).Distinct().Count()==2&&
                    executed.All(r=>r[2]!=cancelledId&&r[3]=="已完成"&&r[7]=="已完成"&&r[8]==r[6]&&r[9]==r[5]&&r[12]==baseline[r[5]].Digest)&&
                    executed.Single(r=>r[4]=="隔离")[10]==keep,"03-20.03 两批已执行清单含恢复原名、指纹与唯一保留项，不沿用取消批次");
            }
            Click("打开工作副本");Click("撤销上一批");Confirm();
            Check(File.Exists(Copy(dup))&&MediaEngine.Hash(Copy(dup))==baseline[dup].Digest,"03-20.03 重开工作副本并根据摘要还原隔离项");
            Click("撤销上一批");Confirm();
            Check(Restored()&&Original()&&!Btn("撤销上一批").IsEnabled,"03-20.03 通过发布版界面选择、预览、取消、重确认及逆序撤销，全程八份原件与未选项摘要及修改时间不变");
            if(verifyReports){
                var afterUndo=ReadReport();
                var changes=afterUndo.Where(x=>x[0]=="批次记录").ToArray();
                Check(changes.Length==3&&changes.All(x=>x[3]=="已撤销"&&x[7]=="已撤销"&&x[8]==""&&x[9]=="")&&
                    afterUndo.Count(x=>x[0]=="当前盘点")==4&&reports.Count==4&&Restored()&&Original(),
                    "03-20.03 逆序撤销后清单消除恢复指令，四份阶段报告互不覆盖且复查摘要不变");
            }
            Check(window.Width==window.MinWidth&&window.Height==window.MinHeight&&window.Width==900&&window.Height==600,"08-47.05 最小主窗口 900x600");
            var labels=nav.Children.OfType<Button>().Select(x=>AutomationProperties.GetName(x)).ToArray();
            foreach(var label in labels)Pick(label);
            Check(labels.Length==35&&labels.Distinct().Count()==pages.Items.Count,"08-47.05 35 个侧栏逐一实际进入，标题及承载页面可见且尺寸有效");
            Pick("追番库");
            Click("切换上传");
            Check(Get<TextBlock>("Status").Text.Contains("请先选择番剧")&&db.Shows().Count==0,"08-47.05 未选择番剧时禁止改上传权限且给出提示");
            Pick("审核中心");Click("预览");
            Check(Find<TextBlock>(window).Any(x=>x.Text.Contains("请先选择受理稿"))&&db.ReviewHistory().Count==0,"08-47.05 无受理稿仅提示，不登记审核");
            Pick("队列调度");Click("只看计划");
            Check(db.Control().Intent=="stopped"&&!db.Jobs().Any(),"08-47.05 预览调度不启动队列");
            Pick("合集修复演练");
            Check(!Btn("锁内复查并写入模拟库").IsEnabled,"08-47.05 未预检时不允许写入");
            // Exercise the real sidebar and locate each scenario's representative action.
            // Destructive or permission-bound actions are NOT invoked by the sweep.
            const string paths="""
01-01 环境与路径 安装核对
01-02 队列调度 启动已保存的离线队列
01-03 后台接续 记录接续点
01-04 概览 全部停止
01-05 追番库 暂停/恢复选中番
01-06 后台接续 刷新接续
01-07 备份与恢复 检查写保护与租约
02-08 发现与缺集 主线读取目录
02-09 追番库 切换下载
02-10 发现与缺集 当日快线
02-11 站点监测 导入本机快照
02-12 站点监测 刷新观察列表
02-13 名称记录 到追番库核对
02-14 追番库 素材对账
03-15 逐集进度 刷新逐集表
03-16 素材盘点 选择目录并只读盘点
03-17 逐集进度 整部缺集去收件
03-18 下载等待 刷新等待
03-19 样片接收 复核到件档案
03-20 素材盘点 预览批量改名
04-21 队列调度 保存模式
04-22 队列调度 只看计划
04-23 后台渲染 查看完成证据
04-24 后台渲染 批量出片与配方
04-25 后台渲染 批量出片与配方
04-26 模拟投稿记录 模拟频控 -702
05-27 档案汇总 导入稿件页
05-28 合集核对 载入离线快照
05-29 合集修复演练 重新核实并继续
05-30 历史稿件核对 核对本轮分页
05-31 合集核对 刷新排序任务
05-32 合集修复演练 锁内复查并写入模拟库
06-33 投稿准备 本机预检
06-34 传输进度 仅传输，暂缓新提交
06-35 待核实回执 仅重新回查
06-36 每日投稿统计 刷新统计
06-37 模拟投稿记录 模拟限额 137022
06-38 模拟投稿记录 请求立即校验
07-39 审核中心 补源与逐条修订
07-40 审核中心 登记回查
07-41 模拟复核 请求立即核对选中季
07-42 审核中心 仅恢复所选集
07-43 审核中心 恢复所选番剧（仅追踪）
07-44 追番库 切换追踪
07-45 审核中心 旧稿处置演练
08-46 清理演练 隔离选中样本
08-47 连续运行记录 交接历史
""";
            var ids=new HashSet<string>();
            foreach(var row in paths.Split('\n')){
                var parts=row.Trim().Split(' ',3);
                if(!ids.Add(parts[0])||int.Parse(parts[0][3..])!=ids.Count)throw new InvalidDataException("Scenario "+row);
                Pick(parts[1]);
                if(parts[0]=="02-11"&&Version.Parse(args[0])>=new Version(0,33,0)){
                    var shelf=Btn("多源追番");shelf.BringIntoView();Update();
                    Check(shelf.IsVisible&&shelf.IsEnabled&&shelf.ActualHeight>0,"多源追番 · 站点监测入口可用");
                }
                var action=Btn(parts[2]);
                action.BringIntoView();Update();
                Check(action.IsVisible&&action.ActualHeight>0&&action.ActualWidth>0,$"08-47.05 入口 {parts[0]} {parts[1]} → {parts[2]} · "+(action.IsEnabled?"可用":"禁用"));
            }
            Check(ids.Count==47&&Original()&&Restored()&&db.Control().Intent=="stopped"&&db.Jobs().Count==0&&db.Submissions().Count==0,
                "08-47.05 发布版最小窗口 47 场景入口逐条定位，原生选择取消、权限阻断及撤回均实测，未启动任务");
#if SWEEP38
            // Follow the normal modal path entirely on the harness' private desktop.
            var folder=Directory.CreateTempSubdirectory("xuji-window-six-").FullName;
            foreach(var f in Directory.GetFiles(Path.Combine(job,"six")))File.Copy(f,Path.Combine(folder,Path.GetFileName(f)));
            db.UpsertLibraryShow("Sweep38","星港","星港",[],"");
            db.SetPermission("Sweep38","tracking",true);
            db.SaveBangumiCalendar(BangumiCalendar.Parse(ShelfFiles.ReadSnapshot(folder,"calendar.json")));
            db.BindBangumi("Sweep38",380001);
            void InvokeButton(Button b){
                b.BringIntoView();Update();
                if(!b.IsEnabled||!b.IsVisible||b.ActualHeight<=0)throw new InvalidDataException("Hidden control: "+b.Name);
                b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Update();
            }
            void Dialog<T>(Button button,Action<T> use) where T:Window{
                Exception? error=null;bool entered=false;
                var start=app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                    var dlg=app.Windows.OfType<T>().SingleOrDefault();
                    if(dlg==null)return;
                    entered=true;
                    try{use(dlg);}catch(Exception ex){error=ex;}
                    finally{dlg.Close();}
                }));
                // Do not pump the queued callback until the dialog is open.
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!entered){start.Abort();throw new InvalidOperationException("No dialog: "+typeof(T).Name);}
                if(error!=null)throw new InvalidDataException("Dialog failed",error);
            }
            Pick("站点监测");
            var openShelf=Btn("多源追番");
            var delay=Stopwatch.StartNew();
            while((delay.ElapsedMilliseconds<500||!openShelf.IsEnabled)&&delay.ElapsedMilliseconds<5000){Update();Thread.Sleep(15);}
            Dialog<MultiSourceWindow>(openShelf,shelf=>{
                shelf.Width=shelf.MinWidth;shelf.Height=shelf.MinHeight;Update();
                var pages38=Find<TabControl>(shelf).First();
                pages38.SelectedIndex=1;Update();
                var calendar=Find<BangumiPanel>(shelf).Single();
#if WEEK40
                var weekOpen=(Button)calendar.FindName("BgmWeek");
                Check(weekOpen.IsVisible&&weekOpen.IsEnabled&&weekOpen.ActualWidth>0,"整周入口 · 最小窗口可从名单打开整周追番");
                Dialog<WeekWindow>(weekOpen,week=>{
                    week.Width=week.MinWidth;week.Height=week.MinHeight;Update();
                    var grid=(DataGrid)week.FindName("WeekRows");
                    var watch=Stopwatch.StartNew();
                    while((grid.ItemsSource==null||!grid.IsEnabled)&&watch.ElapsedMilliseconds<12000){Thread.Sleep(15);Update();}
                    var bound=grid.Items.Cast<WeekRow>().Single(x=>x.Show=="Sweep38");
                    grid.SelectedItem=bound;Update();
                    Check(grid.ActualHeight>55&&bound is {CanSearch:true,Bound:true,Subject:380001,Weekday:3}&&
                        ((Button)week.FindName("WeekSweep")).IsEnabled&&!((Button)week.FindName("WeekBind")).IsEnabled,
                        "整周入口 · 已有关联保持本季周三，选中后允许联搜但不能覆盖归属");
                });
#endif
                ((ComboBox)calendar.FindName("BgmLibrary")).SelectedIndex=0;Update();
                InvokeButton((Button)calendar.FindName("BgmSearch"));
                var sweep=Find<Button>(shelf).Single(x=>x.Name=="OpenSweep");
                Check(pages38.SelectedIndex==2&&sweep.IsEnabled&&sweep.IsVisible&&sweep.ActualWidth>0,
                    "六源入口 · 站点监测进入多源追番，名单所选番进入搜索，最小窗口联搜可用");
                Dialog<SweepWindow>(sweep,dialog=>{
                    T Control<T>(string name) where T:FrameworkElement=>(T)dialog.FindName("Sweep"+name);
                    void RunButton(string name){
                        InvokeButton(Control<Button>(name));
                        var timer=Stopwatch.StartNew();
                        while(!Control<Button>("Browse").IsEnabled&&timer.ElapsedMilliseconds<12000){Thread.Sleep(15);Update();}
                        if(!Control<Button>("Browse").IsEnabled)throw new TimeoutException("联搜未返回");
                    }
                    dialog.Width=dialog.MinWidth;dialog.Height=dialog.MinHeight;Update();
                    Control<TextBox>("Path").Text=Path.Combine(folder,"six.json");RunButton("Preview");
                    Check(Control<DataGrid>("Rows").Items.Count==6&&Control<DataGrid>("Routes").Items.Count==6&&
                        !Control<Button>("Apply").IsEnabled,"六源入口 · 最小联搜窗口六个匹配与六集预览，不代替确认");
                    Control<CheckBox>("Confirm").IsChecked=true;RunButton("Apply");
                    Check(Control<TextBlock>("Status").Text.Contains("已写入 6"),"六源入口 · 确认写入六份本机匹配");
                });
                Update();
                var found=Find<DataGrid>(shelf).Single(x=>x.Name=="SourceHits");
                Check(found.Items.Cast<SourceCandidate>().Count(h=>h.Bound)==6,"六源入口 · 关闭后自动刷新候选对应关系");
                pages38.SelectedIndex=3;Update();
                var episodes=Find<DataGrid>(shelf).Single(x=>x.Name=="SourceEpisodes").Items.Cast<SourceRoute>().ToArray();
                Check(episodes.Select(r=>r.Episode).SequenceEqual([1,2,3,4,5,6])&&episodes.Select(r=>r.Source).Distinct().Count()==6&&
                    episodes.All(r=>!r.Attachment),"六源入口 · 按集追踪显示六个来源各优先一集，均仅观察");
#if DESK39
                var deskButton=Find<Button>(shelf).Single(x=>x.Name=="OpenSeasonDesk");
                Check(deskButton.IsVisible&&deskButton.IsEnabled&&deskButton.ActualWidth>0,"按季入口 · 六源联搜后可从追踪页打开");
                Dialog<SeasonDeskWindow>(deskButton,desk=>{
                    desk.Width=desk.MinWidth;desk.Height=desk.MinHeight;Update();
                    var grid=(DataGrid)desk.FindName("DeskRows");
                    var timer=Stopwatch.StartNew();
                    while((!grid.IsEnabled||grid.Items.Count==0)&&timer.ElapsedMilliseconds<10000){Thread.Sleep(15);Update();}
                    Check(grid.ActualHeight>55&&grid.Items.Count==6&&grid.Items.Cast<DeskRow>().All(r=>!r.CanReceive&&!r.CanMirror)
                        &&!((Button)desk.FindName("DeskInbox")).IsEnabled,"按季入口 · 六源观察可查，无独立缺集依据不开放接收");
                });
#endif
            });
            Check(db.SweepHistory("Sweep38",1).Length==1&&db.Control().Intent=="stopped"&&!db.Intakes().Any()&&!db.Submissions().Any(),
                "六源入口 · 一笔历史，未执行业务或更改停机状态");
#endif
            Console.WriteLine("NOT RUN: registered user installation, live actions or 47 full business signoffs");
        }finally{
            window.AllowSessionExit();
            window.Close();
            app.Shutdown();
        }
    }
}
