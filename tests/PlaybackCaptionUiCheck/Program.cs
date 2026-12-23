using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    [STAThread] static void Main(){
        var dir=Directory.CreateTempSubdirectory("Xuji-CaptionUi-").FullName;
        RuntimePaths.TestDirectory=dir;
        Console.WriteLine(dir);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        using var db=new Store(RuntimePaths.Database);
        db.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
        string mx=db.SourceProviders().Single(p=>p.Name=="MX动漫").Id;
        var hit=new SourceCandidate("show",2,mx,"MX动漫","测试番 第 2 季","/detail/1","精确",true);
        var other=hit with{Source="FSDM",Provider="番薯动漫"};
        SourceCandidate[] choices=[other,hit,hit with{Bound=false},hit with{Season=1},hit with{Show="other"},
            hit with{Verdict="疑似"},hit with{Source="unsupported"}];
        var writes=new List<(SourceCandidate,string,string)>();
        bool failRead=false,failSave=false;
        var lines=new PlaybackCaption[]{
            new("高清线路3","未知","","未知",[1]),
            new("量子备用","未知","","未知",[1,2,3]),
            new("公布版本","简中","","简中",[1,2]),
            new("固定版本","繁中","","繁中",[1,2]),
            new("旧记录","简繁","繁中","简繁",[1,2])};
        Task<PlaybackCaption[]> Read(SourceCandidate item,CancellationToken ct){
            if(failRead)throw new InvalidDataException("模拟读取失败");
            return Task.FromResult(lines);
        }
        Task Save(SourceCandidate item,string line,string caption,CancellationToken ct){
            if(failSave)throw new InvalidDataException("模拟绑定已变化");
            writes.Add((item,line,caption));return Task.CompletedTask;
        }
        PlaybackCaptionWindow Make(bool strict=false,int id=42)=>new(choices,id,"show",2,mx,strict,x=>x,Read,Save);
        Check(Find<Button>(new SourceWorkspace(),"CheckPlaybackCaptions").Content?.ToString()=="核对线路字幕…","搜索与核对入口");
        const string key="Harbor41";
        db.UpsertLibraryShow(key,"星港","星港",[],"");
        db.SetPermission(key,"tracking",true);
        db.SaveBangumiCalendar([new(41001,"Star Harbor","星港",5,2026)]);
        db.BindBangumi(key,41001);
        db.ImportSourcePage("FSDM",key,1,"""[{"title":"星港","link":"https://example.invalid/detail/41"}]""");
        db.BindSource(db.SourceCandidates(key,1).Single(),true);
        var real=PlaybackCaptionWindow.Create(db,key,1,"FSDM",x=>x);
        Check(Find<ComboBox>(real,"CaptionProviders").Items.Count==1,"从隔离番库、Bangumi、作品绑定创建窗口");
        real.Close();
        bool rejected=false;
        try{Make(id:0);}catch(InvalidOperationException){rejected=true;}
        Check(rejected,"拒绝未绑定 Bangumi");
        var window=Make();
        T Control<T>(string name)where T:FrameworkElement=>Find<T>(window,name);
        DataGrid Rows()=>Control<DataGrid>("CaptionLines");
        ComboBox Version()=>Control<ComboBox>("CaptionVersion");
        string Status()=>Control<TextBlock>("CaptionStatus").Text;
        bool Enabled(string name)=>Control<Button>(name).IsEnabled;
        void Click(string name){
            if(!Enabled(name))throw new InvalidOperationException("按钮未启用 "+name);
            Control<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        string Field(int row,string key){
            var item=Rows().Items[row];
            return (string)item.GetType().GetProperty(key)!.GetValue(item)!;
        }
        var providers=Control<ComboBox>("CaptionProviders");
        Check(providers.Items.Count==2&&providers.SelectedIndex==1,"仅列本番本季可解析且已精确选定的来源，预选当前来源");
        Click("RefreshCaptions");
        Check(Rows().Items.Count==4&&Field(0,"Line")=="量子备用","排除黑名单及其等价名");
        Check(!Enabled("ApplyCaption")&&!Enabled("ClearCaption"),"不默认确认未知字幕");
        foreach(string lang in new[]{"简中","繁中","简繁"}){
            Version().SelectedItem=lang;Click("ApplyCaption");
            Check(writes.Last()==(hit,"量子备用",lang)&&window.Saved&&Field(0,"Language")==lang&&Status().Contains("繁中候补"),"保存回显 "+lang);
        }
        Check(Field(2,"Use")=="候补"&&Field(0,"Use")=="优先","繁中候补、简繁优先");
        Snapshot(window,dir);
        Click("ClearCaption");
        Check(writes.Last()==(hit,"量子备用","")&&Field(0,"Language")=="未知"&&Field(0,"Use")=="暂不使用","清除恢复未知");
        foreach(int row in new[]{1,2,3}){
            Rows().SelectedIndex=row;
            Check(!Version().IsEnabled&&!Enabled("ApplyCaption"),"已标注线路只读 "+row);
        }
        Click("ClearCaption");
        Check(Field(3,"Language")=="简繁"&&Field(3,"Confirmation")=="—","清除旧确认不改变已有标记");
        providers.SelectedIndex=0;
        Check(Rows().Items.Count==5&&Field(0,"Line")=="高清线路3","换源刷新，不连带屏蔽同名线路");
        Check(window.Policy.Contains("只收简中")&&Field(2,"Use")=="优先"&&Field(3,"Use")=="来源排除"&&
            Field(4,"Use")=="来源排除","番薯仅纯简中可自动下载，简繁与繁中不误标优先");
        failRead=true;providers.SelectedIndex=1;
        Check(Rows().Items.Count==0&&Status().Contains("模拟读取失败")&&!Enabled("ApplyCaption"),"读失败不残留上个来源");
        window.Close();
        failRead=false;failSave=true;
        window=Make(true);
        Click("RefreshCaptions");Version().SelectedItem="繁中";Click("ApplyCaption");
        Check(!window.Saved&&Field(0,"Language")=="未知"&&Status().Contains("未保存"),"保存失败不伪造确认");
        failSave=false;Click("ApplyCaption");
        Check(Status().Contains("仅简中")&&Field(0,"Use")=="本季排除"&&Field(2,"Use")=="本季排除"&&
            Field(1,"Use")=="优先"&&Field(3,"Use")=="优先","仅简中季仍排除繁中");
        window.Close();app.Shutdown();
    }
    static void Snapshot(Window window,string dir){
        var root=(FrameworkElement)window.Content;
        var size=new Size(838,470);
        root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();
        root.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        root.UpdateLayout();
        var image=new RenderTargetBitmap(838,470,96,96,PixelFormats.Pbgra32);
        image.Render(root);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var output=File.Create(Path.Combine(dir,"editor.png"));
        png.Save(output);
    }
    static IEnumerable<DependencyObject> Tree(DependencyObject root){
        yield return root;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach(var part in Tree(child))yield return part;
    }
    static T Find<T>(DependencyObject root,string name)where T:FrameworkElement=>
        Tree(root).OfType<T>().Single(c=>c.Name==name);
    static void Check(bool ok,string label){
        if(!ok)throw new InvalidOperationException(label);
        Console.WriteLine("PASS "+label);
    }
}
