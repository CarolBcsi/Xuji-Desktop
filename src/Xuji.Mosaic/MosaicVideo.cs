using System.Diagnostics;
using System.Globalization;

namespace Xuji.Mosaic;

internal sealed record ScanReport(int Regions,int Frames,int MaskedFrames,string Summary){
    public string DetectorNote {get;init;}="";
    public int? HintRows {get;init;}
}

internal sealed partial class MosaicVideo(string encoder,string source,string target,int width,int height,string rate,double length) {
    internal delegate List<(int X,int Y,int W,int H,float Score)> Detector(byte[] frame);
    internal enum Origin { Primary, Secondary, Tile, Interpolated, Corroborated, Face }
    internal readonly record struct Hit(int Frame,Box Area,float Score,Origin Source,int Scene);
    const int Size=640;
    static int Inner(int dim,int longest)=>Math.Clamp((int)Math.Round(dim*Size/(4d*longest))*4,4,Size);

    // Both passes use the same timeline. The second pass consumes exactly
    // one mask per frame, including empty masks for sections with no hits.
    internal ScanReport ProcessVideo(Detector detect,Action<string> status,byte[]? sticker=null,bool enhanced=false,
        Detector? secondary=null,bool precision=false,bool reuseIdentical=false,
        Action<int,int,List<Hit>,List<Hit>>? audit=null,string? trace=null,
        Detector? opinion=null,Detector? face=null,Detector? highResolution=null,Action<List<Hit>>? recordClues=null,
        string? savedDigest=null,LabelledDetector? independent=null,LabelledDetector? preciseDetail=null,
        Action? afterScan=null,Action? beforeEncode=null,bool fullReview=false,Action? afterIndependent=null){
        if(sticker!=null&&sticker.Length!=MosaicOptions.StickerBytes)throw new InvalidDataException("贴纸像素不完整。");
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
        string timing=$"setpts=PTS-STARTPTS,fps=fps={rate}:round=near";
        var (filter,views)=ScanViews(timing,w,h,enhanced);
        var hits=new List<Hit>();
        var cuts=precision?new SceneTracker(w,h):null;
        int frames=0;
        var opinions=new List<Hit>();
        var faces=new List<Hit>();
        var faceChecks=new List<Hit>();
        bool crossCheck=precision&&secondary!=null&&opinion!=null&&face!=null;
        var scenes=crossCheck&&preciseDetail!=null&&independent!=null&&width*9==height*16?new List<int>():null;
        void InspectUncertain(byte[] rgb,List<Hit> measured,int first,int end){
            if(!crossCheck)return;
            scenes?.Add(cuts!.Scene);
            // Sample outside both base detectors' hits as well. A disagreement
            // on one part of the frame must survive a hit elsewhere.
            // Keep checking after an independent hit. A single sparse sample
            // cannot establish the adjacent-frame evidence required below.
            if(first==end&&frames%Math.Max(1,(int)Math.Round(fps/2))!=0&&
               (opinions.Count==0||opinions[^1].Frame!=frames-1||opinions[^1].Scene!=cuts!.Scene))return;
            int scene=cuts!.Scene;
            foreach(var (x,y,bw,bh,score) in opinion!(rgb))
                if(score>=(highResolution==null ? .40f : .30f)&&views[0].Project(x,y,bw,bh,w,h) is {} box)
                    opinions.Add(new(frames,box,score,Origin.Corroborated,scene));
            bool hasOpinion=opinions.Count>0&&opinions[^1].Frame==frames;
            if(hasOpinion||first!=end)
                foreach(var (x,y,bw,bh,score) in face!(rgb))
                    if(views[0].Project(x,y,bw,bh,w,h) is {} area){
                        // Extra face checks for the viewer never change an
                        // existing decision or veto the next frame by accident.
                        var hit=new Hit(frames,area,score,Origin.Face,scene);
                        faceChecks.Add(hit);
                        if(hasOpinion)faces.Add(hit);
                    }
        }
        var clock=Stopwatch.StartNew();
        void Progress(string label,int count,double total){
            if(count>1&&clock.ElapsedMilliseconds<650)return;
            clock.Restart();
            status($"{label} · {Math.Min(99,(int)(100*count/total))}% · 已处理 {count} 帧");
        }
        bool replayed=false;
        if(precision&&trace!=null&&Math.Round(length*fps) is >0 and <int.MaxValue&&
            TryReadTrace(trace,w,h,fps,(int)Math.Round(length*fps),secondary!=null,enhanced,out var saved,savedDigest)){
            status("核实原片镜头与上次检测记录…");
            int cursor=0;
            bool aligned=true;
            var full=ScanViews(timing,w,h,false);
            Pipe(false,["-map","0:v:0","-an","-vf",full.Filter,"-pix_fmt","rgb24","-f","rawvideo","pipe:1"],input=>{
                var pixels=new byte[Size*Size*3];
                while(true){
                    MosaicGpu.Thermal.Check();
                    int got=input.ReadAtLeast(pixels,pixels.Length,false);
                    if(got==0)break;
                    if(got!=pixels.Length)throw new InvalidDataException("镜头核对解码不完整。");
                    cuts!.Observe(pixels);
                    int from=cursor;
                    while(cursor<saved.Count&&saved[cursor].Frame==frames){
                        aligned&=saved[cursor].Scene==cuts.Scene;
                        cursor++;
                    }
                    if(aligned)InspectUncertain(pixels,saved,from,cursor);
                    Progress("复核逐帧镜头",++frames,length*fps);
                }
            });
            replayed=aligned&&cursor==saved.Count&&frames==(int)Math.Round(length*fps)&&saved.Count>0;
            if(replayed)hits=saved;
            else {frames=0;cuts=new SceneTracker(w,h);opinions.Clear();faces.Clear();faceChecks.Clear();scenes?.Clear();}
        }
        if(!replayed)Pipe(false,["-map","0:v:0","-an","-vf",filter,"-pix_fmt","rgb24","-f","rawvideo","pipe:1"],input=>{
            var whole=new byte[Size*Size*3];
            var tile=crossCheck&&views.Length>1?new byte[whole.Length]:whole;
            // At most one RGB input and its projected detections per view.
            // Full view and zoom tiles must never share a projection cache.
            var previous=new byte[views.Length][];
            var remembered=new Hit[views.Length][];
            void Inspect(byte[] rgb,Tile view,Detector model,Origin origin){
                foreach(var (x,y,bw,bh,score) in model(rgb)){
                    if(view.Project(x,y,bw,bh,w,h) is not {} b)continue;
                    if(cuts!=null){
                        hits.Add(new(frames,b,score,origin,cuts.Scene));
                        continue;
                    }
                    int marginX=Math.Max(12,(b.Right-b.X+2)/3),marginY=Math.Max(12,(b.Bottom-b.Y+2)/3);
                    hits.Add(new(frames,new(Math.Max(0,b.X-marginX),Math.Max(0,b.Y-marginY),
                        Math.Min(w,b.Right+marginX),Math.Min(h,b.Bottom+marginY)),score,origin,0));
                }
            }
            while(true){
                int frameStart=hits.Count;
                for(int i=0;i<views.Length;i++){
                    var rgb=i==0?whole:tile;
                    MosaicGpu.Thermal.Check();
                    int read=input.ReadAtLeast(rgb,rgb.Length,false);
                    if(read==0&&i==0)return;
                    if(read!=rgb.Length)throw new InvalidDataException("视频帧或放大分块不完整，处理已中止。");
                    if(i==0)cuts?.Observe(rgb);
                    if(reuseIdentical&&previous[i]!=null&&rgb.AsSpan().SequenceEqual(previous[i])){
                        foreach(var hit in remembered[i])hits.Add(hit with{Frame=frames,Scene=cuts?.Scene??0});
                        continue;
                    }
                    int start=hits.Count;
                    Inspect(rgb,views[i],detect,i==0?Origin.Primary:Origin.Tile);
                    if(i==0&&secondary!=null)Inspect(rgb,views[i],secondary,Origin.Secondary);
                    if(reuseIdentical){
                        rgb.CopyTo(previous[i]??=new byte[rgb.Length],0);
                        var found=remembered[i]=hits.Count==start?[]:new Hit[hits.Count-start];
                        if(found.Length!=0)hits.CopyTo(start,found,0,found.Length);
                    }
                }
                // Replay sees all views for a frame. Include tile-only evidence
                // here too, but always give independent models the full image.
                InspectUncertain(whole,hits,frameStart,hits.Count);
                Progress("逐帧检查",++frames,length*fps);
            }
        });
        if(frames<1||Math.Abs(frames-length*fps)>Math.Max(2,.1*fps))
            throw new InvalidDataException("解码帧数与原片时长不符，未生成副本。");
        afterScan?.Invoke();
        var extra=crossCheck?ConfirmCandidates(hits.Where(x=>x.Source==Origin.Primary).ToList(),opinions,faces,fps)
            .Select(x=>(x.Frame,x.Scene,x.Area)).ToHashSet():null;
        var plan=precision?Refine(hits,w,h,fps,confirmed:extra):null;
        string detailNote=highResolution==null?"高清未安装":"无需高清复核";
        var details=new HashSet<(int Frame,int Scene,Box Area)>();
        string detailSummary="";
        if(plan!=null&&extra!=null&&opinions.Count>0){
            var disputed=Disagreements(opinions,plan.Masks);
            if(disputed.Count>0){
                var refined=ReviewExtra(disputed,faces,w,h,timing,highResolution,status);
                details.UnionWith(refined.Select(x=>(x.Frame,x.Scene,x.Area)));
                hits=hits.Concat(disputed).OrderBy(x=>x.Frame).ToList();
                plan=Refine(hits,w,h,fps,confirmed:extra,details:details);
                if(highResolution!=null)
                    detailNote=$"高清复核 {disputed.Select(h=>h.Frame).Distinct().Count()} 帧，高清模型共同确认 {refined.Count} 处";
                detailSummary=$" 独立复查 {disputed.Count} 处，{detailNote}。";
            }
        }
        if(plan!=null&&scenes!=null){
            if(scenes.Count!=frames)throw new InvalidDataException("镜头记录不完整。");
            var offset=OffsetReview(scenes,plan.Masks,fps,timing,independent!,preciseDetail!,face!,faceChecks,status,fullReview,afterIndependent);
            faceChecks=faceChecks.Distinct().OrderBy(f=>f.Frame).ToList();
            detailNote="首轮"+detailNote+" · "+offset.Note;
            detailSummary+=" "+offset.Note+"。";
            // Only carry confirmed geometry into the plan. All other new
            // rows remain review leads, never votes for earlier candidates.
            details.UnionWith(offset.Accepted.Select(x=>(x.Frame,x.Scene,x.Area)));
            hits=MergeOpinions(hits,offset.Rows);
            plan=Refine(hits,w,h,fps,confirmed:extra,details:details);
        }
        if(plan!=null&&detailSummary.Length>0)plan=plan with{Summary=plan.Summary.TrimEnd()+detailSummary+"\n"};
        string note=(replayed?"复用基础检测":"整集检测")+(secondary==null?" · 动漫":" · 动漫与通用")+
            (crossCheck?" · 动漫与人脸复核 · "+detailNote:" · 未开启交叉复核");
        int? hintRows=null;
        if(plan!=null&&crossCheck&&recordClues!=null&&plan.Masks.Count>0){
            var clues=ReviewClues(opinions,faceChecks,hits,plan.Masks);
            recordClues(clues);
            hintRows=clues.Count;
        }
        if(plan!=null&&plan.Masks.Count>0)audit?.Invoke(w,h,hits,plan.Masks);
        if(plan!=null)hits=plan.Masks;
        if(hits.Count==0)return new(0,frames,0,plan==null?$"已检查 {frames} 帧，模型未定位到区域，仍可能有漏检。":
            $"已检查 {frames} 帧。"+plan.Summary+"没有达到遮挡条件的区域，请核查原片，仍可能有漏检。"){DetectorNote=note};

        beforeEncode?.Invoke();
        int guard=precision?0:(int)Math.Ceiling(fps*.16),masked=0,ranges=0,begin=-1;
        var stamps=new List<string>();
        string Stamp(int index,bool end=false)=>TimeSpan.FromSeconds(precision&&end?
            Math.Ceiling(index*10/fps)/10:index/fps).ToString(@"hh\:mm\:ss\.f");
        int block=Math.Clamp(Math.Min(width,height)/20,16,96);
        string graph=sticker!=null?
            $"[0:v:0]{timing},format=yuv420p[bg];[1:v]scale={width}:{height}:flags=neighbor,format=yuva420p[fg];"+
            "[bg][fg]overlay=shortest=1:format=yuv420[v]":
            $"[0:v:0]{timing},format=yuv420p,split=2[bg][src];"+
            $"[src]pixelize=w={block}:h={block}:mode=avg[p];"+
            $"[1:v]scale={width}:{height}:flags=neighbor,format=gray[mask];"+
            "[p][mask]alphamerge=shortest=1[fg];[bg][fg]overlay=shortest=1:format=yuv420[v]";
        Pipe(true,["-f","rawvideo","-pix_fmt",sticker==null?"gray":"bgra","-s",$"{w}x{h}","-r",rate,"-i","pipe:0",
            "-filter_complex",graph,"-map","[v]","-map","0:a:0",..MosaicGpu.Encode,
            "-c:a","copy","-map_metadata","-1","-map_chapters","-1",
            "-movflags","+faststart","-n",target],output=>{
            var mask=new byte[w*h*(sticker==null?1:4)];
            var regions=new List<Box>();
            int first=0;
            for(int index=0;index<frames;index++){
                Array.Clear(mask);
                regions.Clear();
                while(first<hits.Count&&hits[first].Frame<index-guard)first++;
                bool visible=false;
                for(int i=first;i<hits.Count&&hits[i].Frame<=index+guard;i++){
                    var b=hits[i].Area;
                    if(sticker!=null)MergeSticker(regions,b,precision);
                    else for(int row=b.Y;row<b.Bottom;row++)
                        mask.AsSpan(row*w+b.X,b.Right-b.X).Fill(255);
                    visible=true;
                }
                if(sticker!=null)foreach(var box in regions)DrawSticker(mask,sticker,w,h,box,precision);
                if(visible){masked++;if(begin<0)begin=index;}
                if(begin>=0&&(!visible||index==frames-1)){
                    ranges++;
                    if(stamps.Count<12)stamps.Add(Stamp(begin)+"–"+Stamp(visible?index+1:index,true));
                    begin=-1;
                }
                MosaicGpu.Thermal.Check();
                output.Write(mask);
                Progress("生成打码副本",index+1,frames);
            }
        });
        return new(plan?.Kept??hits.Count,frames,masked,$"已检查 {frames} 帧，遮挡 {masked} 帧，共 {ranges} 段。"+plan?.Summary+
            (ranges>stamps.Count?"前 12 段":"建议重点检查")+"  "+string.Join("、",stamps)+"。其余画面仍需检查。"+
            (replayed?"本次复用已核验的检测记录，重新解码核对镜头并生成遮挡。":"")){DetectorNote=note,HintRows=hintRows};
    }

    void Pipe(bool write,string[] args,Action<Stream> work){
        MosaicGpu.Thermal.Check(true);
        var start=new ProcessStartInfo(encoder){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardError=true,RedirectStandardInput=write,RedirectStandardOutput=!write};
        string[] input=["-nostdin","-hide_banner","-v","error","-xerror","-threads","2",
            "-filter_threads","2","-filter_complex_threads","2","-protocol_whitelist","file",..MosaicGpu.Decode,"-i",source];
        foreach(string arg in input.Concat(args))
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
