#if !PRE_SWEEP38
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void SweepEditorUi(string fixture){
        var home=Directory.CreateTempSubdirectory("xuji-sweep-editor-").FullName;
        RuntimePaths.TestDirectory=home;
        var folder=Directory.CreateDirectory(Path.Combine(home,"合成 联搜")).FullName;
        string Local(string name)=>Path.Combine(folder,name);
        foreach(var file in Directory.GetFiles(fixture,"*.json"))File.Copy(file,Local(Path.GetFileName(file)));
        var originals=Directory.GetFiles(folder).ToDictionary(f=>f,MediaEngine.Hash);
        const int subject=380001;
        const string show="SweepEditor38";
        using var db=new Store(RuntimePaths.Database);
        if(Store.InstalledVersion is {} version)db.ActivateRelease(version);
        db.UpsertLibraryShow(show,"星港","星港",[],"");
        db.SetPermission(show,"tracking",true);
        db.SaveBangumiCalendar(BangumiCalendar.Parse(File.ReadAllText(Local("calendar.json"))));
        db.BindBangumi(show,subject);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        static void Test(bool ok,string text)=>Check(ok,"联搜清单制作 WPF · "+text);
        static T Get<T>(Window window,string name) where T:FrameworkElement=>
            window.FindName("SweepAuthor"+name) is T e&&e.IsVisible&&e.ActualHeight>0
                ?e:throw new InvalidOperationException("不可见控件 SweepAuthor"+name);
        SweepAuthorWindow Open(SourceProvider[] providers){
            var window=new SweepAuthorWindow(providers,subject,1){
                ShowActivated=false,ShowInTaskbar=false,Opacity=0,Width=750,Height=550
            };
            window.Show();window.UpdateLayout();return window;
        }
        try{
            var providers=db.SourceProviders();
            var empty=Open(providers.Select(p=>p with{Enabled=false}).ToArray());
            Test(!Get<Button>(empty,"SearchPick").IsEnabled&&!Get<Button>(empty,"Save").IsEnabled&&
                !Get<Button>(empty,"Add").IsEnabled&&Get<ComboBox>(empty,"Source").Items.Count==0,
                "停用所有来源后不可录入或保存");
            empty.Close();
            var w=Open(providers.Reverse().ToArray());
            var src=Get<ComboBox>(w,"Source");
            var rows=Get<DataGrid>(w,"Rows");
            var state=Get<TextBlock>(w,"Status");
            var name=Get<TextBox>(w,"Name");
            var search=Get<TextBox>(w,"Search");var detail=Get<TextBox>(w,"Detail");
            var line=Get<TextBox>(w,"Line");var offset=Get<TextBox>(w,"Offset");
            var save=Get<Button>(w,"Save");
            void Press(string key){
                var button=Get<Button>(w,key);
                if(!button.IsEnabled)throw new InvalidOperationException(key+" 未启用："+state.Text);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var timer=System.Diagnostics.Stopwatch.StartNew();
                while(w.IsVisible){
                    w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                    if(!w.IsVisible)break;
                    w.UpdateLayout();
                    if(src.IsEnabled)return;
                    if(timer.ElapsedMilliseconds>15000)throw new TimeoutException(state.Text);
                    Thread.Sleep(10);
                }
            }
            Test(src.Items.Cast<SourceProvider>().SequenceEqual(providers)&&name.Text=="联搜-380001-S01.json"&&
                !save.IsEnabled&&!Get<Button>(w,"Remove").IsEnabled&&rows.ActualHeight>30,
                "最小窗口展示来源优先序、季号与关联编号，空清单不可保存");
            src.SelectedValue="AniCh";
            search.Text=Local("anich-search.json");offset.Text="-2";Press("Add");
            Test(rows.Items.Count==0&&state.Text.Contains("详情"),"仅搜索不能擅自指定集号偏移");
            offset.Text="0";Press("Add");
            Test(rows.Items.Count==1&&rows.SelectedItem is SweepInput {Detail:"",Offset:0}&&save.IsEnabled,
                "可加入仅搜索来源，未选详情不生成线路");
            Press("Remove");
            Test(rows.Items.Count==0&&!save.IsEnabled&&File.Exists(Local("anich-search.json")),"移除最后一行不删除快照");
            search.Text="\""+Local("anich-search.json")+"\"";detail.Text=Local("anich-detail.json");
            offset.Text="10001";Press("Add");
            Test(rows.Items.Count==0&&state.Text.Contains("10000"),"越界偏移被拦截并保留待修正输入");
            offset.Text="0";Press("Add");
            Test(rows.Items.Count==1&&search.Text==""&&detail.Text==""&&save.IsEnabled,
                "粘贴含引号、空格的同目录路径成功，加入后清空待办");
            search.Text=Local("anich-search.json");Press("Add");
            Test(rows.Items.Count==1&&!save.IsEnabled&&state.Text.Contains("重复"),"重复来源被拒，未处理输入阻止保存");
            Press("Clear");
            var other=Path.Combine(home,"fsdm-detail.json");
            File.Copy(Local("fsdm-detail.json"),other);
            src.SelectedValue="FSDM";
            search.Text=Local("fsdm-search.json");detail.Text=other;Press("Add");
            Test(rows.Items.Count==1&&state.Text.Contains("目录")&&!save.IsEnabled,"跨目录详情不能拼入其他来源");
            detail.Text=Local("fsdm-detail.json");Press("Add");
            src.SelectedValue=providers.Single(x=>x.Name=="xfdmnext").Id;
            search.Text=Local("xfdmnext-search.json");detail.Text=Local("xfdmnext-detail.json");
            line.Text=" 简中 ";Press("Add");
            Test(rows.Items.Count==3&&rows.SelectedItem is SweepInput {Line:"简中"}&&save.IsEnabled,
                "选定简中线路与三份独立来源");
            name.Text=@"..\越界.json";
            Test(!save.IsEnabled,"文件名不得跨出工作目录");
            name.Text="sweep.json";Press("Save");
            Test(w.IsVisible&&w.SavedFile==null&&originals[Local("sweep.json")]==MediaEngine.Hash(Local("sweep.json"))&&save.IsEnabled,
                "已存在清单不覆盖，保留三行可重试");
            name.Text="新联搜.json";
            var output=Local(name.Text);
            using(File.Open(Local("anich-detail.json"),FileMode.Open,FileAccess.Read,FileShare.None)){
                Press("Save");
                Test(w.IsVisible&&!File.Exists(output)&&w.SavedFile==null&&rows.Items.Count==3,
                    "保存前复查所有成员，首行详情被占用不发布半份结果");
            }
            Press("Save");
            Test(!w.IsVisible&&w.SavedFile==output&&File.Exists(output),"解除占用后另存新清单并回传路径");
            var doc=SweepManifest.Read(output);
            var expected=SweepManifest.Read(Local("sweep.json")).Inputs.Select(item=>item with{
                Provider=providers.Single(p=>p.Name==item.Provider||p.Id==item.Provider).Name
            });
            Test(doc is {Format:1,Subject:subject,Season:1}&&doc.Inputs.SequenceEqual(expected)&&
                !File.ReadAllText(output).Contains(home),"重读核对来源、叶名、简中线和偏移，不保存绝对路径");
            var plan=db.PreviewSweep(show,1,output);
            Test(plan.CanApply&&plan.Routes.Select(x=>x.Source).SequenceEqual(db.PreviewSweep(show,1,Local("sweep.json")).Routes.Select(x=>x.Source))&&
                plan.Routes.Length==5&&plan.Routes.Last().Source=="AniCh"&&db.SourceCandidates(show,1).Length==0&&
                db.Control().Intent=="stopped"&&db.ShelfSchedules().Length==0,
                "制作结果可直接联搜三源五集，未自动绑定、登记或启动");
            Test(Directory.GetFiles(folder).Length==originals.Count+1&&originals.All(x=>MediaEngine.Hash(x.Key)==x.Value),
                "快照及原清单摘要不变，无临时文件遗留");
        }finally{app.Shutdown();}
    }
}
#endif
