using System.Globalization;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record WeekReceiptLine(string Show,int Season,string Title,int Episode,string Provider,string Line,
    string Gap,string FileName,bool Eligible,bool Review,bool CanBind,string Reason){
    public string Label=>$"{Title} · S{Season}";
    public string Action=>Eligible?"可投递":Review?"待核对":"不可投递";
}

public sealed record WeekReceiving(WeekSheet Sheet,WeekRow[] Selected,WeekReceiptLine[] Rows,string Stamp){
    public WeekReceiptLine[] Filter(string group,string query){
        Func<WeekReceiptLine,bool> include=group switch{
            "全部"=>_=>true,
            "可投递"=>x=>x.Eligible,
            "待核对"=>x=>x.Review,
            "不可投递"=>x=>!x.Eligible,
            _=>throw new ArgumentException("未知的整周收件筛选条件。",nameof(group))
        };
        if(string.IsNullOrWhiteSpace(query))return Rows.Where(include).ToArray();
        var key=SourceMatching.Normalize(query);
        if(key.Length==0)return [];
        bool Match(string value)=>SourceMatching.Normalize(value).Contains(key,StringComparison.Ordinal);
        return Rows.Where(include).Where(x=>Match(x.Title)||Match(x.Show)||Match(x.Provider)||Match(x.Line)||
            Match(x.FileName)||Match(x.Gap)||x.Episode>0&&Match($"第{x.Episode}集")).ToArray();
    }
}

public sealed record WeekArrival(WeekReceiptLine Row,bool Present){
    public string Status=>Present?"已见":"待投递";
}
public sealed record WeekEnrollment(WeekReceiving Board,WeekArrival[] Items,string Folder,string Tail,string TailHash,string Stamp);

public sealed partial class Store {
    // A packing list, not a transferable approval. Emit only canonical file names and known provider labels.
    public static void ExportWeekReceipt(string path,WeekReceiptLine[] rows){
        if(rows==null||rows.Length is <1 or >200)
            throw new InvalidDataException("请选择 1 至 200 个可投递的分集。");
        var lines=new List<string>{"文件名,季号,集号,来源,范围"};
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var row in rows){
            if(row==null||!row.Eligible||row.Season is <1 or >9999||row.Episode is <1 or >99999||
               !Regex.IsMatch(row.Show??"",@"\A[A-Za-z0-9]{1,64}\z"))
                throw new InvalidDataException("投递资格或番季信息无效，请刷新重选。");
            var file=FormattableString.Invariant($"{row.Show}-S{row.Season:00}E{row.Episode:00}.mp4");
            if(row.FileName!=file||!seen.Add(file))
                throw new InvalidDataException("文件名与分集不符或存在同名投递项。");
            var source=row.Provider switch{
                "原站 FSDM" or "FSDM"=>"原站 FSDM",
                "AniCh 备选" or "AniCh"=>"AniCh 备选",
                _=>AnimeFlowProfiles.KnownNames.FirstOrDefault(n=>n==row.Provider)??"自定义来源"
            };
            lines.Add(string.Join(',',file,row.Season.ToString(CultureInfo.InvariantCulture),
                row.Episode.ToString(CultureInfo.InvariantCulture),source,"本机投递清单"));
        }
        ReportCsv.WriteNew(path,lines);
    }
}
