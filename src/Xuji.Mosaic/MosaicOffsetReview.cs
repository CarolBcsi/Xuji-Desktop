namespace Xuji.Mosaic;

internal sealed partial class MosaicVideo {
    internal delegate List<(int X,int Y,int W,int H,float Score,int Label)> LabelledDetector(byte[] frame);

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
    internal static List<Hit> OffsetAgreement(List<Hit> measured,List<Hit> detail,List<Hit> faces,
        Dictionary<Hit,int>? broadLabels=null,Dictionary<Hit,int>? detailLabels=null){
        // Class IDs are from the pinned Nevermore and XL heads respectively.
        // Never combine unrelated targets just because they occupy one area.
        static bool Compatible(int broad,int xl)=>(broad,xl) is (2 or 6,1) or (7,2) or (9,3) or (11,0);
        int Label(Hit h)=>broadLabels?.GetValueOrDefault(h,-1)??-1;
        int Class(Hit h)=>detailLabels?.GetValueOrDefault(h,-1)??-1;
        var high=detail.GroupBy(h=>h.Frame).ToDictionary(g=>g.Key,g=>g.OrderByDescending(h=>h.Score).ToList());
        var near=faces.ToLookup(f=>f.Frame);
        var matches=new List<Hit>();
        var nested=new List<(Hit Outer,Hit Inner)>();
        foreach(var h in measured.OrderByDescending(x=>x.Score)){
            if(h.Score<.45f||!high.TryGetValue(h.Frame,out var available))continue;
            var guards=near[h.Frame-1].Concat(near[h.Frame]).Concat(near[h.Frame+1]);
            int i=available.FindIndex(x=>(broadLabels==null&&detailLabels==null||Compatible(Label(h),Class(x)))&&
                AgreesWithDetail(h,x,guards));
            if(i>=0)matches.Add(h);
            else{
                // When one detector locates a whole region and the other
                // locates its small subpart, retain only the measured inner
                // box. Never promote an enclosing figure or a lone detail.
                if(Label(h)!=2||h.Score<.65f||AreaOf(h.Area)>640*360/8)continue;
                i=available.FindIndex(x=>Class(x)==1&&x.Scene==h.Scene&&x.Score>=.60f&&
                    AreaOf(x.Area)>=4&&AreaOf(h.Area)>7*AreaOf(x.Area)&&Shared(h.Area,x.Area)==AreaOf(x.Area)&&
                    !guards.Any(f=>f.Scene==h.Scene&&(CrossFace(h.Area,f.Area)||CrossFace(x.Area,f.Area))));
                if(i<0)continue;
                nested.Add((h,available[i]));
            }
            available.RemoveAt(i);
        }
        var byFrame=matches.ToLookup(x=>x.Frame);
        var keep=matches.Where(x=>byFrame[x.Frame-1].Concat(byFrame[x.Frame+1]).Any(
            n=>x.Scene==n.Scene&&Label(x)==Label(n)&&Overlap(x.Area,n.Area)>=.45)).ToHashSet();
        var inside=nested.ToLookup(p=>p.Inner.Frame);
        foreach(var (outer,inner) in nested){
            bool Aligned((Hit Outer,Hit Inner) other)=>other.Inner.Scene==inner.Scene&&
                Overlap(outer.Area,other.Outer.Area)>=.60&&Overlap(inner.Area,other.Inner.Area)>=.45;
            foreach(var prev in inside[inner.Frame-1].Where(Aligned))
                foreach(var next in inside[inner.Frame+1].Where(Aligned)){
                    keep.Add(prev.Inner);
                    keep.Add(inner);
                    keep.Add(next.Inner);
                }
        }
        return keep.OrderBy(x=>x.Frame).ThenByDescending(x=>x.Score).ToList();
    }

    // Short gaps are checked in full. The first pass over other candidate
    // windows measures the grid points, without inventing any new votes.
    internal static int[] ReviewSeeds(IReadOnlyList<int> wanted,HashSet<int> probes,HashSet<int> holes){
        if(wanted.Count<=12)return wanted.ToArray();
        var seeds=wanted.Where(n=>probes.Contains(n)||holes.Contains(n)).ToArray();
        return seeds.Length==0?wanted.ToArray():seeds;
    }
    internal static int[] ReviewNeighbours(IReadOnlyList<int> wanted,int[] seeds,IReadOnlyList<int> scenes,
        int radius,IEnumerable<Hit> measured,IEnumerable<Hit> details){
        var locations=measured.ToLookup(h=>h.Frame);
        var checkedFrames=seeds.ToHashSet();
        var expand=new HashSet<int>();
        foreach(var d in details){
            if(!checkedFrames.Contains(d.Frame)||!locations[d.Frame].Any(h=>h.Scene==d.Scene&&
                Shared(h.Area,d.Area)*5>=Math.Min(AreaOf(h.Area),AreaOf(d.Area))))continue;
            for(int k=Math.Max(0,d.Frame-radius);k<=Math.Min(scenes.Count-1,d.Frame+radius);k++)
                if(scenes[k]==d.Scene&&!checkedFrames.Contains(k))expand.Add(k);
        }
        return wanted.Where(expand.Contains).ToArray();
    }

    // Sample halfway between the existing probes. Use a separate original
    // decode at native detector resolution. Probe both sides of a new hit,
    // and check short internal gaps even when neither base detector fired.
    (List<Hit> Rows,List<Hit> Accepted,string Note) OffsetReview(List<int> scenes,List<Hit> masks,
        double fps,string timing,LabelledDetector independent,LabelledDetector high,Detector face,List<Hit> faceChecks,Action<string> status,
        bool fullReview,Action? afterIndependent){
        int step=Math.Max(1,(int)Math.Round(fps/2)),offset=step/2;
        var covered=masks.ToLookup(m=>m.Frame);
        var holes=ShortHoles(masks);
        var extra=new HashSet<int>(holes);
        var candidates=new List<Hit>();
        var broadLabels=new Dictionary<Hit,int>();
        var detailLabels=new Dictionary<Hit,int>();
        var probes=new HashSet<int>();
        int scanned=0;
        void Inspect(int n,byte[] rgb){
            scanned++;
            foreach(var (x,y,w,h,score,label) in independent(rgb)){
                if(x<0||y<0||w<=0||h<=0||x>1024-w||y>576-h||!(score>=.45f&&score<=1))
                    throw new InvalidDataException("独立检测位置无效。");
                var b=new Box(x*5/8,y*5/8,((x+w)*5+7)/8,((y+h)*5+7)/8);
                if(AreaOf(b)>640*360/8||covered[n].Any(m=>Shared(m.Area,b)*5>=AreaOf(b)*3))continue;
                candidates.Add(new(n,b,score,Origin.Corroborated,scenes[n]));
                broadLabels[candidates[^1]]=label;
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
        afterIndependent?.Invoke();
        var byFrame=candidates.ToLookup(h=>h.Frame);
        var supported=candidates.Where(h=>byFrame[h.Frame-1].Concat(byFrame[h.Frame+1]).Any(o=>
            o.Scene==h.Scene&&Overlap(o.Area,h.Area)>=.45)).OrderBy(h=>h.Frame).ToList();
        var wanted=supported.Select(h=>h.Frame).Distinct().ToArray();
        var detail=new List<Hit>();
        var reduced=new byte[640*640*3];
        int inspected=0;
        var seeds=fullReview?wanted:ReviewSeeds(wanted,probes,holes);
        int planned=seeds.Length;
        if(planned>0)status($"独立抽查 · 高清与人脸模型复核 {planned} 帧");
        void InspectDetail(int n,byte[] rgb){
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
            foreach(var (x,y,w,h,score,label) in high(rgb)){
                int top=Math.Max(y-280,0),bottom=Math.Min(y+h-280,720);
                if(bottom<=top)continue;
                detail.Add(new(n,new(x/2,top/2,(x+w+1)/2,(bottom+1)/2),score,Origin.Corroborated,scenes[n]));
                detailLabels[detail[^1]]=label;
            }
            if(++inspected%20==0)status($"独立抽查 · 高清核对 {inspected} / {planned} 帧");
        }
        SelectedSource(timing,seeds,true,InspectDetail);
        if(seeds.Length<wanted.Length){
            // Adjacent hits can outlast the matching grid point. Cover the
            // neighboring probe's window, without crossing any cut.
            var next=ReviewNeighbours(wanted,seeds,scenes,2*step-1,supported,detail);
            planned+=next.Length;
            if(next.Length>0)status($"均衡复核 · 按同一位置的检测结果追加 {next.Length} 帧");
            SelectedSource(timing,next,true,InspectDetail);
        }
        var accepted=OffsetAgreement(supported,detail,faceChecks,broadLabels,detailLabels);
        supported.AddRange(accepted.Where(x=>!broadLabels.ContainsKey(x)));
        return (supported,accepted,$"独立抽查 {scanned} 帧，另核高清 {inspected} 帧，共同确认 {accepted.Count} 处"+
            (fullReview?" · 深度复核":$" · 均衡复核（候选 {wanted.Length} 帧）"));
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
                MosaicGpu.Thermal.Check();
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
