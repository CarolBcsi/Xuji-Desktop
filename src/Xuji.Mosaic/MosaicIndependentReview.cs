namespace Xuji.Mosaic;

internal sealed partial class MosaicVideo {
    static int Shared(Box a,Box b)=>Math.Max(0,Math.Min(a.Right,b.Right)-Math.Max(a.X,b.X))*
        Math.Max(0,Math.Min(a.Bottom,b.Bottom)-Math.Max(a.Y,b.Y));
    static int AreaOf(Box a)=>(a.Right-a.X)*(a.Bottom-a.Y);

    // A weak measurement may go to XL only in a short interior gap.
    // Recheck the same condition after XL and face decisions. Both ends
    // must survive and every intervening frame needs its own measurement.
    internal static List<Hit> SupportedInterior(List<Hit> rows){
        var lookup=rows.ToLookup(x=>x.Frame);
        bool StrongEnd(Hit item,int direction,out int distance){
            for(distance=1;distance<=3;distance++){
                bool close=false;
                foreach(var other in lookup[item.Frame+direction*distance]){
                    if(other.Scene!=item.Scene||Overlap(item.Area,other.Area)<.60)continue;
                    if(other.Score>=.40f)return true;
                    if(other.Score>=.30f)close=true;
                }
                if(!close)break;
            }
            return false;
        }
        return rows.Where(x=>x.Score>=.40f||x.Score>=.30f&&StrongEnd(x,-1,out int left)&&
            StrongEnd(x,1,out int right)&&left+right<=4).ToList();
    }

    internal static List<Hit> Disagreements(List<Hit> opinions,List<Hit> masks){
        var byFrame=masks.ToLookup(m=>m.Frame);
        return SupportedInterior(opinions.Where(op=>op.Source==Origin.Corroborated&&op.Score>=.30f&&
            !byFrame[op.Frame].Any(mask=>mask.Scene==op.Scene&&
                Shared(op.Area,mask.Area)*5>=AreaOf(op.Area)*3)).ToList());
    }

    internal static bool AgreesWithDetail(Hit candidate,Hit detail,IEnumerable<Hit> faces){
        if(candidate.Score<.30f||detail.Score<(candidate.Score<.40f ? .70f : .55f)||
            candidate.Scene!=detail.Scene||candidate.Frame!=detail.Frame)
            return false;
        var a=candidate.Area;
        var b=detail.Area;
        int small=Math.Min(AreaOf(a),AreaOf(b)),large=Math.Max(AreaOf(a),AreaOf(b));
        // A small, tight segmentation box can be inside a coarser detection.
        // A detection of an entire figure is not corroboration of a tiny part.
        if(small<=0||large>small*7||Shared(a,b)*5<small*4)return false;
        return !faces.Any(f=>f.Scene==candidate.Scene&&Math.Abs(f.Frame-candidate.Frame)<=1&&
            (CrossFace(a,f.Area)||CrossFace(b,f.Area)));
    }

    // A strong endpoint without a strong neighbour can participate only
    // through an intact, independently verified interior. A missing XL vote
    // or a face veto in the gap must invalidate these provisional endpoints.
    internal static List<Hit> VerifiedInterior(List<Hit> accepted,HashSet<Hit> provisional){
        if(provisional.Count==0)return SupportedInterior(accepted);
        var byFrame=accepted.ToLookup(x=>x.Frame);
        var verified=new HashSet<Hit>();
        var interior=new List<Box>(3);
        bool Complete(Hit start,Hit end,int direction){
            interior.Clear();
            for(int f=start.Frame+direction;f!=end.Frame;f+=direction){
                int count=interior.Count;
                foreach(var entry in byFrame[f]){
                    if(entry.Scene!=start.Scene||entry.Score is <.30f or >=.40f||
                       Overlap(start.Area,entry.Area)<.60||Overlap(end.Area,entry.Area)<.60||
                       interior.Any(b=>Overlap(b,entry.Area)<.60))continue;
                    interior.Add(entry.Area);
                    break;
                }
                if(interior.Count==count)return false;
            }
            return true;
        }
        foreach(var start in provisional){
            if(verified.Contains(start))continue;
            for(int offset=-4;offset<=4&&!verified.Contains(start);offset++){
                if(Math.Abs(offset)<2)continue;
                foreach(var end in byFrame[start.Frame+offset]){
                    if(end.Scene!=start.Scene||end.Score<.40f||Overlap(start.Area,end.Area)<.60||
                        !Complete(start,end,Math.Sign(offset)))continue;
                    verified.Add(start);
                    verified.Add(end);
                    break;
                }
            }
        }
        return SupportedInterior(accepted.Where(x=>!provisional.Contains(x)||verified.Contains(x)).ToList());
    }

    // FFmpeg also limits expression depth. A flat sum of a hundred or
    // more short ranges may fail well below Windows' command-line limit.
    internal static string SelectionFilter(List<(int Left,int Right)> spans){
        string Sum(int first,int count){
            if(count==1){
                var s=spans[first];
                return FormattableString.Invariant($"between(n\\,{s.Left}\\,{s.Right})");
            }
            int left=count/2;
            return "("+Sum(first,left)+"+"+Sum(first+left,count-left)+")";
        }
        return spans.Count==0?"0":Sum(0,spans.Count);
    }

    List<Hit> ReviewExtra(List<Hit> disputed,List<Hit> faces,int w,int h,string timing,
        Detector? highResolution,Action<string> status){
        if(highResolution==null)return [];
        var byFrame=disputed.ToLookup(x=>x.Frame);
        var wanted=byFrame.Select(g=>g.Key).Order().ToArray();
        // Use the original decode at 1280. Do not enlarge a 640-pixel tensor.
        // Coalesce ranges to keep the FFmpeg argument comfortably below the
        // Windows limit. A long list simply uses the entire decoded timeline.
        var spans=new List<(int Left,int Right)>();
        foreach(int frame in wanted){
            if(spans.Count==0||frame>spans[^1].Right+1)spans.Add((frame,frame));
            else spans[^1]=(spans[^1].Left,frame);
        }
        string select=SelectionFilter(spans);
        bool sparse=select.Length<=12000;
        string filter=timing+(sparse?",select="+select:"")+
            $",scale={2*w}:{2*h}:flags=bicubic,pad=1280:1280:{640-w}:{640-h}:color=0x727272,format=rgb24";
        var view=new Tile(w*2,h*2,w-640,h-640);
        int cursor=0,full=0;
        var accepted=new List<Hit>();
        var provisional=new HashSet<Hit>();
        status($"高清模型正在复查 {wanted.Length} 帧独立线索…");
        Pipe(false,["-map","0:v:0","-an","-vf",filter,"-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1"],input=>{
            var rgb=new byte[1280*1280*3];
            while(true){
                MosaicGpu.Thermal.Check();
                int got=input.ReadAtLeast(rgb,rgb.Length,false);
                if(got==0)break;
                if(got!=rgb.Length||sparse&&cursor==wanted.Length)throw new InvalidDataException("高清复查帧序不完整。");
                int frame=sparse?wanted[cursor]:full++;
                if(cursor==wanted.Length||frame!=wanted[cursor])continue;
                var rows=byFrame[frame];
                var details=new List<Hit>();
                foreach(var (x,y,bw,bh,score) in highResolution(rgb)){
                    if(x<0||y<0||bw<=0||bh<=0||x>1280-bw||y>1280-bh)
                        throw new InvalidDataException("高清复查区域越界。");
                    int x0=Math.Max(0,x+view.OffsetX),y0=Math.Max(0,y+view.OffsetY);
                    int x1=Math.Min(2*w,x+bw+view.OffsetX),y1=Math.Min(2*h,y+bh+view.OffsetY);
                    if(x0<x1&&y0<y1)details.Add(new(frame,new(x0/2,y0/2,(x1+1)/2,(y1+1)/2),
                        score,Origin.Corroborated,rows.First().Scene));
                }
                var neighbors=byFrame[frame-1].Concat(byFrame[frame+1]);
                bool HasSupport(Hit op)=>neighbors.Any(n=>n.Scene==op.Scene&&
                    (op.Score<.40f||n.Score>=.40f)&&Overlap(n.Area,op.Area)>=.4);
                // Give the original matches first choice of each XL box.
                foreach(var op in rows.OrderByDescending(HasSupport)){
                    bool pending=!HasSupport(op);
                    if(pending&&(op.Score<.40f||!neighbors.Any(n=>n.Scene==op.Scene&&
                        n.Score<.40f&&Overlap(n.Area,op.Area)>=.60)))continue;
                    int pick=details.FindIndex(d=>AgreesWithDetail(op,d,faces));
                    if(pick<0)continue;
                    if(pending)provisional.Add(op);
                    accepted.Add(op);
                    details.RemoveAt(pick);
                }
                if(++cursor%10==0)status($"高清模型复查 · {cursor} / {wanted.Length} 帧");
            }
        });
        if(cursor!=wanted.Length)throw new InvalidDataException("未核实全部高清复查帧。");
        return VerifiedInterior(accepted,provisional);
    }
}
