using Xuji.Core;

internal static class LiveResume {
    sealed class Trace(int count):IProgress<string>{
        public bool SameList;
        public void Report(string line){
            if(line.StartsWith("发现同一清单的 "+count+" 份分片摘要"))SameList=true;
            if(line.StartsWith("清单 ")&&(!SameList||!line.StartsWith("清单 142 片 · 1420.0 秒")))
                throw new InvalidDataException("本次清单与直连断点不一致，保留现场");
            if(!line.Contains("://"))Note(line.Split(" · ").Length>2&&line.StartsWith("已核验")?line[..line.LastIndexOf(" · ")]:line);
        }
    }
    static void Note(string s)=>Console.WriteLine($"{DateTime.Now:HH:mm:ss} {s}");
    internal static async Task<int> Run(string ff,string lab,string input,string mode){
        if(mode is not ("系统代理" or "直连" or "自动"))return 2;
        const string title="冷淡的佐藤同学只对我撒娇";
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(20));
        var ct=stop.Token;
        try{
            var home=Path.GetFullPath(lab);
            string id=Store.FlowId("xfdmnext");
            var root=Path.Combine(home,"直连","接收缓存",id);
            MediaEngine.RejectLinks(root);
            var old=Directory.EnumerateDirectories(Path.Combine(root,"hls"))
                .Single(dir=>Directory.EnumerateFiles(dir,"??????.bin").Any()||File.Exists(Path.Combine(dir,"source.mp4")));
            var uri=new Uri(File.ReadAllText(input).Trim());
            if(uri is not {Scheme:"https",Host:"dl.playxf.top",IsDefaultPort:true,UserInfo:"",Query:"",Fragment:""}||
                !uri.AbsolutePath.EndsWith(".m3u8"))return 3;
            PlaybackLineBlocklist.Check(id,"稀饭备用-1");
            RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(home,"续传资料")).FullName;
            SourceNetwork.Mode=mode;
            var count=Directory.GetFiles(old,"??????.bin").Length;
            Note($"稀饭备用-1 · 网络 {mode} · 本机已有 {count}/142 片。只使用同一清单的直连断点。");
            var trace=new Trace(count);
            var source=await DirectMedia.DownloadAsync(uri,root,ff,trace,ct);
            if(!string.Equals(Path.GetDirectoryName(source),old,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("合流目录不一致");
            var result=await new MediaEngine(ff,Path.Combine(Path.GetDirectoryName(ff)!,"ffprobe.exe")).Probe(source,ct);
            if(!result.Audio||Math.Abs(result.Duration-1420)>1||result.Height!=1080)
                throw new InvalidDataException("实际文件音轨、时长或分辨率异常");
            var folder=MediaLibraryPaths.PrepareFolder(Path.Combine(@"E:\Snow Output\下载\.序集验片","跨网续传","稀饭",title));
            string file=Path.Combine(folder,"《"+title+"》第1集.mp4");
            File.Move(source,file,false);
            Note($"PASS 稀饭续传完成 · {result.Width}×{result.Height} · {result.Duration:F6} 秒 · {new FileInfo(file).Length} 字节 · 余分片 {Directory.GetFiles(old,"*.bin").Length}");
            return 0;
        }catch(Exception ex){
            string reason=ex is InvalidDataException or TimeoutException&&!ex.Message.Contains("://")?ex.Message:ex.GetType().Name;
            if(ex is HttpRequestException h)reason+=" "+h.HttpRequestError+" "+h.StatusCode;
            Note("未合流 · "+reason);return 4;
        }
    }
}
