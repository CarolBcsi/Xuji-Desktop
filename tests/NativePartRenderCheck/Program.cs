using System.Globalization;
using System.Text.Json;
using Xuji.Core;

if(args.Length!=1||!Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("请指定本机 FFmpeg 和 E 盘隔离临时目录。");
var root=Directory.CreateTempSubdirectory("Xuji-Parts-").FullName;
MediaEngine.RejectLinks(root);
Console.WriteLine(root);
string Folder(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
RuntimePaths.TestDirectory=Folder("模拟资料");
// Eight boundary probes and one additional 1080p multi-tail render run
// alongside the desktop's normal encoder. Keep a bound on the whole fixture.
using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(9));
var ct=limit.Token;
string ff=Path.GetFullPath(args[0]),probe=Path.Combine(Path.GetDirectoryName(ff)!,"ffprobe.exe");
using var db=new Store(RuntimePaths.Database);
db.UpsertLibraryShow("localshow","星港","星港",[],"100");
db.ConfigureEncoder(ff);
MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),new(Folder("原片"),Folder("出片")));
var engine=new MediaEngine(ff,probe);
var inputs=Folder("原片");
var raw=Path.Combine(inputs,"episode.mp4");
var quick=Path.Combine(inputs,"quick.mp4");
var first=Path.Combine(inputs,"first.mp4");
var second=Path.Combine(inputs,"second.mp4");
var row=new NativeReview(991,100,7,7701,"BV0000007701","第7话『星港』",3,false,NativeReview.Stop,"模拟");
int count=0;
void Check(bool okay,string label){
    if(!okay)throw new Exception(label);
    Console.WriteLine($"PASS {++count} {label}");
}
static string Sec(double n)=>n.ToString("0.######",CultureInfo.InvariantCulture);
static bool Near(double actual,double expected,double eps=.002)=>Math.Abs(actual-expected)<eps;
async Task Clip(string path,string video,string audio,double length){
    await MediaEngine.Run(ff,["-nostdin","-v","error","-xerror","-n","-f","lavfi","-i",video,
        "-f","lavfi","-i",audio,"-t",Sec(length),..NvencPipeline.Encode(23,RenderSpeed.Fast),
        "-g","149","-c:a","aac","-ac","2",path],ct);
}
async Task<int> Frames(string file)=>int.Parse((await MediaEngine.Run(probe,["-v","error",
    "-select_streams","v:0","-show_entries","stream=nb_frames","-of","csv=p=0",file],ct)).Trim(),CultureInfo.InvariantCulture);
async Task<double[]> Markers(string file,params int[] ids){
    var select="select='"+string.Join("+",ids.Select(i=>$"eq(n,{i})"))+"'";
    var output=await MediaEngine.Run(ff,["-nostdin","-v","error","-xerror","-hwaccel","cuda","-hwaccel_output_format","nv12",
        "-i",file,"-an","-vf",select+",crop=32:32,signalstats,metadata=print:key=lavfi.signalstats.YAVG:file=-",
        "-fps_mode","passthrough","-f","null","-"],ct);
    return output.Split('\n').Where(s=>s.StartsWith("lavfi.signalstats.YAVG="))
        .Select(s=>double.Parse(s.Split('=')[1],CultureInfo.InvariantCulture)).ToArray();
}
async Task<double> Tone(string file,double start,double duration=.20){
    var stats=await MediaEngine.Run(ff,["-nostdin","-v","error","-xerror","-ss",Sec(start),"-i",file,
        "-vn","-af",$"aresample=8000,aformat=channel_layouts=mono,atrim=duration={Sec(duration)},"+
        "astats=metadata=1:reset=0,ametadata=mode=print:key=lavfi.astats.1.Zero_crossings_rate:file=-","-f","null","-"],ct);
    return 4000*double.Parse(stats.Split('\n').Last(x=>x.StartsWith("lavfi.astats.1.Zero_crossings_rate=")).Split('=')[1],
        CultureInfo.InvariantCulture);
}
foreach(var minutes in new[]{0,-1,121}){
    try{new EpisodeSplit(minutes,AutoTailKind.Quick).Validate();throw new Exception("越界");}
    catch(InvalidDataException){Check(true,"拒绝越界分钟数 "+minutes);}
}
// The markers immediately either side of each cut are deliberately different.
// Exactly one frame starts at 120 s. Neither cut is aligned to our GOP.
string Marker(int frame,string color)=>$",drawbox=color={color}:t=fill:enable='eq(n,{frame})'";
await Clip(raw,"color=gray:s=1920x1080:r=24"+Marker(1439,"white")+Marker(1440,"red")+
    Marker(2879,"yellow")+Marker(2880,"blue"),
    "aevalsrc='0.3*sin(2*PI*t*(400+200*gte(t,60)+200*gte(t,120)))':s=48000",120+1.0/24);
await Clip(quick,"color=lime:s=640x360:r=24","sine=frequency=1200:sample_rate=48000",1);
await Clip(first,"color=cyan:s=1920x1080:r=24","sine=frequency=1400:sample_rate=48000",1);
await Clip(second,"color=magenta:s=1920x1080:r=24","sine=frequency=1600:sample_rate=48000",1);
var config=AutoTailSettings.Read();
await AutoTailSettings.SaveAsync(config,config with{Quick=[quick],First=[first],Second=[second]},ct);
var digest=MediaEngine.Hash(raw);
var original=await engine.Probe(raw,ct);
Check(await Frames(raw)==2881,"120 秒加 1 帧的合成正片");
for(int repeat=0;repeat<8;repeat++){
    if(await NativePartRender.CountAsync(ff,raw,original.Duration,[0,60,120],ct)!=3)
        throw new Exception("末帧位置不稳定");
}
Check(true,"同一原片连续 8 次确认 120 秒切点恰有一帧");
var freshSource=Path.Combine(inputs,"《星港》第7集.mp4");
File.Copy(raw,freshSource);
var freshOutput=Path.Combine(Directory.CreateDirectory(Path.Combine(Folder("出片"),"星港")).FullName,"《星港》第7集.mp4");
var freshEvidence=await LocalEpisodeRender.PrepareAsync(freshSource,freshOutput,ff,quick,null,ct,ct.ThrowIfCancellationRequested);
var freshItem=new CreatorQueueItem(17,"100","localshow",7,"星港 第7话",freshOutput,"done","pending",
    false,false,false,false,null,true);
var localEntry=new LocalQueueEntry(new("localshow",7,freshSource,new FileInfo(freshSource).Length,
    new FileInfo(freshSource).LastWriteTimeUtc),100,1,100,"星港",freshOutput,freshItem.Title,"本地","简中");
var freshProof=new CreatorFreshProof(RuntimePaths.Database,"localshow",100,1,0,0,freshEvidence.OutputHash,freshItem,"简中")
    {Local=localEntry};
freshItem=freshItem with{Fresh=freshProof};
var freshParts=await NativePartRender.RenderFreshAsync(RuntimePaths.Database,991,freshItem,
    new EpisodeSplit(1,AutoTailKind.Quick){NoTail=true},null,ct,ct.ThrowIfCancellationRequested);
var official=Path.Combine(Folder("出片"),"星港","投稿修订","991","第7集分P");
Check(freshParts.All(p=>Path.GetDirectoryName(Path.GetDirectoryName(p.File))==official),
    "预制分 P 全组从工作区进入对应番剧的正式成片目录");
int freshFrames=(await Task.WhenAll(freshParts.Select(p=>Frames(p.File)))).Sum();
Check(freshProof.Matches(freshItem)&&freshParts.Length==3&&freshParts.Select(p=>p.Number).SequenceEqual([1,2,3])&&
    freshFrames==2881&&freshParts.All(p=>MediaEngine.Hash(p.File)==p.Sha256),
    "fresh auto item uses the receipt-bound original for verified GPU split output");
int calls=0;
void Guard(){ct.ThrowIfCancellationRequested();calls++;}
var progress=new Reporter(s=>{if(s.Contains("原片 ")||s.Contains("兼容"))Console.WriteLine(s);});
var parts=await NativePartRender.RenderAsync(RuntimePaths.Database,row,raw,digest,new(1,AutoTailKind.Quick),progress,ct,Guard);
Check(parts.All(p=>Path.GetDirectoryName(Path.GetDirectoryName(p.File))==official),
    "同稿全量换 P 与预制使用同一番剧目录");
Check(parts.Length==3&&parts.Select(p=>p.Number).SequenceEqual([1,2,3])&&calls>=7,"一分钟分 P 且保留仅一帧的末段");
Check(parts[0].Start==0&&parts[1].Start==60&&parts[2].Start==120&&
    parts.Zip(parts.Skip(1)).All(x=>x.First.Start+x.First.Duration==x.Second.Start)&&
    Near(parts.Sum(p=>p.Duration),original.Duration),"时间区间无间隙或重叠");
int total=0;
foreach(var part in parts){
    int n=await Frames(part.File)-24;
    total+=n;
    var media=await engine.Probe(part.File,ct);
    Check(n==(part.Number==3?1:1440)&&media.Width==1920&&media.Height==1080&&media.Audio&&
        Near(media.Duration,part.Duration+1,.07)&&MediaEngine.Hash(part.File)==part.Sha256,$"P{part.Number} 画幅、帧数、时长、音轨和 SHA");
    double[] expect=part.Number switch{1=>[126,235,145],2=>[81,210,145],_=>[41,145]};
    var values=await Markers(part.File,part.Number==3?[0,1]:[0,n-1,n]);
    Check(values.Length==expect.Length&&values.Zip(expect).All(x=>Near(x.First,x.Second,4)),
        $"P{part.Number} 正片首尾帧及第一帧片尾亮度 "+string.Join(",",values));
    var tone=await Tone(part.File,part.Number==3?.005:.10,part.Number==3?.028:.20);
    var ending=await Tone(part.File,part.Duration+.2);
    Check(Near(tone,200+part.Number*200,40)&&Near(ending,1200,25),$"P{part.Number} 原片及片尾实测音调 {tone:F0} / {ending:F0} Hz");
}
Check(total==2881,"三段减去片尾后与正片逐帧总数一致");
foreach(var (kind,hz) in new[]{(AutoTailKind.First,1400),(AutoTailKind.Second,1600)}){
    var shortInput=kind==AutoTailKind.First?second:first;
    var fresh=row with{Aid=0,Bvid="",Collection=kind==AutoTailKind.First?101:100,
        Input=new(shortInput,0,0,MediaEngine.Hash(shortInput))};
    var single=await NativePartRender.RenderAsync(RuntimePaths.Database,fresh,shortInput,MediaEngine.Hash(shortInput),
        new(120,kind),null,ct,Guard);
    Check(single.Length==1&&Near(await Tone(single[0].File,1.2),hz,25),"120 分钟并保留短片 "+kind);
    if(fresh.Collection==101)Check(Path.GetDirectoryName(Path.GetDirectoryName(single[0].File))==
        Path.Combine(Folder("出片"),"手动投稿","账号991","合集101","第7集分P"),"独立手动分 P 可在未绑定番剧时使用");
}
var work=NativeReviewMedia.OutputFolder(row.Uid);
var previous=Directory.GetDirectories(work).Order().ToArray();
try{
    await NativePartRender.RenderAsync(RuntimePaths.Database,row,raw,new('A',64),new(1,AutoTailKind.Quick),null,ct,Guard);
    throw new Exception("摘要变化未拦截");
}catch(InvalidDataException){Check(true,"摘要变化拒绝出片");}
using(var stop=new CancellationTokenSource()){
    var cancel=new Reporter(s=>{if(s.StartsWith("P2/3 · 原片"))stop.Cancel();});
    try{
        await NativePartRender.RenderAsync(RuntimePaths.Database,row,raw,digest,new(1,AutoTailKind.Quick),cancel,stop.Token,Guard);
        throw new Exception("未响应取消");
    }catch(OperationCanceledException){Check(stop.IsCancellationRequested,"取消中止本次分 P");}
}
Check(previous.SequenceEqual(Directory.GetDirectories(work).Order())&&parts.All(x=>MediaEngine.Hash(x.File)==x.Sha256)&&
    MediaEngine.Hash(raw)==digest,"取消仅清理本次目录且原片和旧成片保持不变");
foreach(int frames in new[]{1439,1464}){
    string fractional=Path.Combine(inputs,$"source-{frames}.mp4");
    await Clip(fractional,"color=gray:s=1920x1080:r=24000/1001"+Marker(1438,"white")+Marker(1439,"red"),
        "sine=frequency=400:sample_rate=48000",frames*1001.0/24000);
    int originalFrames=await Frames(fractional);
    var clips=await NativePartRender.RenderAsync(RuntimePaths.Database,row,fractional,MediaEngine.Hash(fractional),
        new(1,AutoTailKind.Quick),null,ct,Guard);
    var lengths=new List<int>();
    foreach(var item in clips)lengths.Add(await Frames(item.File)-24);
    Check(originalFrames==frames&&lengths[0]==1439&&lengths.Sum()==frames&&clips.Length==(frames==1439?1:2),
        $"23.976 fps 分段与跨分钟末帧 · {string.Join('+',lengths)} 帧");
    Check(Near((await Markers(clips[0].File,1438)).Single(),235,4)&&
        (clips.Length==1||Near((await Markers(clips[1].File,0)).Single(),81,4)),"非整数帧率相邻切点无重叠");
}
// No split should consult a broken preset when the user selected a file or
// disabled the tail. Removing a fixture here keeps this independent of defaults.
File.Delete(quick);
var plain=await NativePartRender.RenderAsync(RuntimePaths.Database,row,raw,digest,
    new(1,AutoTailKind.Quick){NoTail=true},progress,ct,Guard);
Check(plain.Length==3&&Near(plain.Sum(p=>p.Duration),original.Duration)&&
    await Frames(plain[0].File)==1440&&await Frames(plain[1].File)==1440&&await Frames(plain[2].File)==1,
    "不拼接时跳过失效片尾，保留全部 2881 帧及仅有一帧的末段");
Check(Near(await Tone(plain[0].File,59.7),400,30)&&Near(await Tone(plain[1].File,0.1),600,30)&&
    Near(await Tone(plain[2].File,.005,.028),800,45),"纯分段无额外片尾音轨，切点两侧音调正确");
var custom=Path.Combine(inputs,"自选片尾.mkv");
await MediaEngine.Run(ff,["-v","error","-n","-i",first,"-c","copy",custom],ct);
var assignments=new EpisodePartTail[]{new(3,AutoTailKind.First,TailFile:custom),new(1,AutoTailKind.Second)};
var mixed=new EpisodeSplit(1,AutoTailKind.Quick){NoTail=true,PartTails=assignments};
mixed.Validate();
var restored=JsonSerializer.Deserialize<EpisodeSplit>(JsonSerializer.Serialize(mixed))!;
assignments[0]=new(3,AutoTailKind.Quick);
mixed.PartTails![0]=new(1,AutoTailKind.Quick);
Check(restored==mixed&&restored.GetHashCode()==mixed.GetHashCode()&&restored.TailFor(1).Tail==AutoTailKind.Second&&
    restored.TailFor(2).NoTail&&restored.TailFor(3).TailFile==custom&&
    restored!=mixed with{PartTails=assignments},"重读后的逐 P 设置按内容比较，外部修改数组不会改变已确认方案");
var combinations=await NativePartRender.RenderAsync(RuntimePaths.Database,row,raw,digest,restored,progress,ct,Guard);
Check(combinations.Length==3&&await Frames(combinations[0].File)==1440+24&&await Frames(combinations[1].File)==1440&&
    await Frames(combinations[2].File)==1+24&&Near(await Tone(combinations[0].File,60.2),1600,25)&&
    Near(await Tone(combinations[1].File,59.7),600,30)&&Near(await Tone(combinations[2].File,.25),1400,25),
    "P1 第二档、P2 默认不拼接、P3 自选片尾，逐段实测音调和帧数均符合设置");
foreach(var invalid in new EpisodePartTail[][]{[new(0,AutoTailKind.First)],[new(10001,AutoTailKind.First)],
    [new(1,AutoTailKind.First),new(1,AutoTailKind.Second)],[new(2,AutoTailKind.First,true,custom)]}){
    try{(mixed with{PartTails=invalid}).Validate();throw new Exception("逐 P 设置冲突未拒绝");}
    catch(InvalidDataException){}
}
Check(true,"逐 P 设置拒绝越界、重复和片尾方式冲突");
var unchanged=Directory.GetDirectories(work).Order().ToArray();
try{
    await NativePartRender.RenderAsync(RuntimePaths.Database,row,raw,digest,
        mixed with{PartTails=[new(3,AutoTailKind.First,TailFile:quick)]},null,ct,Guard);
    throw new Exception("缺失自选片尾仍开始出片");
}catch(InvalidDataException){
    Check(unchanged.SequenceEqual(Directory.GetDirectories(work).Order()),"第 3 P 片尾缺失时提前拒绝，不产生部分输出");
}
var variable=new EpisodeSplit(1,AutoTailKind.Quick){Seconds=17,JitterSeconds=3,TailFile=custom};
var varied=await NativePartRender.RenderAsync(RuntimePaths.Database,row,raw,digest,variable,progress,ct,Guard);
Check(varied.Length==2&&varied[0].Start==0&&varied[0].Duration is >=74 and <=80&&
    varied[1].Start==varied[0].Duration&&Near(varied.Sum(p=>p.Duration),original.Duration),
    $"1 分 17 秒 ±3 秒，第二段起点 {varied[1].Start} 秒，首尾连续");
Check(await Frames(varied[0].File)+await Frames(varied[1].File)==2881+48&&
    Near(await Tone(varied[0].File,varied[0].Duration+.25),1400,25)&&
    Near(await Tone(varied[1].File,varied[1].Duration+.25),1400,25),
    "每段使用自选 MKV 片尾，实测总帧数和两段片尾音调正确");
File.Delete(custom);
foreach(var invalid in new[]{raw,custom}){
    try{
        await NativePartRender.RenderAsync(RuntimePaths.Database,row,raw,digest,variable with{TailFile=invalid},
            null,ct,Guard);
        throw new Exception("自选片尾无效仍通过");
    }catch(Exception e)when(e is FileNotFoundException or InvalidDataException){
        Check(true,invalid==raw?"拒绝把原片再拼到每段后面":"自选片尾丢失时不回退到默认视频");
    }
}
foreach(var folder in new[]{inputs,work,Path.Combine(MediaLibraryPaths.MediaWorkRoot,"自动拼接素材")}){
    MediaEngine.RejectLinks(folder);
    if(!folder.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("只清理本次合成视频");
    foreach(var path in Directory.EnumerateFiles(folder,"*.mp4",new EnumerationOptions{
        RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint})){
        MediaEngine.RejectLinks(path);
        File.Delete(path);
    }
}
sealed class Reporter(Action<string> write):IProgress<string>{public void Report(string value)=>write(value);}
