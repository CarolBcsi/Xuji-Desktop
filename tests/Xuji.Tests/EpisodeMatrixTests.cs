using Xuji.Core;

public static class EpisodeMatrixTests {
    public static void Run(string temp,Action<bool,string> check){
        _=temp; // The matrix is deliberately independent of files, storage and the clock.
        var detail=new SiteDetail("show1","样例",2,"日本",1,"ok",[1,2,3,4,5],[1,2,4],[2],[],[]);
        CapturePosition Item(int episode,string state,int? current=null,int? proposed=null)=>
            new("55",detail.Id,detail.Season,episode,100+episode,"BV"+(100+episode).ToString("D10"),state,current,proposed);
        var absent=EpisodeMatrix.Build(detail,null);
        check(absent.Rows.Select(x=>x.Kind).SequenceEqual(["已有","已有","缺口","已有","新增"]),"03-15 actual inventory 1/2/4 splits missing 3 from new 5");
        check(absent.Rows.All(x=>x.State.Contains("未核实")&&x.NeedsAttention)&&absent.Summary.Contains("合集未核实"),"03-15 unavailable archives never prove absence");
        var noMatch=EpisodeMatrix.Build(detail,[]);
        check(noMatch.Rows.All(x=>x.State=="清单未见")&&noMatch.Rows[1].Rendered&&noMatch.Rows[1].Local,"03-15 complete slice with no matching archive differs from unavailable");
        check(noMatch.Rows[0].Action.Contains("本地")&&noMatch.Rows[1].Action.Contains("成片"),"03-15 inventory actions prefer existing material");
        check(noMatch.Summary.Contains("站点 5 集 / 最高 5")&&noMatch.Summary.Contains("本地 3 集 / 最高 4")&&
            noMatch.Summary.Contains("成片 1 集 / 最高 2")&&noMatch.Summary.Contains("合集 0 集 / 最高 —"),"03-15 separate counts and maxima");
        var sparse=EpisodeMatrix.Build(detail with{Episodes=[1,4],Local=[],Rendered=[]},[Item(6,"公开",1,1)]);
        check(sparse.Rows.Length==6&&sparse.Rows[2].Kind=="无源"&&!sparse.Rows[2].Source&&!sparse.Rows[2].Local&&
            sparse.Rows[2].Action.Contains("无源"),"03-15 missing episode number not invented as source");
        check(sparse.Rows[5].State=="公开"&&!sparse.Rows[5].Source&&sparse.Summary.Contains("合集 1 集 / 最高 6"),"03-15 archive-only evidence drives visible range");
        var captured=new[]{Item(4,"公开",null,3),Item(2,"在审"),Item(1,"公开",1,1),Item(3,"公开",3,2),Item(5,"转码中")};
        var mixed=EpisodeMatrix.Build(detail,captured);
        check(mixed.Rows.All(x=>x.Kind=="已有")&&mixed.Rows[0].Membership=="顺序一致"&&!mixed.Rows[0].NeedsAttention,"03-15 archive and pending inventory excluded from gaps");
        check(mixed.Rows[1].State=="在审"&&mixed.Rows[4].State=="转码中"&&mixed.Rows[1].Action.Contains("不重投"),"03-15 awaiting review and transcoding");
        check(mixed.Rows[2] is {Membership:"位置不符",Current:3,Proposed:2,NeedsAttention:true}&&
            mixed.Rows[3] is {Membership:"公开未入集",Current:null,Proposed:3,NeedsAttention:true},"03-15 order mismatch distinct from unjoined public");
        check(mixed.Summary.Contains("档案公开 3 集 / 最高 4")&&mixed.Summary.Contains("档案在审 1 集 / 最高 2")&&
            mixed.Summary.Contains("合集 2 集 / 最高 3"),"03-15 joined excludes public not yet added");
        foreach(var state in new[]{"处理中","退回","锁定","仅自见"}){
            var cell=EpisodeMatrix.Build(detail,[Item(3,state)]).Rows[2];
            check(cell.State==state&&cell.Kind=="已有"&&cell.NeedsAttention&&!cell.Action.Contains("可投"),"03-15 pending or restricted: "+state);
        }
        var provenance=EpisodeMatrix.Build(detail with{Published=[1,2],Review=[4]},[Item(1,"在审"),Item(4,"公开",1,1)]);
        check(provenance.Rows.Where(x=>x.Episode is 1 or 2 or 4).All(x=>x.State.Contains("冲突")&&x.NeedsAttention),"03-15 contradictory and absent archive states require review");
        check(EpisodeMatrix.Build(detail with{Published=[1],Review=[1]},null).Rows[0].State=="站点冲突","03-15 contradictory source flags");
        check(EpisodeMatrix.Build(detail with{Review=[3]},null).Rows[2].State.Contains("在审"),"03-15 site review retained without archive");
        check(EpisodeMatrix.Build(detail,[Item(1,"公开",1,1),Item(1,"退回")]).Rows[0] is {State:"档案冲突",Aid:null},"03-15 duplicate versions do not select first");
        check(EpisodeMatrix.Build(detail,[Item(1,"公开",1,1) with{Season=3}]).Rows.All(x=>x.NeedsAttention),"03-15 other season cannot leak");
        check(EpisodeMatrix.Build(detail,[Item(3,"unknown")]).Rows[2].State=="未核实","03-15 unrecognized status is not a gap");
        check(EpisodeMatrix.Build(detail with{Episodes=[0,1,1,100000]},[]).Rows.All(x=>x.State=="站点未核实"),"03-15 malformed input bounded and held");
        check(EpisodeMatrix.Build(detail with{Status="failed"},[]).Rows.All(x=>x.NeedsAttention),"03-15 failed site is not trusted");
        check(captured[0].Episode==4&&detail.Local.SequenceEqual([1,2,4]),"03-15 pure operation does not reorder source data");
    }
}
