using static Xuji.Mosaic.MosaicVideo;

internal static class CrossChecks {
    internal static void Run(Action<bool,string> check){
        static Hit At(int frame,float score,int x=100,int scene=0,Origin source=Origin.Primary)=>
            new(frame,new(x,100,x+40,136),score,source,scene);
        static List<Hit> Track(int count,float score,int x=100)=>
            Enumerable.Range(0,count).Select(i=>At(i,score,x)).ToList();
        static List<Hit> Votes(List<Hit> primary,List<Hit> other,List<Hit>? faces=null,double fps=24)=>
            ConfirmCandidates(primary,other,faces??[],fps);

        var primary=Enumerable.Range(0,18).Select(i=>At(i,.37f+.01f*(i%4),100+i%3)).ToList();
        var other=Enumerable.Range(0,18).Select(i=>At(i,.44f+.01f*(i%4),102+i%3)).ToList();
        var original=primary.ToArray();
        var confirmed=Votes(primary,other);
        check(confirmed.Count==18&&confirmed.Select((hit,i)=>hit==(primary[i] with{
            Source=Origin.Corroborated,Score=other[i].Score})).All(ok=>ok)&&primary.SequenceEqual(original),
            "18 stable borderline pairs keep the exact primary geometry and independent score");
        check(Votes(Track(3,.22f),Track(3,.72f)).Count==0&&Votes(Track(18,.22f),Track(18,.72f)).Count==0&&
            Votes(Track(3,.37f),Track(3,.72f)).Count==0,"strong opinions cannot lift low primary scores or a three-frame flash");
        check(Votes(Track(4,.30f),Track(4,.42f)).Count==4&&Votes(Track(8,.60f),Track(8,.89f)).Count==0&&
            Votes(Track(8,.39f),Track(8,.419f)).Count==0,"borderline primary and independent score limits");
        check(Votes([],other).Count==0&&Votes(primary,[]).Count==0&&
            Votes(primary.Select(p=>p with{Source=Origin.Tile}).ToList(),other).Count==0&&
            Votes(primary.Select(p=>p with{Source=Origin.Secondary}).ToList(),other).Count==0,
            "opinions, zoom tiles and secondary-only boxes cannot draw a new region");
        check(Votes(primary,Track(18,.91f,121)).Count==0&&
            Votes(primary,other.Select(h=>h with{Scene=1}).ToList()).Count==0,
            "corroboration needs strong overlap in the same frame and scene");
        var duplicates=Track(3,.38f).SelectMany(h=>Enumerable.Repeat(h,4)).ToList();
        check(Votes(duplicates,Track(3,.82f).SelectMany(h=>Enumerable.Repeat(h,4)).ToList()).Count==0&&
            Votes([..primary,..primary],[..other,..other]).Count==18,
            "repeated boxes cannot vote as additional timestamps or duplicate the output");
        var cut=Track(6,.39f).Select(h=>h with{Scene=h.Frame/3}).ToList();
        check(Votes(cut,cut.Select(h=>h with{Score=.8f}).ToList()).Count==0&&
            Votes(Track(7,.39f),Track(7,.70f).Where(h=>h.Frame!=3).ToList()).Count==0&&
            Votes(Track(7,.39f),Track(7,.70f).Select(h=>h.Frame==3?h with{Score=.25f}:h).ToList()).Count==0,
            "cuts, missing observations and a weak independent frame break a track");
        var alternating=Enumerable.Range(0,8).Select(i=>At(i,.69f,i%2==0?90:110)).ToList();
        var drifting=Enumerable.Range(0,8).Select(i=>At(i,.38f,100+7*i)).ToList();
        check(Votes(Track(8,.38f),alternating).Count==0&&Votes(drifting,drifting.Select(h=>h with{Score=.7f}).ToList()).Count==0,
            "both tracks must remain stable and cannot drift to an adjacent object");
        var face=At(5,.8f) with{Area=new(45,45,205,190)};
        check(Votes(primary,other,primary.Select(h=>face with{Frame=h.Frame}).ToList()).Count==0&&
            Votes(primary,other,Track(18,.7f).Select(h=>h with{Area=new(113,110,123,122)}).ToList()).Count==0,
            "a small candidate inside a face and a face inside a large candidate are both vetoed");
        var neighbors=Votes(Track(11,.37f),Track(11,.45f),[face]);
        check(neighbors.Select(h=>h.Frame).SequenceEqual([0,1,2,3,7,8,9,10])&&
            Votes(Track(11,.37f),Track(11,.45f),[face with{Scene=1}]).Count==11,
            "an isolated face veto covers its adjacent frames without crossing scene boundaries");
        var multiple=Votes([..primary,..Track(18,.38f,280)],[..other,..Track(18,.50f,281)],Track(18,.7f));
        check(multiple.Count==18&&multiple.All(h=>h.Area.X==280)&&multiple.Select(h=>h.Frame).SequenceEqual(Enumerable.Range(0,18)),
            "a face veto is local and leaves a second independent track in frame order");
        check(Votes(Track(4,.39f),Track(4,.44f),fps:24000d/1001).Count==4&&
            Votes(Track(4,.39f),Track(4,.44f),fps:60).Count==0&&Votes(Track(8,.39f),Track(8,.44f),fps:60).Count==8,
            "high frame rates still require enough time to establish continuous support");
    }
}
