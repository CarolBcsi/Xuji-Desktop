using System.Globalization;

namespace Xuji.Core;

public sealed record RouteSource(string Id,string Name,string Family,int Position,bool Enabled,bool Pinned,
    bool Paused,bool Bound,int Options,int Attachments,string State,string Health);
public sealed record RouteEpisode(int Episode,string Source,string Provider,string Line,string Attachment,
    string Before,string Gap,string Origin,bool Changed,bool Alternative,bool Review,bool CanReceive,
    bool CanMirror,string Reason,string Next){
    public bool HasAttachment=>!string.IsNullOrWhiteSpace(Attachment)&&Attachment!="—";
}
public sealed record RouteChoice(int Position,string Source,string Provider,string Line,string Access,
    string Reason,bool Winner,bool Mirror){
    public string Automatic {get;init;}="";
}
public sealed record RouteReview(string Show,int Season,string Title,string Intent,long Generation,
    string Policy,string Pin,string Catalog,DateTimeOffset? Trusted,DateTimeOffset? Expires,
    bool Tracking,bool Download,bool Upload,RouteSource[] Sources,RouteEpisode[] Rows,string Stamp){
    public string EditionLabel{get;init;}="字幕不限";
    public RouteEpisode[] Filter(string group,int? episode=null){
        Func<RouteEpisode,bool> include=group switch{
            "全部"=>_=>true,
            "回落"=>x=>x.Alternative,
            "无来源"=>x=>string.IsNullOrEmpty(x.Source),
            "有附件"=>x=>x.HasAttachment,
            "可投递"=>x=>x.CanReceive,
            "可镜像"=>x=>x.CanMirror,
            "待核对"=>x=>x.Review,
            _=>throw new ArgumentException("未知的分集来源筛选条件。",nameof(group))
        };
        return Rows.Where(x=>(episode is null||x.Episode==episode)&&include(x)).ToArray();
    }
}
public sealed record RoutePlan(RouteReview Previous,RouteReview Proposed,string[] Order,string Pin,string Stamp);

public sealed partial class Store {
    // Export the complete snapshot, never the filtered view or free-text route details.
    public static void ExportRouteReview(string path,RouteReview report){
        if(report==null||report.Season is <1 or >9999||report.Rows is not {Length: >0 and <=99999})
            throw new InvalidDataException("没有可导出的分集来源，请刷新后重试。");
        static string Provider(string value)=>value switch{
            "原站 FSDM" or "FSDM"=>"原站 FSDM",
            "AniCh 备选" or "AniCh"=>"AniCh 备选",
            _=>AnimeFlowProfiles.KnownNames.FirstOrDefault(n=>n==value)??"自定义来源"
        };
        static string Flag(bool value)=>value?"是":"否";
        var lines=new List<string>{"季号,集号,缺口,首选来源,附件来源,来源变化,回落,可投递,可镜像,待核对,范围"};
        var seen=new HashSet<int>();
        foreach(var row in report.Rows){
            if(row==null||row.Episode is <1 or >99999||!seen.Add(row.Episode))
                throw new InvalidDataException("分集编号无效或重复，请刷新后重试。");
            var gap=row.Gap is "已有" or "缺口" or "新增" or "无源"?row.Gap:"未核实";
            lines.Add(string.Join(',',report.Season.ToString(CultureInfo.InvariantCulture),
                row.Episode.ToString(CultureInfo.InvariantCulture),gap,
                string.IsNullOrEmpty(row.Source)?"—":Provider(row.Provider),
                row.HasAttachment?Provider(row.Attachment):"—",
                Flag(row.Changed),Flag(row.Alternative),Flag(row.CanReceive),Flag(row.CanMirror),
                Flag(row.Review),"离线来源快照"));
        }
        ReportCsv.WriteNew(path,lines);
    }
}
