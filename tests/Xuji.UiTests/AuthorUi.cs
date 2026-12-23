#if !PRE_BATCH36
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void AuthorUi(){
        var home=Directory.CreateTempSubdirectory("xuji-author-ui-").FullName;
        RuntimePaths.TestDirectory=home;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        static void Test(bool ok,string text)=>Check(ok,"制作清单 WPF · "+text);
        const string show="Star36";
        static BatchAuthorWindow Open(params SourceProvider[] providers){
            var w=new BatchAuthorWindow(show,1,providers){ShowActivated=false,ShowInTaskbar=false,Opacity=0};
            w.Show();w.UpdateLayout();
            return w;
        }
        static T Get<T>(Window w,string key) where T:FrameworkElement=>
            w.FindName("Author"+key) is T c&&c.IsVisible&&c.ActualHeight>0
                ?c:throw new InvalidOperationException("未显示 Author"+key);
        try{
            var folder=Directory.CreateDirectory(Path.Combine(home,"合成 样片")).FullName;
            var other=Directory.CreateDirectory(Path.Combine(home,"另一目录")).FullName;
            // Byte fixtures exercise file selection and SHA-256 only, not media probing.
            string Sample(string name,int value,string? dir=null){
                var path=Path.Combine(dir??folder,show+"-"+name+".mp4");
                File.WriteAllBytes(path,BitConverter.GetBytes(value));
                return path;
            }
            var main=Sample("S01E03-FSDM",1);
            var simple=Sample("S01E05",2);
            var backup=Sample("S01E03-AniCh",3);
            var wrong=Sample("S02E03",4);
            var duplicate=Sample("S01E04-AniCh",1);
            var elsewhere=Sample("S01E06",5,other);
            var hashes=new[]{main,simple,backup,wrong,duplicate,elsewhere}.ToDictionary(x=>x,MediaEngine.Hash);
            var off=new SourceProvider("off","停用","原站",0,false,null);
            var empty=Open(off);
            Test(!Get<Button>(empty,"Choose").IsEnabled&&!Get<Button>(empty,"Add").IsEnabled&&
                !Get<Button>(empty,"Save").IsEnabled&&Get<ComboBox>(empty,"Source").Items.Count==0,
                "无可用来源时不能选择、加入或保存");
            empty.Close();
            var w=Open(off,new("FSDM","原站","原站",1,true,null),new("AniCh","备选","AniCh",2,true,null));
            var source=Get<ComboBox>(w,"Source");var files=Get<TextBox>(w,"Files");
            var name=Get<TextBox>(w,"Name");var rows=Get<DataGrid>(w,"Rows");
            var status=Get<TextBlock>(w,"Status");var save=Get<Button>(w,"Save");
            var undo=Get<Button>(w,"Undo");var example=Get<TextBlock>(w,"Example");
            void Press(string action){
                var button=Get<Button>(w,action);
                if(!button.IsEnabled)throw new InvalidOperationException(action+" 未启用："+status.Text);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var clock=System.Diagnostics.Stopwatch.StartNew();
                while(w.IsVisible){
                    w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                    if(!w.IsVisible)break;
                    w.UpdateLayout();
                    if(source.IsEnabled)return;
                    if(clock.ElapsedMilliseconds>15000)throw new TimeoutException(status.Text);
                    Thread.Sleep(10);
                }
            }
            Test(source.Items.Count==2&&(string?)source.SelectedValue=="FSDM"&&example.Text.Contains("S01E03-FSDM.mp4")&&
                !save.IsEnabled&&!undo.IsEnabled&&!Get<Button>(w,"Add").IsEnabled,"跳过停用来源，显示当前季与来源的命名示例");
            files.Text=wrong;Press("Add");
            Test(rows.Items.Count==0&&files.Text==wrong&&!save.IsEnabled&&status.Text.Contains("季度"),"错季不加入并保留输入以便修正");
            files.Text=$"\"{simple}\"\r\n{main}";Press("Add");
            Test(rows.Items.Count==2&&files.Text==""&&save.IsEnabled&&undo.IsEnabled&&w.SavedFile==null&&
                Directory.GetFiles(folder,"*.json").Length==0,"多行路径含引号与空格，整组加入但不自动保存");
            files.Text=main;Press("Add");
            Test(rows.Items.Count==2&&!save.IsEnabled&&status.Text.Contains("重复"),"同一来源同集重复不污染首组，有未确认输入时禁止保存");
            source.SelectedValue="AniCh";
            Test(example.Text.Contains("S01E03-AniCh.mp4"),"切换来源同步更新后缀示例");
            files.Text=elsewhere;Press("Add");
            Test(rows.Items.Count==2&&!save.IsEnabled&&status.Text.Contains("目录"),"跨目录追加失败，首组不变");
            files.Text=backup+Environment.NewLine+duplicate;Press("Add");
            Test(rows.Items.Count==2&&!save.IsEnabled&&status.Text.Contains("相同内容"),"跨组不同集同内容，拒绝整组而非部分加入");
            files.Text=backup;Press("Add");
            Test(rows.Items.Count==3&&save.IsEnabled&&Get<TextBlock>(w,"Summary").Text.Contains("2 组"),"同目录同集不同来源可并列");
            Press("Undo");
            Test(rows.Items.Count==2&&save.IsEnabled&&Get<TextBlock>(w,"Summary").Text.Contains("1 组"),"撤回最后一组保留首组和原件");
            files.Text=backup;Press("Add");
            name.Text=@"..\外部.json";
            Test(!save.IsEnabled,"禁止将清单保存到样片目录之外");
            name.Text="已有.json";
            string prior=Path.Combine(folder,name.Text);
            File.WriteAllText(prior,"keep");
            Press("Save");
            Test(w.IsVisible&&w.SavedFile==null&&rows.Items.Count==3&&File.ReadAllText(prior)=="keep"&&save.IsEnabled,
                "同名文件保留，窗口和已校验的组可继续使用");
            name.Text="合并来源.json";var result=Path.Combine(folder,name.Text);
            Press("Save");
            Test(!w.IsVisible&&w.SavedFile==result&&File.Exists(result),"另存成功关闭窗口并返回新清单路径");
            var doc=BatchManifest.Read(result);
            BatchFile Row(string file,string id,int ep)=>new(id,ep,Path.GetFileName(file),hashes[file],new FileInfo(file).Length);
            Test(doc.Show==show&&doc.Season==1&&doc.Files.SequenceEqual(new[]{Row(main,"FSDM",3),Row(simple,"FSDM",5),Row(backup,"AniCh",3)})&&
                !File.ReadAllText(result).Contains("合成 样片"),"重读清单核验组内升序、来源、季集、单层文件名、字节及指纹");
            Test(hashes.All(pair=>MediaEngine.Hash(pair.Key)==pair.Value)&&Directory.GetFiles(folder,"*.tmp").Length==0&&
                Directory.GetFiles(folder,"*.json").Length==2&&File.ReadAllText(prior)=="keep","撤回和另存不改动样片、不覆盖已有文件、不遗留临时件");
        }finally{app.Shutdown();}
    }
}
#endif
