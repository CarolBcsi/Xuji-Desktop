using Xuji.Mosaic;
using static Xuji.Mosaic.MosaicVideo;

internal static class OffsetChecks {
    internal static void Run(Action<bool,string> check){
        var spot=new Hit(18,new(212,337,235,360),.80f,Origin.Corroborated,1);
        var left=new Hit(17,new(197,313,232,354),.63f,Origin.Corroborated,1);
        var right=new Hit(21,new(217,320,249,360),.64f,Origin.Primary,1);
        check(ShortHoles([left,right]).SetEquals([18,19,20]),"detect a three-frame hole despite motion at the bottom edge");
        check(ShortHoles([left,right with{Scene=2}]).Count==0&&ShortHoles([left,right with{Frame=22}]).Count==0,
            "never infer a hole across cuts or extend an open track");
        var rows=new[]{spot,spot with{Frame=19},spot with{Frame=20}}.ToList();
        check(OffsetAgreement(rows,rows,[]).SequenceEqual(rows),"an independent and XL match on all three neighboring frames");
        check(OffsetAgreement(rows,[spot,rows[2]],[]).Count==0&&OffsetAgreement(rows,[spot,rows[1] with{Scene=2}],[]).Count==0,
            "a single XL match or a scene change never triggers a new mask");
        var face=new Hit(19,new(170,300,250,360),.92f,Origin.Face,1);
        check(OffsetAgreement(rows,rows,[face]).Count==0,"face overlap vetoes new detector votes");
        check(OffsetAgreement(rows,[spot],[]).Count==0,"an isolated XL vote cannot be reused by adjacent frames");
        check(OffsetAgreement(rows,rows.Select(h=>h with{Score=.48f}).ToList(),[]).Count==0,"weak XL matches stay in review only");
        var broad=rows.Select(h=>h with{Area=new(389,206,498,345),Score=.87f}).ToList();
        var small=rows.Select(h=>h with{Area=new(436,285,455,304),Score=.78f}).ToList();
        var categories=broad.ToDictionary(h=>h,_=>2);
        var xl=small.ToDictionary(h=>h,_=>1);
        check(OffsetAgreement(broad,small,[],categories,xl).SequenceEqual(small),"retain only the measured tight interior when both models agree for three frames");
        check(OffsetAgreement(broad,small[..2],[],categories,xl).Count==0&&
            OffsetAgreement(broad,small,[],categories,small.ToDictionary(h=>h,_=>3)).Count==0,
            "two frames or incompatible categories must not promote an inner box");
        check(OffsetAgreement(broad,small,[face with{Area=new(412,244,467,322)}],categories,xl).Count==0,
            "a face near the smaller area rejects the entire three-frame match");
        check(OffsetAgreement(rows,rows,[],rows.ToDictionary(h=>h,_=>2),rows.ToDictionary(h=>h,_=>3)).Count==0,
            "overlap does not turn two different labels into a confirmation");
    }
}
