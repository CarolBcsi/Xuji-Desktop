using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

// Independent TS muxes can each contribute the same small time jump to both
// tracks. Only remove gaps proved by the packet clocks and the playlist together.
internal static class HlsTimestampRepair {
    internal readonly record struct Packet(long Pts,long Dts,int Duration,int Size,bool Key);
    internal sealed record Timeline(string Codec,int VideoScale,double VideoStep,int SampleRate,
        double Seconds,Packet[] Video,Packet[] Audio);

    static async Task<Timeline?> ReadAsync(string tool,string path,CancellationToken ct){
        string[] input=["-v","error","-protocol_whitelist","file","-f","mov"];
        using var json=JsonDocument.Parse(await MediaEngine.Run(tool,[..input,"-show_entries",
            "stream=codec_name,codec_type,index,time_base,r_frame_rate,nb_frames,sample_rate:format=duration",
            "-of","json",path],ct).ConfigureAwait(false));
        if(!json.RootElement.TryGetProperty("streams",out var tracks)||tracks.GetArrayLength()!=2||
           !json.RootElement.TryGetProperty("format",out var format))return null;
        static string Field(JsonElement row,string name)=>row.TryGetProperty(name,out var field)?field.ToString():"";
        static int Number(string s)=>int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out var n)?n:0;
        var v=tracks[0];var a=tracks[1];
        var codec=Field(v,"codec_name");
        int nv=Number(Field(v,"nb_frames")),na=Number(Field(a,"nb_frames")),rate=Number(Field(a,"sample_rate"));
        if(Field(v,"index")!="0"||Field(v,"codec_type")!="video"||codec is not ("h264" or "hevc")||
           Field(a,"index")!="1"||Field(a,"codec_type")!="audio"||Field(a,"codec_name")!="aac"||
           nv is <1 or >500000||na is <1 or >500000||rate is <8000 or >96000||
           Field(a,"time_base")!="1/"+Field(a,"sample_rate")||
           Field(v,"time_base").Split('/') is not ["1",var divisor]||
           Field(v,"r_frame_rate").Split('/') is not [var numerator,var denominator]||
           !double.TryParse(Field(format,"duration"),NumberStyles.Float,CultureInfo.InvariantCulture,out var seconds)||
           !double.IsFinite(seconds)||seconds is <=0 or >24000)return null;
        int scale=Number(divisor),num=Number(numerator),den=Number(denominator);
        double fps=num/(double)den;
        if(scale is <1000 or >1000000||!double.IsFinite(fps)||fps is <10 or >120)return null;
        // Multiply before dividing so 90000 * 1001 / 24000 stays exactly
        // 3753.75, including frames whose nominal time ends in half a tick.
        var data=new Timeline(codec,scale,(double)scale*den/num,rate,seconds,new Packet[nv],new Packet[na]);
        var csv=await MediaEngine.Run(tool,[..input,"-show_entries","packet=stream_index,pts,dts,duration,size,flags",
            "-of","csv=p=0",path],ct).ConfigureAwait(false);
        return ParsePackets(csv,data,ct)?data:null;
    }

    static bool ParsePackets(string csv,Timeline data,CancellationToken ct){
        int video=0,audio=0;
        Span<Range> fields=stackalloc Range[7];
        foreach(var line in csv.AsSpan().EnumerateLines()){
            if(line.IsEmpty)continue;
            ct.ThrowIfCancellationRequested();
            if(line.Split(fields,',')!=6||
               !long.TryParse(line[fields[1]],CultureInfo.InvariantCulture,out var pts)||
               !long.TryParse(line[fields[2]],CultureInfo.InvariantCulture,out var dts)||
               !int.TryParse(line[fields[3]],out var duration)||duration<=0||
               !int.TryParse(line[fields[4]],out var size)||size<=0||
               line[fields[5]] is not ("K__" or "___" or "K_" or "__"))return false;
            var packet=new Packet(pts,dts,duration,size,line[fields[5]][0]=='K');
            if(line[fields[0]] is "0"&&video<data.Video.Length)data.Video[video++]=packet;
            else if(line[fields[0]] is "1"&&audio<data.Audio.Length)data.Audio[audio++]=packet;
            else return false;
        }
        return video==data.Video.Length&&audio==data.Audio.Length;
    }

    readonly record struct Boundary(double Time,double Accumulated);
    static int Offset(Packet p,double step)=>(int)Math.Round((p.Pts-p.Dts)/step);

    static bool Scan(Packet[] packets,int scale,double step,bool video,Boundary[] cuts,CancellationToken ct){
        var first=packets[0];
        if(Math.Abs((double)first.Dts)>scale*.25||!first.Key)return false;
        int lead=Offset(first,step),start=0,last=-1,count=0;
        var shown=video?new bool[packets.Length]:null;
        for(int i=0;i<packets.Length;i++){
            ct.ThrowIfCancellationRequested();
            var p=packets[i];
            if(p.Pts< -scale||p.Dts< -scale||p.Pts>24001L*scale||p.Dts>24001L*scale)return false;
            if(i>0){
                long delta=p.Dts-packets[i-1].Dts;
                if(!video&&delta!=packets[i-1].Duration)return false;
                double jump=(delta-step)/scale;
                if(jump>=.008){
                    if(jump>.15||i-start<4||count>=cuts.Length||video&&(!p.Key||last!=i-1))return false;
                    cuts[count++]=new(p.Dts/(double)scale,(p.Dts-first.Dts-i*step)/scale);
                    start=i;
                }
            }
            // A constant cadence must fit each *whole* segment within one tick.
            if(Math.Abs(p.Dts-packets[start].Dts-(i-start)*step)>(video?1.01:0))return false;
            if(!video){
                if(p.Pts!=p.Dts)return false;
                continue;
            }
            // B-frames can be decoded out of presentation order. Their integral
            // offsets must form a permutation contained within this segment.
            int offset=Offset(p,step);
            if(offset is <0 or >16||Math.Abs(p.Pts-p.Dts-offset*step)>1.01)return false;
            int index=i+offset-lead;
            if(index<start||index>=packets.Length||shown![index])return false;
            shown[index]=true;
            last=Math.Max(last,index);
        }
        return count==cuts.Length&&packets.Length-start>=4&&
            (video?last==packets.Length-1:packets[^1].Duration==step);
    }

    internal static bool Applicable(Timeline x,double advertisedSeconds,int segments,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(segments is <4 or >20000||!double.IsFinite(advertisedSeconds)||advertisedSeconds is <=0 or >21600||
           x.Seconds-advertisedSeconds<.25||x.Video.Length<4*segments||x.Audio.Length<4*segments)return false;
        double frame=x.VideoStep/x.VideoScale;
        int samples=x.Audio[0].Duration;
        if(samples is not (1024 or 2048)||Math.Abs(x.Video.Length*frame-advertisedSeconds)>.5)return false;
        var video=new Boundary[segments-1];var audio=new Boundary[segments-1];
        if(!Scan(x.Video,x.VideoScale,x.VideoStep,true,video,ct)||
           !Scan(x.Audio,x.SampleRate,samples,false,audio,ct))return false;
        double tick=2d/x.VideoScale+1d/x.SampleRate;
        double packet=samples/(double)x.SampleRate;
        for(int i=0;i<video.Length;i++){
            if(Math.Abs(video[i].Time-audio[i].Time)>Math.Max(packet,frame)+tick||
               Math.Abs(video[i].Accumulated-audio[i].Accumulated)>tick)return false;
        }
        double endV=x.Video[0].Pts/(double)x.VideoScale+x.Video.Length*frame;
        double endA=(x.Audio[0].Dts+(long)x.Audio.Length*samples)/(double)x.SampleRate;
        return Math.Abs(endV-endA)<=packet+tick&&
            Math.Abs(Math.Max(endV+video[^1].Accumulated,endA+audio[^1].Accumulated)-x.Seconds)<=.003+tick;
    }

    static bool Preserved(Packet[] original,Packet[] result,double step,CancellationToken ct){
        if(result.Length!=original.Length)return false;
        long start=original[0].Dts;
        for(int i=0;i<original.Length;i++){
            ct.ThrowIfCancellationRequested();
            var p=original[i];var q=result[i];
            if(q.Size!=p.Size||q.Key!=p.Key||Math.Abs(q.Dts-start-i*step)>.51||
               Math.Abs(q.Pts-start-(i+Offset(p,step))*step)>.51||Math.Abs(q.Duration-step)>1.01)return false;
        }
        return true;
    }

    internal static async Task<bool> NormalizeAsync(string encoder,string source,string destination,
        double advertisedSeconds,int segments,IProgress<string>? progress,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(segments is <4 or >20000||!double.IsFinite(advertisedSeconds)||advertisedSeconds is <=0 or >21600||
           !EnvironmentCheck.Pair(encoder))return false;
        source=Path.GetFullPath(source);
        destination=Path.GetFullPath(destination);
        if(source.StartsWith(@"\\")||destination.StartsWith(@"\\")||source.AsSpan(2).Contains(':')||
           destination.AsSpan(2).Contains(':')||!File.Exists(source)||Path.Exists(destination))return false;
        MediaEngine.RejectLinks(source);
        MediaEngine.RejectLinks(destination);
        using var pin=File.OpenRead(source);
        var probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
        Timeline? before;
        try{before=await ReadAsync(probe,source,ct).ConfigureAwait(false);}
        catch(Exception ex)when(ex is IOException or JsonException){ct.ThrowIfCancellationRequested();return false;}
        ct.ThrowIfCancellationRequested();
        if(before==null||!Applicable(before,advertisedSeconds,segments,ct))return false;
        progress?.Report($"已核实 {segments-1} 处音视频同步间隙，按原帧序无损修正时间戳。");
        ct.ThrowIfCancellationRequested();
        var step=before.VideoStep.ToString("R",CultureInfo.InvariantCulture);
        var start=before.Video[0].Dts.ToString(CultureInfo.InvariantCulture);
        var video=$"setts=pts=round((N+round((PTS-DTS)/{step}))*{step})+({start}):dts=round(N*{step})+({start}):duration=round((N+1)*{step})-round(N*{step})";
        var a=before.Audio[0];
        var audio=FormattableString.Invariant($"setts=ts=N*{a.Duration}+({a.Dts}):duration={a.Duration}");
        // Publish only after verifying the new packet clocks. No source or
        // pre-existing destination is ever opened for writing.
        var stage=Path.Combine(Path.GetDirectoryName(destination)!,Guid.NewGuid().ToString("N")+".mp4");
        if(Path.Exists(stage))return false;
        try{
            await MediaEngine.Run(encoder,["-nostdin","-v","error","-xerror","-copyts","-n",
                "-protocol_whitelist","file","-f","mov","-i",source,"-map","0:v:0","-map","0:a:0","-c","copy",
                "-bsf:v",video,"-bsf:a",audio,"-video_track_timescale",before.VideoScale.ToString(CultureInfo.InvariantCulture),
                "-movflags","+faststart",stage],ct).ConfigureAwait(false);
            var after=await ReadAsync(probe,stage,ct).ConfigureAwait(false);
            if(after==null||after.Codec!=before.Codec||after.VideoScale!=before.VideoScale||after.SampleRate!=before.SampleRate||
               Math.Abs(after.Seconds-advertisedSeconds)>.75||
               !Preserved(before.Video,after.Video,before.VideoStep,ct)||
               !Preserved(before.Audio,after.Audio,a.Duration,ct))
                throw new IOException("修正后时间戳、包序或时长不符，已保留原文件。");
            ct.ThrowIfCancellationRequested();
            MediaEngine.RejectLinks(destination);
            File.Move(stage,destination,false);
            return true;
        }finally{if(File.Exists(stage))File.Delete(stage);}
    }
}
