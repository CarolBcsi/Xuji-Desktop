using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record ShelfHealth(long Id,string Show,int Season,string Title,string Source,string Provider,string Line,
    string State,string Result,string Note,DateTimeOffset? Checked,DateTimeOffset? Trusted,int[] Episodes,int[] Added,
    DateTimeOffset? Next,bool CanRepair){
    public string Revision{get;init;}="";
    public string Label=>$"{Title} · S{Season}";
    // A retained snapshot is not evidence that a failed check saw zero new episodes.
    internal bool Known=>Result is "正常更新" or "无新增" or "已修复";
    public string Current=>Known?Episodes.Length.ToString(CultureInfo.InvariantCulture):"未知";
    public string Previous=>Trusted==null&&Episodes.Length==0?"—":Episodes.Length.ToString(CultureInfo.InvariantCulture);
    public string Delta=>!Known||Added.Length==0?"—":string.Join("、",Added.Take(60))+
        (Added.Length>60?$" …（共 {Added.Length} 集）":"");
    static string Shanghai(DateTimeOffset? value)=>value?.ToOffset(TimeSpan.FromHours(8))
        .ToString("yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture)??"—";
    public string LastText=>Shanghai(Checked);
    public string TrustedText=>Shanghai(Trusted);
    public string NextText=>Shanghai(Next);
    public string Advice=>Result switch{
        "待复核" when CanRepair=>"先核对原详情文件、番名和线路，再预检修复。不会自动恢复观察。",
        "待复核"=>"核对本季最新计划、映射与来源权限。历史集号不能作为收件依据。",
        "已修复"=>"仅恢复了分集映射。如需继续观察，请重新登记计划。",
        _ when State!="等待"=>"此计划不再执行，请查看本季最新计划。",
        "正常更新"=>"到按季工作台核对独立缺集与可用线路。新增集号不代表已下载。",
        "无新增"=>"本次未发现新增集号，等待下一次观察。",
        _=>"尚未完成检查，请核对下次观察时间和运行状态。"
    };
}

public sealed record ShelfReport(string Intent,long Generation,ShelfHealth[] Rows){
    internal static bool ValidResult(string result)=>result is "正常更新" or "无新增" or "未检查" or "待复核" or "已修复";
    public ShelfHealth[] Filter(string result,string query){
        if(result!="全部"&&!ValidResult(result))throw new ArgumentException("未知的观察结果。",nameof(result));
        if(string.IsNullOrWhiteSpace(query))return Rows.Where(x=>result=="全部"||x.Result==result).ToArray();
        var key=SourceMatching.Normalize(query);
        if(key.Length==0)return [];
        bool Match(string value)=>SourceMatching.Normalize(value).Contains(key,StringComparison.Ordinal);
        return Rows.Where(x=>(result=="全部"||x.Result==result)&&
            (Match(x.Title)||Match(x.Show)||Match(x.Provider)||Match(x.Source)||Match(x.Line))).ToArray();
    }
}

public sealed partial class Store {
    // Deliberately exclude all free text, including names, line labels, diagnostics and source IDs.
    static string HealthCsvRow(ShelfHealth row){
        if(row==null||row.Id<=0||row.Season is <1 or >9999||!ShelfReport.ValidResult(row.Result)||
           row.State is not ("等待" or "已失效" or "已撤销" or "待复核" or "已修复"))
            throw new InvalidDataException("观察记录无效，请刷新后重新导出。");
        return string.Join(',',row.Id.ToString(CultureInfo.InvariantCulture),row.Season.ToString(CultureInfo.InvariantCulture),
            row.State,row.Result,row.LastText,row.TrustedText,row.NextText,row.Current,row.Previous,
            row.Known?row.Added.Length.ToString(CultureInfo.InvariantCulture):"未知","离线观察");
    }

    public static void ExportHealth(string path,ShelfHealth[] rows){
        if(rows==null||rows.Length==0)throw new InvalidDataException("没有可导出的观察记录。");
        var name=Path.GetFileName(path);
        if(string.IsNullOrWhiteSpace(name)||name.Length>255||name!=name.Trim()||
           !".csv".Equals(Path.GetExtension(name),StringComparison.OrdinalIgnoreCase)||
           string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name))||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
           Regex.IsMatch(name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|~[0-9]+(?:\.|\z)")||
           Regex.IsMatch(name.Split('.')[0].TrimEnd(),@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\z",
               RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            throw new InvalidDataException("请选择普通的 .csv 文件名。");
        var folder=ShelfFiles.Folder(Path.GetDirectoryName(path)??"");
        var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        bool owned=false;
        try{
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;
                using(var csv=new StreamWriter(stream,new UTF8Encoding(true,true),65536,leaveOpen:true){NewLine="\r\n"}){
                    csv.WriteLine("计划号,季号,计划状态,观察结果,检查时间（上海）,最近可信时间（上海）,下次观察（上海）,当前集数,最近可信集数,新增集数,范围");
                    foreach(var row in rows)csv.WriteLine(HealthCsvRow(row));
                }
                stream.Flush(true);
            }
            ShelfFiles.Folder(folder);
            File.Move(temp,Path.Combine(folder,name),false);
            owned=false;
        }finally{
            if(owned){
                ShelfFiles.Folder(folder);
                File.Delete(temp);
            }
        }
    }
}
