using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // A route preference is not permission to touch an editor. Grant a single
    // job, on the very next start, while this UI session remains open.
    string BridgeFingerprint(RenderJob job)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{
        database=Path.GetFullPath(db.DataSource),attempt=LastBridgeRetry(job.Id),job.Id,job.Show,job.Source,job.SourceHash,job.Tail,job.TailHash,
        job.Output,recipe=PreferencesForRender(job.Id)})));

    long LastBridgeRetry(long id){
        using var query=Cmd("SELECT COALESCE(MAX(id),0) FROM events WHERE kind='RENDER_RETRY' AND detail=$0",id.ToString());
        return (long)query.ExecuteScalar()!;
    }

    public string ArmResolveBridge(long jobId,bool confirmed){
        if(!confirmed)throw new InvalidOperationException("请确认只使用独立空白本地测试工程。");
        return Atomic(()=>{
            var control=Control();
            var job=RenderJobs().Single(j=>j.Id==jobId);
            if(control.Intent!="stopped"||job.State!="queued"||PreferencesForRender(jobId).Route!=RenderRoute.Resolve)
                throw new InvalidOperationException("请先全部停止，选择已排队的 Resolve 任务。");
            Exec("""
                CREATE TABLE IF NOT EXISTS resolve_once(job_id INTEGER PRIMARY KEY,project TEXT NOT NULL,
                    generation INTEGER NOT NULL,stamp TEXT NOT NULL,pid INTEGER NOT NULL,born INTEGER NOT NULL,armed INTEGER NOT NULL);
                """);
            using var process=Process.GetCurrentProcess();
            var name="XujiScratch_"+Guid.NewGuid().ToString("N");
            Exec("INSERT OR REPLACE INTO resolve_once VALUES($0,$1,$2,$3,$4,$5,$6)",jobId,name,
                checked(control.Generation+1),BridgeFingerprint(job),process.Id,process.StartTime.ToUniversalTime().Ticks,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Event("RESOLVE_ONCE_ARM",jobId.ToString());
            return name;
        });
    }

    public void RevokeResolveBridge(long jobId)=>Atomic(()=>{
        if(!MigrationTable("resolve_once"))return false;
        using var cmd=Cmd("DELETE FROM resolve_once WHERE job_id=$0",jobId);
        if(cmd.ExecuteNonQuery()==0)return false;
        Event("RESOLVE_ONCE_REVOKE",jobId.ToString());
        return true;
    });

    static bool OwnerAlive(int pid,long born){
        try{
            using var process=Process.GetProcessById(pid);
            return !process.HasExited&&process.StartTime.ToUniversalTime().Ticks==born;
        }catch(Exception e)when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
    }

    string? ReadResolveGrant(RenderJob job,long generation){
        var fingerprint=BridgeFingerprint(job);
        using var cmd=Cmd("SELECT project,pid,born,armed FROM resolve_once WHERE job_id=$0 AND generation=$1 AND stamp=$2",
            job.Id,generation,fingerprint);
        using var row=cmd.ExecuteReader();
        if(!row.Read())return null;
        var project=row.GetString(0);
        var age=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-row.GetInt64(3);
        return age is >=0 and <1800&&project.StartsWith("XujiScratch_",StringComparison.Ordinal)
            &&Guid.TryParseExact(project["XujiScratch_".Length..],"N",out _)&&OwnerAlive(row.GetInt32(1),row.GetInt64(2))
            ?project:null;
    }

    public string? ResolveProjectName(long jobId){
        if(!MigrationTable("resolve_once"))return null;
        var control=Control();
        return RenderJobs().SingleOrDefault(j=>j.Id==jobId&&j.State=="queued") is {} job
            ?ReadResolveGrant(job,control.Generation+(control.Intent=="stopped"?1:0)):null;
    }

    internal IResolveRenderAdapter? TakeResolveBridge(RenderJob job){
        if(!MigrationTable("resolve_once"))return null;
        return Atomic<IResolveRenderAdapter?>(()=>{
            if(job.State!="running"||Control()!=("simulation",job.Generation)||!RenderJobs().Contains(job)
                ||PreferencesForRender(job.Id).Route!=RenderRoute.Resolve||!RenderStillAllowed(job))return null;
            var project=ReadResolveGrant(job,job.Generation);
            using var remove=Cmd("DELETE FROM resolve_once WHERE job_id=$0",job.Id);
            if(remove.ExecuteNonQuery()==0||project==null)return null;
            Event("RESOLVE_ONCE_TAKEN",job.Id.ToString());
            return new ResolveBridge(job,project);
        });
    }
}

// Optional, not a dependency of the default FFmpeg route. Only Resolve Studio
// 21.1+ built-in interpreter in the verified installation is supported.
// No user supplied executable, shell, script, remote command or PATH lookup.
internal sealed class ResolveBridge(RenderJob grant,string project):IResolveRenderAdapter {
    int used;
    internal static string RuntimePath{
        get{
            var program=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Blackmagic Design","DaVinci Resolve","Resolve.exe");
            if(OperatingSystem.IsWindows()&&!File.Exists(program)){
                // Read only the machine-level Resolve file association, never
                // HKCU or PATH. No registry command is ever executed.
                using var machine=Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine,Microsoft.Win32.RegistryView.Registry64);
                using var item=machine.OpenSubKey(@"SOFTWARE\Classes\ResolveDrpFile\shell\open\command");
                var value=item?.GetValue("",null,Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                if(value?.Split('"') is ["",var path," ","%1",""]&&Path.IsPathFullyQualified(path)&&
                    !path.StartsWith(@"\\")&&path.EndsWith(@"\DaVinci Resolve\Resolve.exe",StringComparison.OrdinalIgnoreCase))
                    program=path;
            }
            return Path.Combine(Path.GetDirectoryName(program)!,"ResolvePython","ResolvePython.exe");
        }
    }

    // Explicitly cache-only: verifying the optional editor must not contact
    // any network endpoint. No trust UI or permanent trust changes.
    [StructLayout(LayoutKind.Sequential)]
    struct TrustFile {
        public uint Size;
        public IntPtr Name,Handle,Subject;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct TrustData {
        public uint Size;
        public IntPtr Policy,Client;
        public uint UI,Revocation,Choice;
        public IntPtr File;
        public uint Action;
        public IntPtr State,Url;
        public uint Flags,Context;
        public IntPtr Settings;
    }
    [DllImport("wintrust.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int WinVerifyTrust(IntPtr window,ref Guid policy,ref TrustData data);

    [DllImport("wintrust.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
    [DllImport("wintrust.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr provider,uint index,int counter,uint counterIndex);
    [DllImport("wintrust.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer,uint index);

    internal static void RequireVendor(string path){
        if(!OperatingSystem.IsWindows()||!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||
            path.AsSpan(2).Contains(':')||new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)
            throw new IOException("仅支持本机安装的 Resolve。");
        MediaEngine.RejectLinks(path);
        if(!File.Exists(path))throw new FileNotFoundException("未找到 Resolve 内置运行时。");
        var policy=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var file=new TrustFile{Size=(uint)Marshal.SizeOf<TrustFile>(),Name=Marshal.StringToCoTaskMemUni(path)};
        var data=new TrustData{Size=(uint)Marshal.SizeOf<TrustData>(),UI=2,Choice=1,Action=1,Flags=0x1010};
        try{
            data.File=Marshal.AllocCoTaskMem((int)file.Size);
            Marshal.StructureToPtr(file,data.File,false);
            if(WinVerifyTrust(new IntPtr(-1),ref policy,ref data)!=0)throw new IOException("Resolve 厂商签名未通过离线校验。");
            var provider=data.State==IntPtr.Zero?IntPtr.Zero:WTHelperProvDataFromStateData(data.State);
            var signer=provider==IntPtr.Zero?IntPtr.Zero:WTHelperGetProvSignerFromChain(provider,0,0,0);
            var entry=signer==IntPtr.Zero?IntPtr.Zero:WTHelperGetProvCertFromChain(signer,0);
            // CRYPT_PROVIDER_CERT begins with cbStruct followed by aligned pCert.
            if(entry==IntPtr.Zero||Marshal.ReadInt32(entry)<2*IntPtr.Size)throw new IOException("无可验证的发布者。");
            var context=Marshal.ReadIntPtr(entry,IntPtr.Size);
            if(context==IntPtr.Zero)throw new IOException("未提供发布者证书。");
            using var cert=new System.Security.Cryptography.X509Certificates.X509Certificate2(context);
            if(!(cert.Subject.StartsWith("CN=Blackmagic Design Pty Ltd,",StringComparison.Ordinal)||
                 cert.Subject.StartsWith("CN=Blackmagic Design Pty Ltd.,",StringComparison.Ordinal)))
                throw new IOException("不是预期的厂商证书。");
        }catch(CryptographicException e){throw new IOException("无法核对厂商签名。",e);}
        finally{
            if(data.State!=IntPtr.Zero){data.Action=2;WinVerifyTrust(new IntPtr(-1),ref policy,ref data);}
            Marshal.FreeCoTaskMem(data.File);
            Marshal.FreeCoTaskMem(file.Name);
        }
    }

    internal static string EditorPath(string runtime)=>Path.GetFullPath(Path.Combine(Path.GetDirectoryName(runtime)!,"..","Resolve.exe"));
    static void VerifyEditor(string editor){
        using var current=Process.GetCurrentProcess();
        var candidates=Process.GetProcessesByName("Resolve");
        try{
            var active=candidates.SingleOrDefault(x=>x.SessionId==current.SessionId);
            if(active==null||!editor.Equals(active.MainModule?.FileName,StringComparison.OrdinalIgnoreCase))
                throw new IOException("请自行打开指定空白测试工程。");
        }finally{foreach(var item in candidates)item.Dispose();}
    }


    internal static ProcessStartInfo Command(){
        var runtime=RuntimePath;
        var start=new ProcessStartInfo(runtime){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(runtime)!,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardInputEncoding=new System.Text.UTF8Encoding(false)
        };
        foreach(var arg in new[]{"-I","-X","utf8","-c",Script})start.ArgumentList.Add(arg);
        foreach(var key in new[]{"RESOLVE_SCRIPT_API","RESOLVE_SCRIPT_LIB","PYTHONPATH","PYTHONHOME"})start.Environment.Remove(key);
        return start;
    }

    internal static void VerifyRequest(RenderJob job,ResolveRenderRequest request){
        if(request.Settings.Route!=RenderRoute.Resolve||request.Source!=job.Source||request.Tail!=job.Tail||
           request.SourceHash!=job.SourceHash||request.TailHash!=job.TailHash||
           Path.GetDirectoryName(request.Destination)!=Path.GetDirectoryName(job.Output)||
           !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(request.Destination),@"\A\.xuji-render-[0-9a-f]{32}\.resolve\.mp4\z"))
            throw new InvalidOperationException("Resolve 委托不匹配。");
        MediaEngine.ValidateOutput(request.Source,request.Tail,request.Destination);
        foreach(var file in new[]{request.Source,request.Tail,request.Destination}){
            if(!Path.IsPathFullyQualified(file)||!Path.GetExtension(file).Equals(".mp4",StringComparison.OrdinalIgnoreCase)||
                new DriveInfo(Path.GetPathRoot(file)!).DriveType!=DriveType.Fixed)
                throw new IOException("仅支持本机固定磁盘 MP4。");
        }
    }
    public async Task RenderAsync(ResolveRenderRequest request,CancellationToken cancellation){
        cancellation.ThrowIfCancellationRequested();
        if(Interlocked.Exchange(ref used,1)!=0)throw new InvalidOperationException("一次委托已用。");
        VerifyRequest(grant,request);
        var start=Command();
        var editor=EditorPath(start.FileName);
        RequireVendor(editor);
        MediaEngine.RejectLinks(start.FileName);
        using var lockRuntime=File.OpenRead(start.FileName);
        RequireVendor(start.FileName);
        VerifyEditor(editor);
        // Never target final media: editor output can arrive late after a timeout.
        var stage=request.Destination+".stage";
        if(Directory.Exists(stage)||File.Exists(stage))throw new IOException("目标暂存目录已存在。");
        MediaEngine.RejectLinks(Directory.CreateDirectory(stage).FullName);
        try{
            await Invoke(start,stage,request,cancellation);
        }finally{
            // Only remove our own empty staging folder. Never delete partial
            // media, late output or unrelated files after an interrupted job.
            try{MediaEngine.RejectLinks(stage);Directory.Delete(stage,false);}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        }
    }
    async Task Invoke(ProcessStartInfo start,string stage,ResolveRenderRequest request,CancellationToken cancellation){
        var input=JsonSerializer.Serialize(new{project,stage,request.Source,request.Tail,request.Main.Width,request.Main.Height});
        using var timer=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timer.CancelAfter(TimeSpan.FromHours(2));
        using var helper=new Process{StartInfo=start};
        cancellation.ThrowIfCancellationRequested();
        if(!helper.Start())throw new IOException("未能打开桥接工具。");
        var stdout=helper.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var stderr=helper.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try{
            await helper.StandardInput.WriteLineAsync(input.AsMemory(),timer.Token);
            await helper.StandardInput.FlushAsync(timer.Token);
            await helper.WaitForExitAsync(timer.Token);
            await Task.WhenAll(stdout,stderr).WaitAsync(timer.Token);
        }catch(OperationCanceledException)when(!cancellation.IsCancellationRequested){
            throw new TimeoutException("独立工程等待超时。");
        }finally{
            // Closing stdin signals cancellation to our own job monitor. Never
            // terminate Resolve, close the editor project, or delete its media.
            try{helper.StandardInput.Close();}catch(IOException){}
            if(!helper.HasExited&&!helper.WaitForExit(4000)){
                try{helper.Kill();}catch(InvalidOperationException)when(helper.HasExited){}
            }
        }
        cancellation.ThrowIfCancellationRequested();
        var product=Path.Combine(stage,"xuji.mp4");
        MediaEngine.RejectLinks(product);
        if(helper.ExitCode!=0||!File.Exists(product))throw new IOException("独立空白工程未就绪或未完成。");
        File.Move(product,request.Destination,false);
    }

    // Resolve 21.1 SDK: Disk library only, exact generated project, empty
    // media pool and render queue. Never switch projects or save preferences.
    internal const string Script="""
import sys, json, time, threading, os
import DaVinciResolveScript as sdk

def require(ok):
    if not ok:
        raise RuntimeError("Resolve test workspace unavailable")

q=json.loads(sys.stdin.readline())
cancel=threading.Event()
def watch():
    os.read(sys.stdin.fileno(),1)
    cancel.set()
threading.Thread(target=watch,daemon=True).start()
resolve=sdk.scriptapp("Resolve")
pm=resolve.GetProjectManager()
def local():
    db=pm.GetCurrentDatabase()
    return db.get("DbType")=="Disk" and not db.get("IpAddress")
require(local())
p=pm.GetCurrentProject()
require(p and p.GetName()==q["project"])
uid=p.GetUniqueId()
def owned():
    if not local():
        return False
    current=pm.GetCurrentProject()
    return uid and current and current.GetUniqueId()==uid and current.GetName()==q["project"]
def check():
    require(not cancel.is_set() and owned())

check()
pool=p.GetMediaPool()
root=pool.GetRootFolder()
require(root.GetClipList()==[] and root.GetSubFolderList()==[])
require(p.GetTimelineCount()==0 and not p.IsRenderingInProgress() and p.GetRenderJobList()==[])
check()
clips=[]
for path in [q["Source"],q["Tail"]]:
    check()
    loaded=pool.ImportMedia([{"FilePath":path}])
    require(loaded and len(loaded)==1)
    clips.append({"mediaPoolItem":loaded[0]})
check()
line=pool.CreateTimelineFromClips("Xuji",clips)
require(line and p.GetCurrentTimeline().GetUniqueId()==line.GetUniqueId())
check()
require(p.GetCurrentRenderMode()==1 or p.SetCurrentRenderMode(1))
require(p.SetCurrentRenderFormatAndCodec("mp4","H264"))
require(p.SetRenderSettings({"SelectAllFrames":True,"TargetDir":q["stage"],"CustomName":"xuji",
    "ExportVideo":True,"ExportAudio":True,"FormatWidth":q["Width"],"FormatHeight":q["Height"],
    "AudioCodec":"aac","AudioSampleRate":48000,"ReplaceExistingFilesInPlace":False}))
check()
require(not p.IsRenderingInProgress() and p.GetRenderJobList()==[])
require(p.GetTimelineCount()==1 and p.GetCurrentTimeline().GetUniqueId()==line.GetUniqueId())
job=p.AddRenderJob()
def ownjob():
    if not owned():
        return False
    jobs=p.GetRenderJobList()
    return len(jobs)==1 and jobs[0].get("JobId")==job and os.path.normcase(os.path.normpath(jobs[0]["TargetDir"]))==os.path.normcase(os.path.normpath(q["stage"]))
check()
require(job and ownjob() and not os.listdir(q["stage"]))
require(p.StartRendering([job],False))
while True:
    require(ownjob())
    status=p.GetRenderJobStatus(job)["JobStatus"]
    if status=="Complete":
        break
    require(status in ("Ready","Rendering"))
    if cancel.is_set():
        if status=="Rendering" and ownjob() and p.IsRenderingInProgress():
            p.StopRendering()
        raise RuntimeError("Cancelled")
    time.sleep(0.25)
""";
}

