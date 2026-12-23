using System.IO;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static class Recovery41 {
    // No input to the interactive desktop. Create a private non-visible desktop
    // and answer only the known confirmation dialog on our own UI thread.
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern nint CreateDesktop(string name,nint device,nint mode,uint flags,uint access,nint security);

    [DllImport("user32.dll")] static extern bool CloseDesktop(nint desktop);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    delegate bool Visit(nint hwnd,nint ctx);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint thread,Visit callback,nint ctx);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint hwnd,StringBuilder text,int length);
    [DllImport("user32.dll")] static extern nint GetDlgItem(nint hwnd,int id);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint hwnd,int msg,nint wp,nint lp);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct StartInfo {
        public int size;
        public string? reserved,desktop,title;
        public int x,y,width,height,cols,rows,fill,flags;
        public short show,cb;
        public nint reserved2,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcInfo {public nint process,thread; public uint pid,tid;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcess(string exe,StringBuilder command,nint pa,nint ta,bool inherit,uint flags,nint env,string directory,ref StartInfo info,out ProcInfo proc);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(nint process,uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(nint process,out uint result);
    [DllImport("user32.dll")] static extern nint GetThreadDesktop(uint tid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern bool GetUserObjectInformation(nint obj,int index,StringBuilder name,int bytes,out int used);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetFileInformationByHandleEx(
        Microsoft.Win32.SafeHandles.SafeFileHandle file,int infoClass,[Out] byte[] info,int length);

    static void Check(bool ok,string what){
        if(!ok)throw new InvalidDataException(what);
        Console.WriteLine("PASS 08-46.03 "+what);
    }
    [STAThread]
    static void Main(string[] args){
        if(args.Length!=5)throw new ArgumentException();
        var root=Path.GetFullPath(args[1]);
        if(!Guid.TryParseExact(Path.GetFileName(root),"N",out _)||!Path.GetDirectoryName(root)!.Equals(
            Path.GetFullPath("artifacts/recovery41"),StringComparison.OrdinalIgnoreCase))throw new IOException("Expected isolated run");
        MediaEngine.RejectLinks(root);
        RuntimePaths.TestDirectory=Path.Combine(root,"case");
        Check(Store.InstalledVersion==args[0]&&RuntimePaths.Database==Path.Combine(root,"case","offline.db"),"isolated "+args[4]+" PID="+Environment.ProcessId);
        if(args[4]=="prepare"){Prepare(args[2],args[3]).GetAwaiter().GetResult();return;}
        if(args[4]=="verify"){Verify(args[2]).GetAwaiter().GetResult();return;}
        if(args[4] is not ("hold" or "restore"))throw new InvalidOperationException();
        var stage=args[4];
        var name="XujiProof"+Path.GetFileName(root)+stage;
        var current=new StringBuilder(128);
        var log=Path.Combine(root,stage+".txt");
        if(!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,current,256,out _))throw new System.ComponentModel.Win32Exception();
        if(current.ToString()==name){
            using var file=new StreamWriter(File.Open(log,FileMode.CreateNew,FileAccess.Write,FileShare.Read)){AutoFlush=true};
            Console.SetOut(file);
            try{Console.WriteLine($"PRIVATE {name} PID={Environment.ProcessId}");RunWindow(stage=="restore");}
            catch(Exception e){Console.WriteLine(e);Environment.ExitCode=1;}
            return;
        }
        var desktop=CreateDesktop(name,0,0,0,0x01FF,0);
        if(desktop==0)throw new System.ComponentModel.Win32Exception();
        try{
            var info=new StartInfo{size=Marshal.SizeOf<StartInfo>(),desktop=name};
            var exe=Environment.ProcessPath!;
            var line=new StringBuilder(string.Join(" ",new[]{exe}.Concat(args).Select(x=>"\""+x+"\"")));
            if(!CreateProcess(exe,line,0,0,false,0x08000000,0,Environment.CurrentDirectory,ref info,out var proc))throw new System.ComponentModel.Win32Exception();
            try{
                var wait=WaitForSingleObject(proc.process,45000);
                if(File.Exists(log))Console.Write(File.ReadAllText(log));
                if(wait!=0||!GetExitCodeProcess(proc.process,out uint code)||code!=0)throw new Exception("Private UI failed "+wait);
            }finally{CloseHandle(proc.thread);CloseHandle(proc.process);}
        }finally{CloseDesktop(desktop);}
    }
    record Stamp(long Bytes,string Sha256,long Modified,long Allocated);
    static Stamp Read(string path){
        var f=new FileInfo(path);
        var info=new byte[24]; // FILE_STANDARD_INFO.AllocationSize
        using var fp=File.OpenRead(path);
        if(!GetFileInformationByHandleEx(fp.SafeFileHandle,1,info,info.Length))throw new System.ComponentModel.Win32Exception();
        return new(f.Length,MediaEngine.Hash(path),f.LastWriteTimeUtc.Ticks,BitConverter.ToInt64(info));
    }
    static string Manifest=>Path.Combine(RuntimePaths.Data,"before.json");
    static string MediaRoot=>Path.Combine(RuntimePaths.Data,"media-tests");
    static Dictionary<string,Stamp> Scan()=>Directory.GetFiles(MediaRoot,"*",SearchOption.AllDirectories)
        .ToDictionary(f=>Path.GetRelativePath(MediaRoot,f),Read);
    static void Measure(string stage,bool held){
        var baseline=JsonSerializer.Deserialize<Dictionary<string,Stamp>>(File.ReadAllText(Manifest))!;
        var current=Scan();
        var key=baseline.Keys.Single(x=>Path.GetFileName(x)=="测试番 S1 第01集.mp4");
        var name=held?Path.Combine(Path.GetDirectoryName(key)!,"xuji-output.held"):key;
        var file=current[name];
        var volume=new DriveInfo(Path.GetPathRoot(MediaRoot)!);
        var free=volume.AvailableFreeSpace;
        var initialFile=Path.Combine(RuntimePaths.Data,"initial-space.txt");
        var initial=long.Parse(File.ReadAllText(initialFile));
        Console.WriteLine($"SPACE {stage} {volume.Name} available={free} delta={free-initial} mediaAllocation={current.Values.Sum(x=>x.Allocated)} outputAllocation={file.Allocated} outputBytes={file.Bytes} sha256={file.Sha256} name={name}");
        Check(free>0&&volume.DriveType==DriveType.Fixed&&baseline.Count==5&&current.Count==baseline.Count
            &&baseline[key]==file&&baseline.Where(x=>x.Key!=key).All(x=>current.GetValueOrDefault(x.Key)==x.Value),
            stage+" 逐件路径、大小、时间、摘要及实际磁盘分配一致；不把其他进程引起的卷空间波动计为释放");
    }
    static async Task Prepare(string ffmpeg,string probe){
        using var db=new Store(RuntimePaths.Database);
        var id=await db.GenerateFixtureOutput(ffmpeg,probe);
        db.StartDrill();
        await RenderQueueRunner.RunOne(RuntimePaths.Database,default);
        var job=db.RenderJobs().Single();
        Check(job.State=="completed"&&!db.GeneratedOutputs().Single().CanHold,"真实编码成功，尚未模拟受理不能隔离");
        db.SetPermission(job.Show,"upload",true);
        db.BindDelivery(id,1,1);
        var platform=new DurableOfflinePlatform(RuntimePaths.Database+".simulated-platform.db");
        await db.ProcessDelivery(platform,default);
        db.PublishSample(id);
        db.ApplySampleOrder(id,db.SampleSnapshot(id));
        db.RequestSeasonAudit(id);db.AuditNextSeason(DateTimeOffset.UtcNow);
        Check(platform.SubmitCalls==1&&db.GeneratedOutputs().Single().CanHold,"一次离线受理及回读、排序和全序审核完成");
        db.Stop();
        var target=Path.GetDirectoryName(job.Output)!;
        File.Copy(job.Output,Path.Combine(target,"同内容未批准.mp4"));
        File.Copy(job.Source,Path.Combine(target,"其他素材.mp4"));
        var before=Scan();
        File.WriteAllText(Manifest,JsonSerializer.Serialize(before));
        foreach(var pair in before)Console.WriteLine($"ORIGINAL {pair.Key} bytes={pair.Value.Bytes} sha256={pair.Value.Sha256}");
        var space=Path.Combine(RuntimePaths.Data,"initial-space.txt");
        File.WriteAllText(space,new DriveInfo(Path.GetPathRoot(MediaRoot)!).AvailableFreeSpace.ToString());
        Measure("before",false);
    }
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject{
        foreach(var item in LogicalTreeHelper.GetChildren(root)){
            if(item is T child)yield return child;
            if(item is DependencyObject obj)foreach(var desc in Find<T>(obj))yield return desc;
        }
    }
    static void RunWindow(bool restoring){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var panel=new CleanupPanel();
        var list=Find<ListBox>(panel).Single();
        var detail=Find<TextBox>(panel).Single();
        var op=restoring?"恢复":"隔离";
        void Click(string text){
            var b=Find<Button>(panel).Single(x=>x.Content as string==text);
            if(!b.IsEnabled)throw new InvalidOperationException(text);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void Wait(){
            var deadline=DateTime.UtcNow.AddSeconds(8);
            while(list.Items.Count==0&&DateTime.UtcNow<deadline){
                app.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                Thread.Sleep(15);
            }
            if(list.Items.Count!=1)throw new Exception(detail.Text);
        }
        void Answer(bool yes){
            uint thread=GetCurrentThreadId();
            var posted=Task.Run(()=>{
                for(int i=0;i<400;i++){
                    bool sent=false;
                    EnumThreadWindows(thread,(hwnd,_)=>{
                        var title=new StringBuilder(128);
                        GetWindowText(hwnd,title,128);
                        if(title.ToString()!=op+"确认"||GetDlgItem(hwnd,6)==0||GetDlgItem(hwnd,7)==0)return true;
                        var button=yes?6:7;
                        sent=PostMessageW(hwnd,0x111,button,GetDlgItem(hwnd,button));
                        return !sent;
                    },0);
                    if(sent)return true;
                    Thread.Sleep(20);
                }
                return false;
            });
            Click(op+"选中样本");
            Check(posted.GetAwaiter().GetResult(),op+"确认框："+(yes?"是":"否"));
        }
        Click("核对自制成片");Wait();list.SelectedIndex=0;
        var item=(CleanupItem)list.SelectedItem;
        Check((restoring?item.CanRestore:item.CanHold)&&item.Bytes>0&&detail.Text.Contains(item.Hash)&&detail.Text.Contains(item.Path)
            &&detail.Text.Contains(item.Reason)&&item.ReleasedBytes==0,op+"预览显示摘要、依据、具体路径和零释放");
        Measure(op+"预览",restoring);
        Answer(false);
        Measure(op+"取消",restoring);
        using(var db=new Store(RuntimePaths.Database))
            Check(db.Events().Count(x=>x.Kind=="FIXTURE_OUTPUT_MOVE")== (restoring?1:0),op+"取消无移动事件");
        Answer(true);Wait();
        var after=(CleanupItem)list.Items[0];
        Check(after.ReleasedBytes==0&&after.Hash==item.Hash&&after.Path!=item.Path&&!File.Exists(item.Path)
            &&detail.Text.StartsWith(restoring?"已恢复":"已隔离")&&detail.Text.Contains("释放 0 B"),op+"实际更名且零释放");
        Measure(op+"成功",!restoring);
        app.Shutdown();
    }
    static async Task Verify(string ffmpeg){
        using var db=new Store(RuntimePaths.Database);
        Check(db.Control().Intent=="stopped"&&db.Events().Count(x=>x.Kind=="FIXTURE_OUTPUT_MOVE")==2
            &&db.Deliveries().Count==1&&db.Submissions().Count==1,"重开仍停机，仅两次移动，无重复受理");
        await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-xerror","-i",db.RenderJobs().Single().Output,
            "-map","0:v:0","-map","0:a:0","-f","null","-"]);
        Measure("重开全片解码通过",false);
    }
}

