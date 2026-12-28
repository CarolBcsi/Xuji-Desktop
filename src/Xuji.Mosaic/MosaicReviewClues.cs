namespace Xuji.Mosaic;

internal sealed partial class MosaicVideo {
    // Stage 2 is seek information only. It is generated after the final
    // masks, so it cannot give any detector an extra vote.
    static List<Hit> ReviewClues(List<Hit> opinions,List<Hit> faces,List<Hit> raw,List<Hit> masks){
        var indexed=raw.Where(x=>x.Source==Origin.Corroborated).ToHashSet();
        var byFrame=masks.ToLookup(m=>m.Frame);
        var hints=new List<Hit>();
        foreach(var op in opinions){
            if(op.Score<.40f||indexed.Contains(op))continue;
            var same=byFrame[op.Frame];
            if(!same.Any(m=>m.Scene==op.Scene&&Shared(m.Area,op.Area)>0)||
                same.Any(m=>m.Scene==op.Scene&&Shared(m.Area,op.Area)==AreaOf(op.Area)))continue;
            // The viewer checks coverage by the union of all masks.
            hints.Add(op);
        }
        foreach(var f in faces){
            foreach(var m in byFrame[f.Frame]){
                if(m.Scene!=f.Scene||4*Shared(m.Area,f.Area)<Math.Min(AreaOf(m.Area),AreaOf(f.Area)))continue;
                hints.Add(f);
                break;
            }
        }
        return hints.OrderBy(h=>h.Frame).ToList();
    }
}
