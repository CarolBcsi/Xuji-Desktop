namespace Xuji.Mosaic;

internal sealed partial class MosaicVideo {
    readonly record struct CrossMatch(Hit Main,Hit Opinion,double Agreement);

    // A small region inside a large face (or the reverse) can have a low
    // IoU despite covering the entire smaller rectangle. Include the same
    // protective margin used by Refine before comparing their intersection.
    static bool CrossFace(Box box,Box face){
        int w=box.Right-box.X,h=box.Bottom-box.Y;
        int dx=Math.Clamp((w+9)/10,2,12),dy=Math.Clamp((h+9)/10,2,12);
        int x=Math.Min(box.Right+dx,face.Right)-Math.Max(box.X-dx,face.X);
        int y=Math.Min(box.Bottom+dy,face.Bottom)-Math.Max(box.Y-dy,face.Y);
        return x>0&&y>0&&4*x*y>=Math.Min(w*h,(face.Right-face.X)*(face.Bottom-face.Y));
    }

    static List<Hit> CrossOrder(List<Hit> hits){
        int last=-1;
        bool sorted=true;
        foreach(var hit in hits){
            var b=hit.Area;
            if(hit.Frame<0||hit.Scene<0||!(hit.Score>=0&&hit.Score<=1)||
               b.X<0||b.Y<0||b.Right>Size||b.Bottom>Size||b.X>=b.Right||b.Y>=b.Bottom)
                throw new InvalidDataException("复核框、分数或帧序异常，未生成副本。");
            if(last>hit.Frame)sorted=false;
            last=hit.Frame;
        }
        return sorted?hits:hits.OrderBy(h=>h.Frame).ToList();
    }

    internal static List<Hit> ConfirmCandidates(List<Hit> raw,List<Hit> opinions,List<Hit> faces,double fps){
        if(!(fps>=1&&fps<=120))throw new InvalidDataException("复核帧率异常。");
        int required=Math.Max(4,(int)Math.Ceiling(fps/8));
        if(raw.Count<required||opinions.Count<required)return [];
        raw=CrossOrder(raw);
        opinions=CrossOrder(opinions);
        faces=CrossOrder(faces);
        var matched=new List<CrossMatch>();
        var choices=new List<CrossMatch>();
        int opinion=0,face=0;
        for(int i=0;i<raw.Count;){
            int frame=raw[i].Frame;
            while(opinion<opinions.Count&&opinions[opinion].Frame<frame)opinion++;
            while(face<faces.Count&&faces[face].Frame<frame-1)face++;
            choices.Clear();
            while(i<raw.Count&&raw[i].Frame==frame){
                var at=raw[i++];
                if(at.Source!=Origin.Primary||at.Score is <.30f or >=.60f)continue;
                for(int j=opinion;j<opinions.Count&&opinions[j].Frame==frame;j++){
                    var other=opinions[j];
                    if(other.Scene!=at.Scene||other.Score<.42f)continue;
                    double agreement=Overlap(at.Area,other.Area);
                    if(agreement<.55)continue;
                    // A face can briefly vanish from the negative detector.
                    // The adjacent-frame veto cannot cross a scene boundary.
                    bool blocked=false;
                    for(int k=face;k<faces.Count&&faces[k].Frame-frame<=1;k++){
                        var veto=faces[k];
                        if(veto.Scene==at.Scene&&(CrossFace(at.Area,veto.Area)||CrossFace(other.Area,veto.Area))){
                            blocked=true;
                            break;
                        }
                    }
                    if(!blocked)choices.Add(new(at,other,agreement));
                }
            }
            // Give each independent observation at most one vote per frame.
            int start=matched.Count;
            choices.Sort(static (a,b)=>b.Agreement!=a.Agreement?b.Agreement.CompareTo(a.Agreement):
                b.Opinion.Score.CompareTo(a.Opinion.Score));
            foreach(var choice in choices){
                bool used=false;
                for(int j=start;j<matched.Count;j++){
                    if(matched[j].Main.Area==choice.Main.Area||matched[j].Opinion.Area==choice.Opinion.Area){
                        used=true;
                        break;
                    }
                }
                if(!used)matched.Add(choice);
            }
        }

        // Each accepted pair must belong to a full consecutive window.
        // Both tracks must stay aligned independently. Do not interpolate.
        var accepted=new bool[matched.Count];
        Span<int> window=stackalloc int[required];
        for(int i=0;i<matched.Count;i++){
            var first=matched[i];
            window[0]=i;
            int cursor=i+1,depth=1;
            for(;depth<required;depth++){
                var prior=matched[window[depth-1]];
                int best=-1;
                double quality=.60;
                while(cursor<matched.Count&&matched[cursor].Main.Frame-first.Main.Frame<=depth){
                    int j=cursor++;
                    var next=matched[j];
                    if(next.Main.Frame-first.Main.Frame!=depth||next.Main.Scene!=first.Main.Scene||
                       Overlap(first.Main.Area,next.Main.Area)<.50||Overlap(first.Opinion.Area,next.Opinion.Area)<.50)continue;
                    double match=Math.Min(Overlap(prior.Main.Area,next.Main.Area),Overlap(prior.Opinion.Area,next.Opinion.Area));
                    if(match<quality)continue;
                    quality=match;
                    best=j;
                }
                if(best<0)break;
                window[depth]=best;
            }
            if(depth==required)foreach(int j in window)accepted[j]=true;
        }
        var result=new List<Hit>();
        for(int i=0;i<matched.Count;i++)if(accepted[i]){
            var pair=matched[i];
            result.Add(pair.Main with{Score=pair.Opinion.Score,Source=Origin.Corroborated});
        }
        return result;
    }
}
