namespace Xuji.Mosaic;

internal sealed partial class MosaicVideo {
    // Both review passes use the same trace category. Keep the stable
    // ordering of primary, secondary and tile rows and restore score order
    // for this category only, as required by TryReadTrace.
    internal static List<Hit> MergeOpinions(List<Hit> hits,List<Hit> rows){
        var known=hits.Where(h=>h.Source==Origin.Corroborated).Select(h=>(h.Frame,h.Scene,h.Area)).ToHashSet();
        return hits.Concat(rows.Where(h=>known.Add((h.Frame,h.Scene,h.Area))))
            .OrderBy(x=>x.Frame).ThenBy(x=>x.Source).ThenByDescending(x=>x.Source==Origin.Corroborated?x.Score:0f).ToList();
    }

    // Missing measurements are a reason to re-read the source. Never use
    // interpolated rectangles as evidence for a second interpolation.
    internal static HashSet<int> ShortHoles(List<Hit> masks){
        var track=masks.Where(x=>x.Source!=Origin.Interpolated).ToLookup(x=>x.Frame);
        var wanted=new HashSet<int>();
        foreach(var group in track)foreach(var a in group){
            for(int distance=1;distance<=4;distance++){
                if(!track[a.Frame+distance].Any(b=>a.Scene==b.Scene&&Overlap(a.Area,b.Area)>=.18))continue;
                for(int j=1;j<distance;j++)wanted.Add(a.Frame+j);
                break;
            }
        }
        return wanted;
    }

    // The two models must each see this location on consecutive frames.
    // A single strong box, a large overlapping figure or a face is insufficient.
    internal static List<Hit> OffsetAgreement(List<Hit> measured,List<Hit> detail,List<Hit> faces){
        var high=detail.GroupBy(h=>h.Frame).ToDictionary(g=>g.Key,g=>g.OrderByDescending(h=>h.Score).ToList());
        var near=faces.ToLookup(f=>f.Frame);
        var matches=new List<Hit>();
        foreach(var h in measured.OrderByDescending(x=>x.Score)){
            if(h.Score<.45f||!high.TryGetValue(h.Frame,out var available))continue;
            var guards=near[h.Frame-1].Concat(near[h.Frame]).Concat(near[h.Frame+1]);
            int i=available.FindIndex(x=>AgreesWithDetail(h,x,guards));
            if(i<0)continue;
            matches.Add(h);
            available.RemoveAt(i);
        }
        var byFrame=matches.ToLookup(x=>x.Frame);
        return matches.Where(x=>byFrame[x.Frame-1].Concat(byFrame[x.Frame+1]).Any(
            n=>x.Scene==n.Scene&&Overlap(x.Area,n.Area)>=.45)).OrderBy(x=>x.Frame).ToList();
    }

    // Sample halfway between the existing probes. Use a separate original
    // decode at native detector resolution. Probe both sides of a new hit,
    // and check short internal gaps even when neither base detector fired.
    (List<Hit> Rows,List<Hit> Accepted,string Note) OffsetReview(List<int> scenes,List<Hit> masks,
        double fps,string timing,Detector independent,Detector high,Detector face,List<Hit> faceChecks,Action<string> status){
        int step=Math.Max(1,(int)Math.Round(fps/2)),offset=step/2;
        var covered=masks.ToLookup(m=>m.Frame);
        var extra=ShortHoles(masks);
        var candidates=new List<Hit>();
        var probes=new HashSet<int>();
        int scanned=0;
        void Inspect(int n,byte[] rgb){
            scanned++;
            foreach(var (x,y,w,h,score) in independent(rgb)){
                if(x<0||y<0||w<=0||h<=0||x>1024-w||y>576-h||!(score>=.45f&&score<=1))
                    throw new InvalidDataException("独立检测位置无效。");
                var b=new Box(x*5/8,y*5/8,((x+w)*5+7)/8,((y+h)*5+7)/8);
                if(AreaOf(b)>640*360/8||covered[n].Any(m=>Shared(m.Area,b)*5>=AreaOf(b)*3))continue;
                candidates.Add(new(n,b,score,Origin.Corroborated,scenes[n]));
                probes.Add(n);
            }
            if(scanned%100==0)status($"独立抽查 · 已检查 {scanned} 帧");
        }
        var grid=Enumerable.Range(0,scenes.Count).Where(n=>n%step==offset).ToArray();
        status($"独立抽查 · {grid.Length} 个采样点，另查短时空档");
        SelectedSource(timing,grid,false,Inspect,$"eq(mod(n\\,{step})\\,{offset})");
        foreach(int n in probes){
            for(int k=Math.Max(0,n-step+1);k<Math.Min(scenes.Count,n+step);k++)
                if(scenes[k]==scenes[n])extra.Add(k);
        }
        var follow=extra.Where(n=>n%step!=offset).Order().ToArray();
        SelectedSource(timing,follow,false,Inspect);
        var byFrame=candidates.ToLookup(h=>h.Frame);
        var supported=candidates.Where(h=>byFrame[h.Frame-1].Concat(byFrame[h.Frame+1]).Any(o=>
            o.Scene==h.Scene&&Overlap(o.Area,h.Area)>=.45)).OrderBy(h=>h.Frame).ToList();
        var wanted=supported.Select(h=>h.Frame).Distinct().ToArray();
        var detail=new List<Hit>();
        var reduced=new byte[640*640*3];
        int inspected=0;
        if(wanted.Length>0)status($"独立抽查 · 高清与人脸模型复核 {wanted.Length} 帧");
        SelectedSource(timing,wanted,true,(n,rgb)=>{
            // Project the 1280 letterboxed source to the face model grid.
            for(int y=0;y<640;y++){
                int src=y*1280*6,dst=y*640*3;
                for(int x=0;x<640;x++,src+=6,dst+=3)
                    for(int c=0;c<3;c++){
                        int i=src+c;
                        reduced[dst+c]=(byte)((rgb[i]+rgb[i+3]+rgb[i+3840]+rgb[i+3843]+2)/4);
                    }
            }
            foreach(var (x,y,w,h,score) in face(reduced)){
                int top=Math.Max(y-140,0),bottom=Math.Min(y+h-140,360);
                if(bottom>top)faceChecks.Add(new(n,new(x,top,x+w,bottom),score,Origin.Face,scenes[n]));
            }
            foreach(var (x,y,w,h,score) in high(rgb)){
                int top=Math.Max(y-280,0),bottom=Math.Min(y+h-280,720);
                if(bottom>top)detail.Add(new(n,new(x/2,top/2,(x+w+1)/2,(bottom+1)/2),score,Origin.Corroborated,scenes[n]));
            }
            if(++inspected%20==0)status($"独立抽查 · 高清核对 {inspected} / {wanted.Length} 帧");
        });
        var accepted=OffsetAgreement(supported,detail,faceChecks);
        return (supported,accepted,$"独立抽查 {scanned} 帧，另核高清 {inspected} 帧，共同确认 {accepted.Count} 处");
    }

    void SelectedSource(string timing,int[] wanted,bool high,Action<int,byte[]> inspect,string? regular=null){
        if(wanted.Length==0)return;
        var ranges=new List<(int Left,int Right)>();
        if(regular==null)foreach(int n in wanted){
            if(ranges.Count==0||n>ranges[^1].Right+1)ranges.Add((n,n));
            else ranges[^1]=(ranges[^1].Left,n);
        }
        string select=regular??SelectionFilter(ranges);
        bool sparse=select.Length<=12000;
        string filter=timing+(sparse?",select="+select:"")+
            (high?",scale=1280:720:flags=bicubic,pad=1280:1280:0:280:color=0x727272":",scale=1024:576:flags=bicubic")+",format=rgb24";
        int cursor=0,full=0;
        Pipe(false,["-map","0:v:0","-an","-vf",filter,"-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1"],input=>{
            var rgb=new byte[high?1280*1280*3:1024*576*3];
            while(true){
                int got=input.ReadAtLeast(rgb,rgb.Length,false);
                if(got==0)break;
                if(got!=rgb.Length||sparse&&cursor==wanted.Length)throw new InvalidDataException("独立抽查解码帧异常。");
                int frame=sparse?wanted[cursor]:full++;
                if(cursor==wanted.Length||frame!=wanted[cursor])continue;
                inspect(frame,rgb);
                cursor++;
            }
        });
        if(cursor!=wanted.Length)throw new InvalidDataException("独立抽查未完整读取。");
    }
}
