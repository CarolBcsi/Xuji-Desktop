using System.Globalization;

namespace Xuji.Mosaic;

internal sealed partial class MosaicVideo {
    // Only sample the active picture in the whole-image view. A different
    // tile or the grey letterbox must never influence the scene boundary.
    internal sealed class SceneTracker(int w,int h){
        const int Cols=24,Rows=16,Count=Cols*Rows;
        readonly byte[] previous=new byte[Count*3];
        bool started;
        internal int Scene{get;private set;}
        internal void Observe(ReadOnlySpan<byte> rgb){
            int sum=0,changed=0,pos=0;
            for(int row=0;row<Rows;row++){
                int y=(Size-h)/2+(2*row+1)*h/(Rows*2);
                for(int col=0;col<Cols;col++){
                    int x=(Size-w)/2+(2*col+1)*w/(Cols*2),pixel=(y*Size+x)*3;
                    int difference=0;
                    for(int c=0;c<3;c++,pos++){
                        var value=rgb[pixel+c];
                        difference+=Math.Abs(value-previous[pos]);
                        previous[pos]=value;
                    }
                    sum+=difference;
                    if(difference>=90)changed++;
                }
            }
            if(started&&(sum>Count*3*34||changed*3>Count&&sum>Count*3*17))Scene++;
            started=true;
        }
    }

    internal sealed record PrecisionPlan(List<Hit> Masks,int Kept,string Summary);

    static double Overlap(Box a,Box b){
        int w=Math.Min(a.Right,b.Right)-Math.Max(a.X,b.X),h=Math.Min(a.Bottom,b.Bottom)-Math.Max(a.Y,b.Y);
        if(w<=0||h<=0)return 0;
        int intersection=w*h;
        return (double)intersection/((a.Right-a.X)*(a.Bottom-a.Y)+(b.Right-b.X)*(b.Bottom-b.Y)-intersection);
    }

    static bool Sustained(Hit h)=>h.Score>=(h.Source switch{
        Origin.Secondary=>.47f,Origin.Tile=>.43f,_=>.40f});

    static bool Supported(List<Hit> raw,int index,int first,double fps){
        var at=raw[index];
        bool aux=at.Source==Origin.Secondary;
        if(at.Score>=(aux?.85f:at.Source==Origin.Tile?.80f:.75f))return true;
        // Tiled views use the same primary weights. Corroboration requires
        // a genuinely different model, or distinct consecutive timestamps.
        if(at.Score<(aux?.36f:.32f))return false;
        static bool Pair(Hit h)=>h.Score>=(h.Source==Origin.Secondary?.65f:.58f);
        int neighbors=0;
        for(int i=first;i<raw.Count&&raw[i].Frame<=at.Frame+2;i++){
            var other=raw[i];
            if(i==index||other.Scene!=at.Scene||other.Source==Origin.Corroborated)continue;
            int delta=other.Frame-at.Frame;
            if(delta==0){
                if(aux!=(other.Source==Origin.Secondary)&&other.Score>=(aux?.32f:.36f)&&
                   at.Score+other.Score>=.76f&&Overlap(at.Area,other.Area)>=.32)return true;
                continue;
            }
            if(fps<8||!Sustained(at)||!Sustained(other)||Overlap(at.Area,other.Area)<.42)continue;
            if(Math.Abs(delta)==1&&Pair(at)&&Pair(other))return true;
            neighbors|=1<<(delta+2);
        }
        return (neighbors&0b00011)==0b00011||(neighbors&0b01010)==0b01010||(neighbors&0b11000)==0b11000;
    }

    // Work from each actual low-scoring detection toward three consecutive
    // original anchors. Neither a recovered detection nor an interpolated
    // mask can start a new run. Match against both the preceding box and the
    // initial candidate to prevent a gradual drift onto a nearby object.
    static bool NearStableTrack(List<Hit> raw,bool[] direct,int index,int direction,int limit){
        var at=raw[index];
        if(at.Score<.30f||at.Source is Origin.Interpolated or Origin.Corroborated)return false;
        int cursor=index,anchors=0;
        var previous=at.Area;
        for(int step=1;step<=limit+2;step++){
            int frame=at.Frame+direction*step;
            while((uint)cursor<(uint)raw.Count&&(raw[cursor].Frame-frame)*direction<0)cursor+=direction;
            int best=-1;
            double quality=.65;
            for(;(uint)cursor<(uint)raw.Count&&raw[cursor].Frame==frame;cursor+=direction){
                var next=raw[cursor];
                if(next.Scene!=at.Scene||next.Source!=at.Source||next.Score<.30f)continue;
                double overlap=Overlap(previous,next.Area);
                if(overlap<quality||Overlap(at.Area,next.Area)<.60)continue;
                best=cursor;
                quality=overlap;
            }
            if(best<0)return false;
            previous=raw[best].Area;
            if(direct[best]&&Sustained(raw[best])){
                if(++anchors==3)return true;
            }else if(anchors>0||step>=limit)return false;
        }
        return false;
    }

    internal static PrecisionPlan Refine(List<Hit> raw,int w,int h,double fps,bool continuity=true,
        HashSet<(int Frame,int Scene,Box Area)>? confirmed=null,HashSet<(int Frame,int Scene,Box Area)>? details=null){
        int first=0;
        var masks=new List<Hit>();
        var weak=new List<string>();
        int main=0,aux=0,tiles=0,opinions=0;
        // Freeze the 0.56.44 decisions before looking in either direction.
        // 23.976 and 24 fps both permit three real candidates, never more.
        int limit=continuity&&fps>=8?Math.Min(3,(int)((fps+.05)/8)):0;
        var direct=new bool[raw.Count];
        for(int i=0;i<raw.Count;i++){
            var at=raw[i];
            if(!(at.Score>=0&&at.Score<=1)||at.Frame<0||i>0&&at.Frame<raw[i-1].Frame)
                throw new InvalidDataException("检测分数或帧序异常，未生成副本。");
            if(at.Source==Origin.Primary)main++;
            else if(at.Source==Origin.Secondary)aux++;
            else if(at.Source==Origin.Corroborated)opinions++;
            else tiles++;
            while(raw[first].Frame<at.Frame-2)first++;
            direct[i]=at.Source!=Origin.Corroborated&&Supported(raw,i,first,fps);
        }
        var canBridge=new bool[raw.Count];
        int rescued=0;
        for(int i=0;i<raw.Count;i++){
            var at=raw[i];
            if(direct[i]||limit>0&&(NearStableTrack(raw,direct,i,-1,limit)||NearStableTrack(raw,direct,i,1,limit))){
                canBridge[masks.Count]=direct[i];
                masks.Add(at);
                continue;
            }
            if(at.Source==Origin.Primary&&confirmed?.Contains((at.Frame,at.Scene,at.Area))==true||
               at.Source==Origin.Corroborated&&details?.Contains((at.Frame,at.Scene,at.Area))==true){
                // A second opinion supports this box alone. It cannot be
                // used as an anchor or an endpoint of an interpolated gap.
                masks.Add(at);
                if(at.Source==Origin.Primary)rescued++;
                continue;
            }
            if(weak.Count>=3)continue;
            string source=at.Source switch{Origin.Primary=>"主",Origin.Secondary=>"辅",Origin.Corroborated=>"复查",_=>"分块"};
            string stamp=TimeSpan.FromSeconds(at.Frame/fps).ToString(@"hh\:mm\:ss\.f");
            if(!weak.Any(x=>x.StartsWith(stamp[..8],StringComparison.Ordinal)))
                weak.Add(stamp+" "+source+at.Score.ToString("F2",CultureInfo.InvariantCulture));
        }
        int kept=masks.Count;
        // Never extend a single frame outwards. Bridge only one missing
        // frame, bracketed on both sides by close matches in one scene.
        if(fps>=12){
            int gapStart=kept;
            for(int i=0;i<kept;i++){
                if(!canBridge[i])continue;
                var from=masks[i];
                while(gapStart<masks.Count&&masks[gapStart].Frame<from.Frame+1)gapStart++;
                int best=-1;
                double quality=.50;
                for(int j=i+1;j<kept&&masks[j].Frame<=from.Frame+2;j++){
                    var to=masks[j];
                    if(to.Scene!=from.Scene||to.Frame<=from.Frame)continue;
                    double match=Overlap(from.Area,to.Area);
                    if(to.Frame==from.Frame+1){
                        if(match>=.32){best=-1;break;}
                    }else if(canBridge[j]&&match>=quality){quality=match;best=j;}
                }
                if(best<0)continue;
                var a=from.Area;
                var b=masks[best].Area;
                var middle=new Box((a.X+b.X)/2,(a.Y+b.Y)/2,(a.Right+b.Right+1)/2,(a.Bottom+b.Bottom+1)/2);
                bool duplicate=false;
                for(int j=gapStart;j<masks.Count;j++)if(Overlap(middle,masks[j].Area)>=.50){duplicate=true;break;}
                if(!duplicate)masks.Add(new(from.Frame+1,middle,0,Origin.Interpolated,from.Scene));
            }
        }
        if(masks.Count!=kept)masks.Sort((a,b)=>a.Frame.CompareTo(b.Frame));
        for(int i=0;i<masks.Count;i++)masks[i]=PadDetection(masks[i],w,h);
        string optional=opinions==0?"":$"、复查 {opinions}";
        string summary=$"精确判定 · 原始 {raw.Count}（主 {main}、辅 {aux}、分块 {tiles}{optional}），保留 {kept}，弱证据 {raw.Count-kept}，补帧区域 {masks.Count-kept}。"+
            (weak.Count==0?"":"请复核弱证据 "+string.Join("、",weak)+"。");
        if(confirmed!=null)summary+=$" 动漫与人脸复核补足 {rescued} 个区域。";
        return new(masks,kept,summary+"\n");
    }
    static Hit PadDetection(Hit hit,int w,int h){
        var area=hit.Area;
        int dx=Math.Clamp((area.Right-area.X+9)/10,2,12),dy=Math.Clamp((area.Bottom-area.Y+9)/10,2,12);
        return hit with{Area=new(Math.Max(0,area.X-dx),Math.Max(0,area.Y-dy),
            Math.Min(w,area.Right+dx),Math.Min(h,area.Bottom+dy))};
    }
}
