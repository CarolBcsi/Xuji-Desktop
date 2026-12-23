using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Unicode;

namespace Xuji.Core;

public sealed partial class Store {
    static readonly JsonSerializerOptions DeskJson=new(){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,WriteIndented=true,
        Encoder=JavaScriptEncoder.Create(UnicodeRanges.BasicLatin,UnicodeRanges.CjkUnifiedIdeographs,UnicodeRanges.GeneralPunctuation)
    };

    public void ExportDesk(DeskReport report,string file){
        var name=Path.GetFileName(file);
        if(string.IsNullOrWhiteSpace(name)||name.Length>255||name!=name.Trim()||
            name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
            !".json".Equals(Path.GetExtension(name),StringComparison.OrdinalIgnoreCase)||
            string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name))||
            Regex.IsMatch(name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|~[0-9]+(?:\.|\z)")||
            Regex.IsMatch(name.Split('.')[0].TrimEnd(),@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\z",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            throw new InvalidDataException("请使用普通的 .json 文件名。");
        var folder=ShelfFiles.Folder(Path.GetDirectoryName(file)??"");
        var current=ReadDesk(report.Show,report.Season);
        if(!current.Matches(report))
            throw new InvalidOperationException("工作台数据或授权已变化，请刷新后再导出。");

        // Only emit computed facts. Never serialize the report or the routes:
        // free-form queue/status strings may themselves contain private details.
        var summary=new{
            format="xuji-season-desk-v1",scope="离线工作台快照，非线上验收或调度授权",
            current.Season,metrics=current.Metrics.Select(m=>new{m.Name,m.Count,m.Highest}),
            rows=current.Rows.Select(r=>new{
                r.Episode,r.Listed,r.Options,
                gap=r.Gap is "已有" or "缺口" or "新增" or "无源"?r.Gap:"未核实",
                r.CanReceive,r.CanMirror,r.Active,r.Failures,r.Review,r.Received,r.Completed,
                simulatedReadback=r.Submission=="模拟回读一致",
                archivePublic=r.Archive=="公开",archiveInReview=r.Archive=="在审",
                inCollection=r.Membership is "顺序一致" or "位置不符"
            })
        };
        var temp=Path.Combine(ShelfFiles.Folder(folder),Guid.NewGuid().ToString("N")+".tmp");
        bool owned=false;
        try{
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;
                JsonSerializer.Serialize(output,summary,DeskJson);
                output.Flush(true);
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
