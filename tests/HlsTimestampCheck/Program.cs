using System.Globalization;
using Xuji.Core;
using static Xuji.Core.HlsTimestampRepair;

int passed=0;
void Check(bool ok,string label){
    if(!ok)throw new InvalidDataException(label);
    Console.WriteLine($"PASS {++passed} {label}");
}

// 25 fps, 25 ms initial DTS, two frames of presentation delay, 48 kHz AAC.
// Each 1.6 s block has 40 frames, 75 AAC packets and a shared 50 ms gap.
Timeline Fixture(){
    var video=Enumerable.Range(0,320).Select(i=>{
        long dts=1500+i*2400+i/40*3000;
        int offset=(i%40) switch{1=>4,2 or 3=>1,_=>2};
        return new Packet(dts+offset*2400,dts,i%40==39&&i<319?5400:2400,100,i%40==0);
    }).ToArray();
    var audio=Enumerable.Range(0,604).Select(i=>{
        long dts=1200+i*1024+Math.Min(7,i/75)*2400;
        return new Packet(dts,dts,i%75==74&&i<525?3424:1024,50,true);
    }).ToArray();
    return new("hevc",60000,2400,48000,(audio[^1].Dts+1024)/48000d,video,audio);
}
bool Fits(Timeline t,double seconds=12.8,int segments=8)=>Applicable(t,seconds,segments,default);
var good=Fixture();
Check(Fits(good)&&Fits(good,12.95),"双轨逐段对应、B 帧顺序完整、允许清单累计舍入");
Check(!Fits(good,11.9)&&!Fits(good,12.8,7)&&!Fits(good,double.NaN),"时长、分片数或清单异常时拒绝");
Check(!Fits(good with{Seconds=12.9}),"普通时长不主动改写");
var vfr=Fixture();
vfr.Video[10]=vfr.Video[10] with{Dts=vfr.Video[10].Dts+18,Pts=vfr.Video[10].Pts+18};
Check(!Fits(vfr),"段内 VFR 不能按固定帧率重排");
var duplicate=Fixture();
duplicate.Video[9]=duplicate.Video[9] with{Pts=duplicate.Video[8].Pts};
Check(!Fits(duplicate),"重复显示时间、遗漏显示帧拒绝");
var key=Fixture();
key.Video[80]=key.Video[80] with{Key=false};
Check(!Fits(key),"未落在关键帧的边界拒绝");
var drift=Fixture();
for(int i=75;i<drift.Audio.Length;i++){
    var p=drift.Audio[i];drift.Audio[i]=p with{Pts=p.Pts+24,Dts=p.Dts+24};
}
drift.Audio[74]=drift.Audio[74] with{Duration=drift.Audio[74].Duration+24};
Check(!Fits(drift),"音频与视频的累计偏移不同则拒绝");
var single=Fixture();
for(int i=0;i<single.Audio.Length;i++)single.Audio[i]=new(1200+i*1024,1200+i*1024,1024,50,true);
Check(!Fits(single),"仅视频有跳变时拒绝");
try{
    await NormalizeAsync("","","",12.8,8,null,new CancellationToken(true));
    throw new Exception("取消未抛出");
}catch(OperationCanceledException){Check(true,"取消优先于所有输入检查");}
if(args.Length==0)return 0;
if(args is not [var encoder,var source,var secondsText,var segmentText])return 2;
double advertised=double.Parse(secondsText,CultureInfo.InvariantCulture);
int segments=int.Parse(segmentText,CultureInfo.InvariantCulture);
RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-HlsRepair-").FullName;
var output=Path.Combine(RuntimePaths.TestDirectory,"verified.mp4");
var spare=Path.Combine(RuntimePaths.TestDirectory,"unused.mp4");
using var pin=File.OpenRead(source);
var modified=File.GetLastWriteTimeUtc(source);
var probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
var engine=new MediaEngine(encoder,probe);
using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(4));
var ct=limit.Token;
var before=await engine.Probe(source,ct);
Check(!await NormalizeAsync(encoder,source,source,advertised,segments,null,ct),"拒绝写回原路径");
Check(await NormalizeAsync(encoder,source,output,advertised,segments,new Reporter(),ct),"真实分片重封装通过逐包时序检查");
Console.WriteLine("隔离结果 "+output);
var after=await engine.Probe(output,ct);
Check(after.Width==before.Width&&after.Height==before.Height&&after.VideoCodec==before.VideoCodec&&
    after.Audio&&Math.Abs(after.Duration-advertised)<=.5,$"原时长 {before.Duration:F6} 秒，修正后 {after.Duration:F6} 秒");
Check(!await NormalizeAsync(encoder,source,output,advertised,segments,null,ct),"已有目标文件不覆盖");
Check(!await NormalizeAsync(encoder,output,spare,advertised,segments,null,ct)&&!File.Exists(spare),"已连续的时间戳不二次处理");

// Compare every encoded packet in track order. MP4 interleaving may change.
async Task<List<(long Position,int Size)>[]> Locate(string path){
    var text=await MediaEngine.Run(probe,["-v","error","-protocol_whitelist","file","-f","mov",
        "-show_entries","packet=stream_index,size,pos","-of","csv=p=0",path],ct);
    List<(long,int)>[] tracks=[[],[]];
    foreach(var row in text.Split('\n',StringSplitOptions.RemoveEmptyEntries)){
        var fields=row.Split(',');
        tracks[int.Parse(fields[0])].Add((long.Parse(fields[2]),int.Parse(fields[1])));
    }
    return tracks;
}
var original=await Locate(source);
var result=await Locate(output);
using(var target=File.OpenRead(output)){
    byte[] left=new byte[131072],right=new byte[left.Length];
    for(int stream=0;stream<2;stream++){
        var packets=original[stream];
        if(packets.Count!=result[stream].Count)throw new Exception("包数变化");
        for(int i=0;i<packets.Count;i++){
            ct.ThrowIfCancellationRequested();
            var a=packets[i];var b=result[stream][i];
            if(a.Size!=b.Size)throw new Exception("包长度变化");
            pin.Position=a.Position;target.Position=b.Position;
            for(int todo=a.Size;todo>0;todo-=left.Length){
                int n=Math.Min(left.Length,todo);
                pin.ReadExactly(left,0,n);target.ReadExactly(right,0,n);
                if(!left.AsSpan(0,n).SequenceEqual(right.AsSpan(0,n)))throw new Exception("媒体载荷变化");
            }
        }
        Check(packets.Count>0,$"轨道 {stream} 共 {packets.Count} 包，逐字节核对完整一致");
    }
}
Check(File.GetLastWriteTimeUtc(source)==modified&&Directory.GetFiles(RuntimePaths.TestDirectory).Length==1,
    "原件修改时间未变，仅生成一个隔离结果");
File.Delete(output);
Check(!File.Exists(output),"逐包验证完成，已释放本次测试生成的临时媒体");
return 0;

sealed class Reporter:IProgress<string>{public void Report(string value)=>Console.WriteLine(value);}
