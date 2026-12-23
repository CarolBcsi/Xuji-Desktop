using Xuji.Core;

static class ToolCheckTests {
    sealed class Signal(Action<string> receive):IProgress<string> {
        public void Report(string value)=>receive(value);
    }
    public static async Task Run(string temp,string encoder,string probe,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"toolcheck-"+Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(root,"tools.db");
        using var store=new Store(path);
        static async Task<bool> Deny(Func<Task> action){
            try{await action();return false;}
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException or IOException or ArgumentException or OperationCanceledException){return true;}
        }
        bool Clean()=>!Directory.EnumerateDirectories(root,".tool-check-*").Any();
        var old=store.Control();
        var pair=await Store.InspectToolPair(encoder,probe);
        check(pair.EncoderHash==MediaEngine.Hash(encoder)&&pair.ProbeHash==MediaEngine.Hash(probe)&&pair.LibrariesHash.Length==64&&
            store.LastToolCheck()==null,"40-06 explicit pair executable and companion fingerprints without launching");
        check(await Deny(()=>Store.InspectToolPair("ffmpeg.exe","ffprobe.exe"))&&
            await Deny(()=>Store.InspectToolPair(encoder,Path.Combine(root,"ffprobe.exe"))),"40-06 no PATH lookup or mismatched pair");
        var legacy=Path.Combine(root,"Snow Output","工具","bin");
        check(await Deny(()=>Store.InspectToolPair(Path.Combine(legacy,"ffmpeg.exe"),Path.Combine(legacy,"ffprobe.exe")))&&
            await Deny(()=>Store.InspectToolPair(@"\\bad\bin\ffmpeg.exe",@"\\bad\bin\ffprobe.exe")),"40-06 legacy subtree and network share refused");
        check(await Deny(()=>store.RunToolCheck(pair,false))&&store.LastToolCheck()==null,"40-06 missing trust confirmation launches nothing");
        var mismatch=await store.RunToolCheck(pair with{ProbeHash="changed"},true);
        check(mismatch.State=="未通过"&&mismatch.Stage=="复核工具"&&mismatch.EncoderVersion==""&&Clean(),"40-06 changed probe after approval stops before version check");
        var result=await store.RunToolCheck(pair,true);
        check(result.EncoderVersion!=""&&result.EncoderVersion==result.ProbeVersion,"40-06 real version pair "+result.EncoderVersion+" · "+result.Stage);
        check(result.SampleHash.Length==64&&result.Tracks.Contains("H.264")&&result.Tracks.Contains("AAC"),"40-07 real H264 AAC generated in private folder · "+result.Stage);
        check(result.State=="离线通过"&&result.Frames==24&&result.Tracks.Contains("320×180")&&result.Tracks.Contains("48 kHz"),
            "40-08 ffprobe dual tracks and ffmpeg strict full 24-frame decode · "+result.Stage);
        check(Clean()&&store.Control()==old&&store.ConfiguredEncoder()==null&&store.Jobs().Count==0&&store.Submissions().Count==0,
            "40-07 sample removed; no capture, configuration, business or queue side effects");
        using(var reopened=new Store(path)){
            var saved=reopened.LastToolCheck();
            check(saved==result&&saved.StatusFor(await Store.InspectToolPair(encoder,probe))=="离线通过",
                "40-09 persisted result checked against current tools on reopen");
            check(saved!.StatusFor(null)!="离线通过"&&saved.StatusFor(pair with{LibrariesHash="other"}).StartsWith("已过期")&&
                saved.StatusFor(pair with{EncoderHash="other"}).StartsWith("已过期")&&saved.StatusFor(pair with{Probe="other"}).StartsWith("已过期"),
                "40-09 missing, replaced, relocated or changed dependency never presented as current success");
        }
        using var cancel=new CancellationTokenSource();
        var interrupted=await store.RunToolCheck(pair,true,cancel.Token,progress:new Signal(stage=>{if(stage=="探测双轨")cancel.Cancel();}));
        check(interrupted.State=="已取消"&&interrupted.SampleHash.Length==64&&interrupted.Frames==0&&Clean()&&
            store.LastToolCheck()==interrupted,"40-10 cancel after encoding clears private file and replaces old success");
        var expired=await store.RunToolCheck(pair,true,limit:TimeSpan.FromMilliseconds(1));
        check(expired.State=="已超时"&&expired.Frames==0&&Clean()&&store.LastToolCheck()==expired,"40-10 bounded timeout never publishes unchecked success");
        var stopped=await store.RunToolCheck(pair,true,progress:new Signal(stage=>{
            if(stage=="双轨全片解码"){using var stopper=new Store(path);stopper.Stop();}
        }));
        check(stopped.State=="已取消"&&stopped.Tracks!=""&&stopped.Frames==0&&store.Control().Intent=="stopped"&&
            store.Control().Generation>old.Generation&&Clean()&&store.LastToolCheck()==stopped,
            "40-10 profile global stop fences decode, clears sample and persists interrupted result");
    }
}
