using System.Globalization;
using Xuji.Core;

static class Program {
    static int passed;
    static void Check(bool ok,string text){
        if(!ok)throw new InvalidOperationException(text);
        Console.WriteLine($"PASS {++passed} {text}");
    }
    sealed class Reporter(Action<string> write):IProgress<string>{public void Report(string text)=>write(text);}
    static async Task Reject(Func<Task> action,string term,string text){
        try{await action();}
        catch(Exception ex)when(ex is InvalidOperationException or InvalidDataException or IOException or OperationCanceledException){
            Check(ex.Message.Contains(term,StringComparison.Ordinal),text+" · "+ex.Message);return;
        }
        throw new InvalidOperationException("未拦截 "+text);
    }
    static async Task Main(string[] args){
        var temp=new DirectoryInfo(Path.GetTempPath());
        if(temp.Root.FullName!=@"E:\"||new DirectoryInfo(AppContext.BaseDirectory).Root.FullName!=@"E:\")throw new InvalidOperationException();
        var root=Directory.CreateTempSubdirectory("Xuji-Tails-");
        try{
            RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root.FullName,"Data")).FullName;
            await Run(root.FullName,args.Single());
        }finally{
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if(root.Parent?.FullName==Path.TrimEndingDirectorySeparator(temp.FullName)&&
               root.Name.StartsWith("Xuji-Tails-",StringComparison.Ordinal)&&root.LinkTarget==null&&
               !root.EnumerateFileSystemInfos("*",SearchOption.AllDirectories).Any(x=>x.LinkTarget!=null))root.Delete(true);
        }
    }
    static async Task Run(string root,string ff){
        var folders=new MediaFolders(Path.Combine(root,"原片"),Path.Combine(root,"成片"));
        using var db=new Store(RuntimePaths.Database);
        MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),folders);
        db.ConfigureEncoder(ff);
        var engine=new MediaEngine(ff,Path.Combine(Path.GetDirectoryName(ff)!,"ffprobe.exe"));
        string F(string name)=>Path.Combine(root,name+".mp4");
        string a=F("A 黑色's 第一段"),b=F("B 白"),c=F("C 小画幅"),bad=F("静音");
        async Task Clip(string path,string color,string size="1920x1080",bool audio=true,int seconds=1){
            string[] sound=audio?["-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-c:a","aac","-ac","2"]:[];
            await MediaEngine.Run(ff,["-nostdin","-n","-v","error","-f","lavfi","-i",$"color=c={color}:s={size}:r=30",
                ..sound,"-t",seconds.ToString(),..NvencPipeline.Encode(24),path]);
        }
        async Task<double> Luma(string path,double point){
            string data=await MediaEngine.Run(ff,["-nostdin","-v","error","-ss",point.ToString(CultureInfo.InvariantCulture),
                "-i",path,"-vf","scale=16:16,signalstats,metadata=mode=print:file=-","-frames:v","1","-an","-f","null","-"]);
            var line=data.Split('\n').First(s=>s.Contains("lavfi.signalstats.YAVG="));
            return double.Parse(line.Split('=')[1].Trim(),CultureInfo.InvariantCulture);
        }
        var initial=AutoTailSettings.Read();
        Check(initial.Version==""&&initial.Quick.Length+initial.First.Length+initial.Second.Length==0,"新库默认沿用原三档");
        Check(!AutomaticTail.Available(),"未安装快速尾段时不会误报可用");
        await Clip(a,"black");await Clip(b,"white");await Clip(c,"blue","1280x720");await Clip(bad,"red",audio:false);
        await Reject(()=>AutoTailSettings.SaveAsync(initial,initial with{First=[bad]}),"音轨","无音轨不能保存");
        await Reject(()=>AutoTailSettings.SaveAsync(initial,initial with{Quick=[a,F("missing")]}),"第 2 段","缺失段给出序号");
        Check(AutoTailSettings.Read().Version==initial.Version,"保存失败不破坏原配置");
        string[] clips=Enumerable.Range(0,15).Select(i=>i%2==0?a:b).ToArray();
        var config=await AutoTailSettings.SaveAsync(initial,initial with{Quick=clips,First=[b,a],Second=[c,a,b]});
        clips[0]=b;
        var restored=AutoTailSettings.Read();
        Check(restored.Version==config.Version&&restored.Quick.Length==15&&restored.Quick[0]==a&&restored.Quick[1]==b&&
            restored.First.SequenceEqual([b,a])&&restored.Second.SequenceEqual([c,a,b])&&AutomaticTail.Available(),
            "独立读回 15 段、重复与三档顺序");
        await Reject(()=>AutoTailSettings.SaveAsync(initial,initial),"其他窗口","陈旧保存不会覆盖新配置");
        var messages=new List<string>();
        var progress=new Reporter(s=>{messages.Add(s);Console.WriteLine(s);});
        var first=await AutomaticTail.SelectAsync("",[(bad,"X"),(a,"Y")],ff,default,progress:progress);
        Check(first.Path.StartsWith(folders.Output+"\\.序集工作区\\",StringComparison.OrdinalIgnoreCase)&&
            MediaEngine.Hash(first.Path)==first.Digest&&Math.Abs((await engine.Probe(first.Path)).Duration-15)<.25,
            "快速版覆盖冲突历史并实际拼接 15 段，准确验证结果时长与指纹");
        Check(await Luma(first.Path,.4)<30&&await Luma(first.Path,1.4)>220&&await Luma(first.Path,14.4)<30,
            "首段、第二段与末段画面颜色符合保存顺序");
        var time=File.GetLastWriteTimeUtc(first.Path);
        var reused=await AutomaticTail.SelectAsync("",[],ff,default,progress:progress);
        Check(reused==first&&time==File.GetLastWriteTimeUtc(first.Path)&&messages.Any(s=>s.Contains("复用")),"重复运行复核缓存，未重新编码");
        var row=new NativeReview(66,900,1,789,"BV1Demo","测试",1,false,NativeReview.First,"");
        var original=Path.Combine(folders.Download,"《独立测试》第1集.mp4");await Clip(original,"green",seconds:3);
        string manual=MediaLibraryPaths.PrepareFolder(Path.Combine(NativeReviewMedia.OutputFolder(row.Uid),"手动"));
        var request=NativeReviewMedia.CreateRevisionRequest(db,row,original,AutoTailSettings.ReviewTail(row.Tail),Path.Combine(manual,"第一版.mp4"));
        Check(request.Tail==row.Tail&&AutoTailSettings.KindForReview(row.Tail)==AutoTailKind.First,"修订请求选择第一长版");
        var rendered=await VideoCoverFrames.RenderRevisionAsync(request,ff,progress:progress);
        Check(Math.Abs(rendered.Media.Duration-5)<.25&&await Luma(rendered.Output,3.4)>220&&await Luma(rendered.Output,4.4)<30,
            "实际 NVENC 第一长版由正片、白、黑构成");
        var next=row with{Action=NativeReview.Second};
        db.SetRenderPreferences(new(false,30){Route=RenderRoute.Nvenc,Speed=RenderSpeed.Fast});
        var second=NativeReviewMedia.CreateRevisionRequest(db,next,original,AutoTailSettings.ReviewTail(next.Tail),Path.Combine(manual,"第二版.mp4"));
        Check(second is {Route:RenderRoute.Nvenc,Speed:RenderSpeed.Fast,Crf:25,AutoQuality:false}&&request.AutoQuality,
            "手动和自动修订共用启动时读取的显卡速度与自定义 CQ");
        db.SetRenderPreferences(new(false,29){Route=RenderRoute.Nvenc,Speed=RenderSpeed.Quality});
        var mixed=await VideoCoverFrames.RenderRevisionAsync(second,ff,progress:progress);
        Check(Math.Abs(mixed.Media.Duration-6)<.25&&mixed.Media.Height==1080&&messages.Any(s=>s.Contains("统一第"))&&
            await Luma(mixed.Output,5.4)>220,"第二长版异构画幅走 NVENC，实测 1080P 和尾段顺序");
        Check(messages.Any(s=>s.Contains("快速 P3")&&s.Contains("CQ 25")&&s.Contains("统一第")),
            "启动后更改默认速度不影响已经指定 P3 和 CQ 25 的异构片尾");
        var fast=await AutoTailSettings.ResolveRevisionAsync(second,ff,default,progress);
        var quality=await AutoTailSettings.ResolveRevisionAsync(
            NativeReviewMedia.CreateRevisionRequest(db,next,original,second.Tail,second.Output),ff,default,progress);
        Check(fast.Tail!=quality.Tail&&messages.Any(s=>s.Contains("精细 P5")&&s.Contains("CQ 24")&&s.Contains("统一第"))&&
            (await AutomaticTail.SelectAsync("",[],ff,default)).Path==first.Path,"异构 P3/P5 分开缓存，同格式拷贝仍复用原文件");
        db.SetRenderPreferences(new(false,30){Route=RenderRoute.Nvenc});
        Check(LocalEpisodeRender.AutomaticPreferences() is {PreferCopy:false,Factor:30,Route:RenderRoute.Nvenc},
            "自动出片读取本机流拷贝开关和质量设置");
        AutoTailConfig? during=null;
        var output=MediaLibraryPaths.EpisodePath(folders.Output,"独立测试",1);
        var running=await LocalEpisodeRender.PrepareAsync(original,output,ff,"",new Reporter(s=>{
            if(during!=null)return;
            during=AutoTailSettings.SaveAsync(config,config with{Quick=[b,a]}).GetAwaiter().GetResult();
            db.SetRenderPreferences(new(true,18){Route=RenderRoute.Standard});
        }),default,()=>{});
        Check(running.TailHash==first.Digest&&running.Factor==30&&running.Recipe==NvencPipeline.Recipe&&
              Math.Abs(running.Media.Duration-18)<.35&&LocalEpisodeRender.Read(original,output)!=null,
            "原片探测中保存另一配方后，本集仍按原来 15 段和原显卡偏好完整渲染及验片");
        Check(LocalEpisodeRender.AutomaticPreferences() is {PreferCopy:true,Route:RenderRoute.Nvenc} preferences&&
            preferences.Factor==RenderPreferences.Default.Factor,"手动 CPU 参数不会转成无人值守 CPU 或错误的 CQ");
        var revised=during!;
        var changed=await AutomaticTail.SelectAsync("",[],ff,default);
        Check(changed.Path!=first.Path&&File.Exists(first.Path)&&await Luma(changed.Path,.4)>220,"配置更改后旧任务仍有独立可读的片尾");
        var bytes=File.ReadAllBytes(a);var mtime=File.GetLastWriteTimeUtc(a);
        bytes[^1]^=17;File.WriteAllBytes(a,bytes);File.SetLastWriteTimeUtc(a,mtime);
        await Reject(()=>AutomaticTail.SelectAsync("",[(b,new string('A',64))],ff,default),"指纹不符","相同大小和时间戳的篡改仍被识别");
        bytes[^1]^=17;File.WriteAllBytes(a,bytes);File.SetLastWriteTimeUtc(a,mtime);
        File.Move(a,a+".away");
        Check(!AutomaticTail.Available()&&AutoTailSettings.Issue(AutoTailKind.Quick)?.Contains("第 2 段")==true,"素材断档可见");
        await Reject(()=>AutomaticTail.SelectAsync("",[(b,new string('A',64))],ff,default),"第 2 段","断档不回退旧缓存、历史或默认素材");
        File.Move(a+".away",a);
        File.WriteAllText(changed.Path,"测试缓存已变化");
        await Reject(()=>AutomaticTail.SelectAsync("",[],ff,default),"凭据不符","拒绝被替换的合成缓存");
        var reset=await AutoTailSettings.SaveAsync(revised,revised with{Quick=[]});
        var history=await AutomaticTail.SelectAsync("",[(first.Path,first.Digest!),(a,MediaEngine.Hash(a))],ff,default);
        Check(history.Path==a&&reset.Second.SequenceEqual(config.Second),"复原快速版仅恢复旧历史，不选已撤销自定义缓存，不影响长版");
        var one=await AutoTailSettings.SaveAsync(reset,reset with{Quick=[b]});
        var single=await AutomaticTail.SelectAsync("",[],ff,default);
        Check(single.Path!=b&&single.Digest==MediaEngine.Hash(b)&&single.Digest==MediaEngine.Hash(single.Path),
            "单段自定义按原字节保留，后续设置无法覆盖旧任务输入");
        await Reject(async()=>await AutoTailSettings.SaveAsync(one,one with{Quick=Enumerable.Repeat(a,51).ToArray()}),
            "最多 50","第 51 段必须显式拒绝，不能静默截断");
        var many=Enumerable.Range(1,15).Select(i=>F($"独立素材 {i:D2}")).ToArray();
        for(int i=0;i<many.Length;i++)File.Copy(i%2==0?b:a,many[i]);
        var independent=await AutoTailSettings.SaveAsync(one,one with{Quick=many});
        Check(AutoTailSettings.Read().Quick.SequenceEqual(many),"十五个独立路径可顺序保存并再次读取");
        var both=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>AutomaticTail.SelectAsync("",[],ff,default)));
        Check(both[0]==both[1]&&await Luma(both[0].Path,.4)>220&&await Luma(both[0].Path,1.4)<30,
            "两个任务并发启动只产生一个合成结果，首段与排序修改一致");
        using var cancel=new CancellationTokenSource();
        var maximum=await AutoTailSettings.SaveAsync(independent,independent with{Quick=Enumerable.Repeat(a,50).ToArray()});
        await Reject(()=>AutomaticTail.SelectAsync("",[],ff,cancel.Token,progress:new Reporter(s=>{
            if(s.Contains("按已保存顺序拼接"))cancel.Cancel();
        })),"","取消拼接及时中止，保留原料与已经发布的缓存");
        var cache=Path.GetDirectoryName(Path.GetDirectoryName(first.Path)!)!;
        Check(!Directory.EnumerateDirectories(cache,"build-*").Any()&&File.Exists(a)&&File.Exists(first.Path)&&
            AutoTailSettings.Read().Version==maximum.Version,"取消后无构建临时文件，50 段设置保留");
        Check(db.Control().Intent=="stopped"&&!db.NativePosts(row.Uid).Any()&&!db.Submissions().Any(),"全程独立本机库，未登录或投稿");
    }
}
