using System.Diagnostics;
using System.Globalization;

namespace Xuji.Mosaic;

internal sealed record ScanReport(int Regions,int Frames,int MaskedFrames,string Summary);

internal sealed class MosaicVideo(string encoder,string source,string target,int width,int height,string rate,double length) {
    internal delegate List<(int X,int Y,int W,int H,float Score)> Detector(byte[] frame);
    readonly record struct Box(int X,int Y,int Right,int Bottom);
    readonly record struct Hit(int Frame,Box Area);
    const int Size=640;
    static int Inner(int dim,int longest)=>Math.Clamp((int)Math.Round(dim*Size/(4d*longest))*4,4,Size);

    // Both passes use the same timeline. The second pass consumes exactly
    // one mask per frame, including empty masks for sections with no hits.
    internal ScanReport ProcessVideo(Detector detect,Action<string> status){
        if(!Path.IsPathFullyQualified(source)||!Path.IsPathFullyQualified(target)||!Path.IsPathFullyQualified(encoder)
           ||File.Exists(target)||!File.Exists(source)||!File.Exists(encoder)
           ||width is <64 or >8192||height is <64 or >8192||width%2!=0||height%2!=0
           ||!double.IsFinite(length)||length<=0||length>43200
           ||rate.Split('/') is not [var n,var d]||!int.TryParse(n,NumberStyles.None,null,out int numerator)
           ||!int.TryParse(d,NumberStyles.None,null,out int denominator)||denominator<=0)
            throw new InvalidDataException("视频路径、帧率或画面尺寸无效。");
        double fps=(double)numerator/denominator;
        if(fps<1||fps>120)throw new InvalidDataException("暂不支持该帧率。");
        int w=Inner(width,Math.Max(width,height)),h=Inner(height,Math.Max(width,height));
        int dx=(Size-w)/2,dy=(Size-h)/2;
        string timing=$"setpts=PTS-STARTPTS,fps=fps={rate}:round=near";
        string filter=$"{timing},scale={w}:{h}:flags=bicubic,pad=640:640:{dx}:{dy}:color=0x727272,format=rgb24";
        var hits=new List<Hit>();
        int frames=0;
        var clock=Stopwatch.StartNew();
        void Progress(string label,int count,double total){
            if(count>1&&clock.ElapsedMilliseconds<650)return;
            clock.Restart();
            status($"{label} · {Math.Min(99,(int)(100*count/total))}% · 已处理 {count} 帧");
        }
        Pipe(false,["-map","0:v:0","-an","-vf",filter,"-pix_fmt","rgb24","-f","rawvideo","pipe:1"],input=>{
            var rgb=new byte[Size*Size*3];
            while(true){
                int read=input.ReadAtLeast(rgb,rgb.Length,false);
                if(read==0)break;
                if(read!=rgb.Length)throw new InvalidDataException("视频帧不完整，处理已中止。");
                foreach(var (x,y,bw,bh,_) in detect(rgb)){
                    int left=Math.Max(0,x-dx),top=Math.Max(0,y-dy);
                    int right=Math.Min(w,x+bw-dx),bottom=Math.Min(h,y+bh-dy);
                    if(left>=right||top>=bottom)continue;
                    int marginX=Math.Max(12,(right-left+2)/3),marginY=Math.Max(12,(bottom-top+2)/3);
                    hits.Add(new(frames,new(Math.Max(0,left-marginX),Math.Max(0,top-marginY),
                        Math.Min(w,right+marginX),Math.Min(h,bottom+marginY))));
                }
                Progress("逐帧检查",++frames,length*fps);
            }
        });
        if(frames<1||Math.Abs(frames-length*fps)>Math.Max(2,.1*fps))
            throw new InvalidDataException("解码帧数与原片时长不符，未生成副本。");
        if(hits.Count==0)return new(0,frames,0,$"已检查 {frames} 帧，模型未定位到区域，仍可能有漏检。");

        int guard=(int)Math.Ceiling(fps*.16),masked=0,ranges=0,begin=-1;
        var stamps=new List<string>();
        string Stamp(int index)=>TimeSpan.FromSeconds(index/fps).ToString(@"hh\:mm\:ss\.f");
        int block=Math.Clamp(Math.Min(width,height)/20,16,96);
        string graph=$"[0:v:0]{timing},format=yuv420p,split=2[bg][src];"+
            $"[src]pixelize=w={block}:h={block}:mode=avg[p];"+
            $"[1:v]scale={width}:{height}:flags=neighbor,format=gray[mask];"+
            "[p][mask]alphamerge=shortest=1[fg];[bg][fg]overlay=shortest=1:format=yuv420[v]";
        Pipe(true,["-f","rawvideo","-pix_fmt","gray","-s",$"{w}x{h}","-r",rate,"-i","pipe:0",
            "-filter_complex",graph,"-map","[v]","-map","0:a:0","-c:v","libx264","-threads","3",
            "-crf","17","-preset","veryfast","-c:a","copy","-map_metadata","-1","-map_chapters","-1",
            "-movflags","+faststart","-n",target],output=>{
            var mask=new byte[w*h];
            int first=0;
            for(int index=0;index<frames;index++){
                Array.Clear(mask);
                while(first<hits.Count&&hits[first].Frame<index-guard)first++;
                bool visible=false;
                for(int i=first;i<hits.Count&&hits[i].Frame<=index+guard;i++){
                    var b=hits[i].Area;
                    for(int row=b.Y;row<b.Bottom;row++)
                        mask.AsSpan(row*w+b.X,b.Right-b.X).Fill(255);
                    visible=true;
                }
                if(visible){masked++;if(begin<0)begin=index;}
                if(begin>=0&&(!visible||index==frames-1)){
                    ranges++;
                    if(stamps.Count<12)stamps.Add(Stamp(begin)+"–"+Stamp(visible?index+1:index));
                    begin=-1;
                }
                output.Write(mask);
                Progress("生成打码副本",index+1,frames);
            }
        });
        return new(hits.Count,frames,masked,$"已检查 {frames} 帧，遮挡 {masked} 帧，共 {ranges} 段。"+
            (ranges>stamps.Count?"前 12 段":"建议重点检查")+"  "+string.Join("、",stamps)+"。其余画面仍需检查。");
    }

    void Pipe(bool write,string[] args,Action<Stream> work){
        var start=new ProcessStartInfo(encoder){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardError=true,RedirectStandardInput=write,RedirectStandardOutput=!write};
        foreach(string arg in new[]{"-nostdin","-hide_banner","-v","error","-xerror","-threads","2",
            "-filter_threads","2","-filter_complex_threads","2","-protocol_whitelist","file","-i",source}.Concat(args))
            start.ArgumentList.Add(arg);
        using var process=Process.Start(start)??throw new IOException("无法启动 FFmpeg。");
        var errors=process.StandardError.ReadToEndAsync();
        try{
            using(var stream=write?process.StandardInput.BaseStream:process.StandardOutput.BaseStream)work(stream);
            process.WaitForExit();
            if(process.ExitCode!=0)throw new InvalidDataException("FFmpeg 处理失败。"+errors.Result.Trim()[..Math.Min(320,errors.Result.Trim().Length)]);
        }finally{
            if(!process.HasExited)process.Kill(true);
        }
    }
}
