namespace Xuji.Core;

public sealed record EpisodeCell(int Episode,bool Source,bool Local,bool Rendered,string State,
    string Membership,string Action,string Kind,bool NeedsAttention){
    public long? Aid {get;init;}
    public string Bvid {get;init;}="";
    public string Collection {get;init;}="";
    public int? Current {get;init;}
    public int? Proposed {get;init;}
    public string SourceText=>Source?"有":"无";
    public string LocalText=>Local?"有":"无";
    public string RenderedText=>Rendered?"有":"无";
}
public sealed record EpisodeSheet(EpisodeCell[] Rows,string Summary);

// A read-only view, not a dispatch plan. The caller supplies one verified
// account/show/season slice or null if there is no complete archive evidence.
public static class EpisodeMatrix {
    static string StateOf(string value)=>value switch{
        "公开" or "0" or "public"=>"公开",
        "在审" or "审核中" or "-30" or "review"=>"在审",
        "转码中" or "-60"=>"转码中",
        "处理中" or "-6" or "1" or "2"=>"处理中",
        "退回" or "-2" or "rejected"=>"退回",
        "仅自见" or "-50"=>"仅自见",
        "锁定" or "-4" or "locked"=>"锁定",
        _=>"未核实"
    };
    static HashSet<T> Repeated<T>(IEnumerable<T> values)=>values.GroupBy(x=>x).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
    static string Count(string name,IEnumerable<int> values){
        var set=values.ToHashSet();
        return $"{name} {set.Count} 集 / 最高 {(set.Count>0?set.Max().ToString():"—")}";
    }
    public static EpisodeSheet Build(SiteDetail detail,CapturePosition[]? archive){
        ArgumentNullException.ThrowIfNull(detail);
        bool badSite=detail.Status!="ok"||string.IsNullOrWhiteSpace(detail.Id)||detail.Season is <1 or >9999;
        HashSet<int> Set(int[]? value){
            var unique=(value??[]).Where(x=>x is >=1 and <=99999).ToHashSet();
            if(value==null||value.Length!=unique.Count)badSite=true;
            return unique;
        }
        var source=Set(detail.Episodes);var local=Set(detail.Local);var finished=Set(detail.Rendered);
        var published=Set(detail.Published);var review=Set(detail.Review);
        if(source.Count==0)badSite=true;
        var selected=(archive??[]).Where(x=>x!=null&&x.SiteId==detail.Id&&x.Season==detail.Season&&x.Episode is >=1 and <=99999).ToArray();
        bool wrongScope=archive!=null&&(selected.Length!=archive.Length||selected.Select(x=>x.Collection).Distinct().Count()>1);
        var duplicateAid=Repeated(selected.Select(x=>x.Aid));
        var duplicateBvid=Repeated(selected.Select(x=>x.Bvid));
        var duplicatePosition=Repeated(selected.Where(x=>x.Current!=null).Select(x=>x.Current));
        var byEpisode=selected.ToLookup(x=>x.Episode);
        var present=local.Concat(finished).Concat(published).Concat(review).Concat(byEpisode.Select(g=>g.Key)).ToHashSet();
        int highest=present.DefaultIfEmpty().Max();
        int last=Math.Max(highest,source.DefaultIfEmpty().Max());
        var rows=new EpisodeCell[last];
        for(int n=1;n<=last;n++){
            bool available=source.Contains(n),received=local.Contains(n),rendered=finished.Contains(n);
            string kind=!available?"无源":present.Contains(n)?"已有":n>highest?"新增":"缺口";
            bool sitePublic=published.Contains(n),siteReview=review.Contains(n);
            var matches=byEpisode[n];
            var item=matches.FirstOrDefault();
            string state=item==null?"清单未见":StateOf(item.State);
            bool duplicate=item!=null&&(matches.Count()!=1||duplicateAid.Contains(item.Aid)||
                duplicateBvid.Contains(item.Bvid)||duplicatePosition.Contains(item.Current));
            bool invalid=item!=null&&(item.Aid is <1 or >9007199254740991||!ArchiveCapture.Id(item.Collection)||
                item.Bvid is not {Length:12}||!item.Bvid.StartsWith("BV",StringComparison.Ordinal)||!item.Bvid.All(char.IsAsciiLetterOrDigit)||
                item.Current is <=0||item.Proposed is <=0||state!="公开"&&(item.Current!=null||item.Proposed!=null));
            EpisodeCell Cell(string status,string membership,string action,bool attention=true){
                if(!available&&action!="站点无源，请核实更新与集号")action="站点无源；"+action;
                return new(n,available,received,rendered,status,membership,action,kind,attention||!available){
                    Aid=invalid||duplicate?null:item?.Aid,Bvid=invalid||duplicate?"":item?.Bvid??"",
                    Collection=invalid||duplicate?"":item?.Collection??"",Current=invalid||duplicate?null:item?.Current,
                    Proposed=invalid||duplicate?null:item?.Proposed
                };
            }
            EpisodeCell Decide(){
                if(wrongScope||duplicate||invalid)
                    return Cell("档案冲突","待核实","核对番季、稿件双 ID、版本和合集位置");
                if(sitePublic&&siteReview)return Cell("站点冲突","待核实","站点同时标注公开与在审，请重新核对");
                if(badSite)return Cell("站点未核实","待核实","先刷新站点集号与库存证据");
                if(archive==null)
                    return Cell(sitePublic?"站点公开 · 未核实":siteReview?"站点在审 · 未核实":"未核实",
                        "未核实","先核对完整稿件档案与合集");
                if(sitePublic&&state!="公开"||siteReview&&state!="在审")
                    return Cell("站点与档案冲突","待核实","站点与稿件状态不符，请刷新两侧证据");
                if(item==null){
                    string action=rendered?"已有成片，核对版本和原稿":received?"本地已有素材，核对出片记录":
                        !available?"站点无源，请核实更新与集号":kind=="新增"?"尾部新增，核实来源及授权":"中间缺口，复核集号与来源";
                    return Cell(state,"不适用",action);
                }
                return state switch{
                    "公开" when item.Proposed==null=>Cell(state,"待核实","缺少排序证据，请复查合集"),
                    "公开" when item.Current==null=>Cell(state,"公开未入集","核对合集成员，不重传"),
                    "公开" when item.Current!=item.Proposed=>Cell(state,"位置不符",$"当前第 {item.Current} 位，应为第 {item.Proposed} 位，请核实"),
                    "公开"=>Cell(state,"顺序一致","已公开且入集，不重传",false),
                    "在审" or "处理中" or "转码中"=>Cell(state,"不适用","等待状态回查，不重投"),
                    "退回" or "仅自见" or "锁定"=>Cell(state,"不适用","核实原稿和具体原因，转人工复核"),
                    _=>Cell("未核实","待核实","状态未知，请核对原稿")
                };
            }
            rows[n-1]=Decide();
        }
        var parts=new List<string>{Count("站点",source),Count("本地",local),Count("成片",finished),
            Count("站点标注公开",published),Count("站点标注在审",review)};
        if(badSite)parts.Add("站点证据未核实");
        if(archive==null||wrongScope)parts.Add("档案、合集未核实");
        else{
            parts.Add(Count("档案",selected.Select(x=>x.Episode)));
            parts.Add(Count("档案公开",selected.Where(x=>StateOf(x.State)=="公开").Select(x=>x.Episode)));
            parts.Add(Count("档案在审",selected.Where(x=>StateOf(x.State)=="在审").Select(x=>x.Episode)));
            parts.Add(Count("合集",rows.Where(x=>x.Current>0).Select(x=>x.Episode)));
        }
        parts.Add($"缺口 {rows.Count(x=>x.Kind=="缺口")} · 新增 {rows.Count(x=>x.Kind=="新增")} · 无源 {rows.Count(x=>x.Kind=="无源")} · 待核 {rows.Count(x=>x.NeedsAttention)}");
        return new(rows,string.Join("  ·  ",parts));
    }
}
