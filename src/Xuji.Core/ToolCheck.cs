using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed record ToolPair(string Encoder,string Probe,string EncoderHash,string ProbeHash,string LibrariesHash,int Libraries);
public sealed record ToolCheckResult(ToolPair Pair,DateTimeOffset Time,string State,string Stage,string Advice){
    public string EncoderVersion{get;init;}="";
    public string ProbeVersion{get;init;}="";
    public string SampleHash{get;init;}="";
    public string Tracks{get;init;}="";
    public int Frames{get;init;}
    public string StatusFor(ToolPair? current)=>current==null?"无法复核，须重新选择":Pair!=current?"已过期，路径或文件已变化":State;
}

public sealed partial class Store {
    // Keep shared-build codec DLLs as well as both executables pinned until the last child exits.
    sealed class ToolFiles:IDisposable {
        readonly List<FileStream> held=[];
        public void Dispose(){foreach(var stream in held)stream.Dispose();}
        async Task<string> Read(string path,CancellationToken token){
            token.ThrowIfCancellationRequested();
            if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                throw new InvalidDataException("工具及同目录依赖不能是链接。");
            var input=File.OpenRead(path);
            held.Add(input);
            if(input.Length==0)throw new InvalidDataException("工具或依赖为空文件。");
            return Convert.ToHexString(await SHA256.HashDataAsync(input,token));
        }
        public async Task<ToolPair> ReadPair(string encoder,string probe,CancellationToken token){
            token.ThrowIfCancellationRequested();
            if(!Path.IsPathFullyQualified(encoder)||!Path.IsPathFullyQualified(probe)||
               !Path.GetFileName(encoder).Equals("ffmpeg.exe",StringComparison.OrdinalIgnoreCase)||
               !Path.GetFileName(probe).Equals("ffprobe.exe",StringComparison.OrdinalIgnoreCase)||
               !string.Equals(Path.GetDirectoryName(encoder),Path.GetDirectoryName(probe),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请明确指定同一目录中的 ffmpeg.exe 与 ffprobe.exe。");
            string dir;
            try{dir=CatalogProbe.Folder(Path.GetDirectoryName(encoder)!);}
            catch(InvalidDataException){throw new InvalidDataException("请选择旧系统以外、不含链接或路径别名的本机独立工具目录。");}
            if(new DriveInfo(Path.GetPathRoot(dir)!).DriveType!=DriveType.Fixed)
                throw new InvalidDataException("只允许本机固定磁盘上的工具。");
            for(string? p=dir;p!=null;p=Path.GetDirectoryName(p))
                if(Directory.Exists(Path.Combine(p,"01-B站投稿流水线"))||Directory.Exists(Path.Combine(p,"02-追番监控")))
                    throw new InvalidDataException("请勿使用旧系统目录中的工具。");
            encoder=Path.Combine(dir,Path.GetFileName(encoder));
            probe=Path.Combine(dir,Path.GetFileName(probe));
            var left=await Read(encoder,token);
            var right=await Read(probe,token);
            var files=Directory.EnumerateFiles(dir,"*.dll").Take(257).Order(StringComparer.Ordinal).ToArray();
            if(files.Length>256)throw new InvalidDataException("依赖数量过多，请选择独立的 FFmpeg 工具目录。");
            var list=new StringBuilder();
            foreach(var file in files)list.Append(Path.GetFileName(file)).Append(':').Append(await Read(file,token)).Append('\n');
            var digest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(list.ToString())));
            return new(encoder,probe,left,right,digest,files.Length);
        }
    }
    public static async Task<ToolPair> InspectToolPair(string encoder,string probe,CancellationToken token=default){
        using var held=new ToolFiles();
        return await held.ReadPair(encoder,probe,token);
    }

    void InitToolCheck()=>Exec("CREATE TABLE IF NOT EXISTS tool_check(id INTEGER PRIMARY KEY CHECK(id=1),report TEXT NOT NULL)");
    public ToolCheckResult? LastToolCheck(){
        InitToolCheck();
        using var cmd=Cmd("SELECT report FROM tool_check WHERE id=1");
        return cmd.ExecuteScalar() is string json?JsonSerializer.Deserialize<ToolCheckResult>(json):null;
    }
    public async Task<ToolCheckResult> RunToolCheck(ToolPair reviewed,bool confirmed,CancellationToken cancel=default,
        TimeSpan? limit=null,IProgress<string>? progress=null){
        if(!confirmed)throw new InvalidOperationException("请核实工具来源和指纹后明确确认。");
        var duration=limit??TimeSpan.FromSeconds(45);
        if(duration<=TimeSpan.Zero||duration>TimeSpan.FromSeconds(90))throw new ArgumentOutOfRangeException(nameof(limit));
        using var scope=MediaWorkScope.Enter(db.DataSource);
        using var linked=MediaWorkScope.Link(cancel);
        var token=linked.Token;
        token.ThrowIfCancellationRequested();
        var generation=Control().Generation;
        var root=CatalogProbe.Folder(Path.GetDirectoryName(Path.GetFullPath(db.DataSource))!);
        var file=Path.Combine(root,".tool-check.lock");
        MediaEngine.RejectLinks(file);
        using var gate=new FileStream(file,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        using var timeout=new CancellationTokenSource(duration);
        using var timer=timeout.Token.Register(linked.Cancel);
        var folder=Path.Combine(root,".tool-check-"+Guid.NewGuid().ToString("N"));
        var sample=Path.Combine(folder,"sample.mp4");
        var report=new ToolCheckResult(reviewed,DateTimeOffset.UtcNow,"未完成","复核工具","请重新核对路径与 SHA-256。");
        void Step(string stage,string hint){
            report=report with{Stage=stage,Advice=hint};
            progress?.Report(stage);
            token.ThrowIfCancellationRequested();
            if(Control().Generation!=generation)throw new OperationCanceledException();
        }
        static string VersionOf(string output,string tool){
            var words=output.Split('\n')[0].Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(words.Length<3||words[0]!=tool||words[1]!="version"||words[2].Length>128)
                throw new InvalidDataException("工具版本信息不完整。");
            return words[2].Trim();
        }
        void Save()=>Exec("INSERT OR REPLACE INTO tool_check(id,report) VALUES(1,$0)",JsonSerializer.Serialize(report));
        InitToolCheck();
        Save(); // Even an interrupted process must not leave a prior green result as the latest attempt.
        using var held=new ToolFiles();
        try{
            Step("复核工具","工具或依赖已改变、被占用或不可读取。请重新核对并确认。");
            var pair=await held.ReadPair(reviewed.Encoder,reviewed.Probe,token);
            if(pair!=reviewed)throw new InvalidDataException("已确认的指纹不匹配。");
            Step("检查运行环境","请使用没有设置 FFREPORT 的环境，避免向其他目录写日志。");
            if(Environment.GetEnvironmentVariable("FFREPORT")!=null)throw new InvalidDataException();
            Step("核对版本","请安装同一发行版及配套依赖，确保工具可启动并输出一致版本。");
            report=report with{EncoderVersion=VersionOf(await MediaEngine.Run(pair.Encoder,["-version"],token),"ffmpeg")};
            report=report with{ProbeVersion=VersionOf(await MediaEngine.Run(pair.Probe,["-version"],token),"ffprobe")};
            if(report.EncoderVersion!=report.ProbeVersion)throw new InvalidDataException("两项版本不一致。");
            Step("准备临时目录","请检查本机数据目录权限与可用空间。");
            if(Directory.Exists(folder)||File.Exists(folder))throw new IOException();
            Directory.CreateDirectory(folder);
            try{
                CatalogProbe.Folder(folder);
                var gpu=GetRenderPreferences().Route==RenderRoute.Nvenc;
                string[] codec=gpu?NvencPipeline.Encode(21):["-c:v","libx264","-threads:v","2","-preset","ultrafast"];
                Step("编码合成片",gpu?"请核对 NVIDIA 显卡驱动和 FFmpeg 的 h264_nvenc、AAC 支持。未切换 CPU 编码。":"请检查磁盘空间及 FFmpeg 的 lavfi、libx264、AAC 编码支持。");
                await MediaEngine.Run(pair.Encoder,["-nostdin","-n","-v","error","-xerror","-f","lavfi","-i",
                    "testsrc2=size=320x180:rate=24:duration=1","-f","lavfi","-i","sine=frequency=440:sample_rate=48000:duration=1",
                    "-map","0:v:0","-map","1:a:0","-pix_fmt","yuv420p",..codec,"-c:a","aac",sample],token);
                MediaEngine.RejectLinks(sample);
                using var input=File.OpenRead(sample);
                report=report with{SampleHash=Convert.ToHexString(await SHA256.HashDataAsync(input,token))};
                Step("探测双轨","请检查同版 ffprobe 是否能读取 MP4、H.264 与 AAC 音视频轨道。");
                var info=await new MediaEngine(pair.Encoder,pair.Probe).Probe(sample,token);
                static bool OneSecond(double seconds)=>Math.Abs(seconds-1)<=.06;
                if(!info.StandardTracks||!info.Audio||info.Width!=320||info.Height!=180||info.AudioRate!="48000"||
                   info.VideoCodec!="h264"||info.AudioCodec!="aac"||info.PixelFormat!="yuv420p"||
                   !OneSecond(info.Duration)||!OneSecond(info.VideoLength)||!OneSecond(info.AudioLength))
                    throw new InvalidDataException("轨道参数不符。");
                report=report with{Tracks="MP4 · H.264 320×180 yuv420p · AAC 48 kHz · 1 秒 · "+(gpu?"NVIDIA NVENC":"CPU x264")};
                Step("双轨全片解码",gpu?"请核对 NVIDIA NVDEC 和 AAC 解码。":"请检查 H.264、AAC 解码支持，重新选择完整工具包。");
                string[] decode=gpu?[..NvencPipeline.Device,..NvencPipeline.Decode(info)]:["-threads:v","2","-protocol_whitelist","file"];
                var log=await MediaEngine.Run(pair.Encoder,["-nostdin","-v","error","-xerror","-err_detect","explode",
                    ..decode,"-i",sample,"-map","0:v:0","-map","0:a:0","-progress","pipe:1","-f","null","-"],token);
                string? Metric(string key)=>log.Split('\n').LastOrDefault(line=>line.StartsWith(key+"=",StringComparison.Ordinal))?.Split('=')[1];
                if(!log.TrimEnd().EndsWith("progress=end",StringComparison.Ordinal)||!int.TryParse(Metric("frame"),out var frames)||frames!=24||
                   !long.TryParse(Metric("out_time_us"),out var micros)||!OneSecond(micros/1_000_000d))
                    throw new InvalidDataException("未完整解码。");
                report=report with{Frames=frames};
            }finally{
                try{
                    CatalogProbe.Folder(folder);
                    MediaEngine.RejectLinks(sample);
                    File.Delete(sample);
                    Directory.Delete(folder,false);
                }catch{
                    report=report with{Stage="回收临时样片",Advice="请检查数据目录权限及文件占用，未递归删除。"};
                    throw;
                }
            }
            Step("复核最终指纹","依赖发生变化，请重新确认工具来源。");
            if(pair!=await InspectToolPair(pair.Encoder,pair.Probe,token))throw new InvalidDataException();
            report=report with{State="离线通过",Stage="完成",Advice="仅证明本次合成样片可编码、探测及解码，不证明实际业务或平台成功。"};
        }catch(OperationCanceledException){
            report=report with{State=timeout.IsCancellationRequested?"已超时":"已取消",Advice="未确认通过。请检查工具响应，再手动重试。"};
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
            or System.ComponentModel.Win32Exception or JsonException or KeyNotFoundException or FormatException or ArgumentException){
            report=report with{State="未通过"};
        }
        return Atomic(()=>{
            if(report.State=="离线通过"&&(token.IsCancellationRequested||Control().Generation!=generation))
                report=report with{State=timeout.IsCancellationRequested?"已超时":"已取消",Advice="诊断期间状态变化，请重新诊断。"};
            Save();
            return report;
        });
    }
}
