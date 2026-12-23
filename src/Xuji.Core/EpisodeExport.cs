using System.Globalization;
using System.Text;

namespace Xuji.Core;

public static class EpisodeExport {
    public const string Header="来源站点,站点ID,季,集号,网站,本地,成片,稿件状态,合集状态,分类,需关注,处理建议,AID,BVID,合集ID,当前位置,建议位置,证据状态,采集时间（含时区）,数据范围";

    static string Destination(string destination){
        if(string.IsNullOrWhiteSpace(destination)||!Path.IsPathFullyQualified(destination)||
           destination[0] is '\\' or '/'||destination.AsSpan(2).Contains(':')||
           !string.Equals(Path.GetExtension(destination),".csv",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择本机固定磁盘上的新 CSV 文件。");
        var path=Path.GetFullPath(destination);
        if(new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("导出仅限本机固定磁盘。");
        var file=Path.GetFileName(path);
        if(string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path))||file.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
            throw new InvalidDataException("导出文件名无效。");
        var chain=new Stack<string>();
        for(string? p=Path.GetDirectoryName(path);p!=null;p=Path.GetDirectoryName(p))chain.Push(p);
        foreach(var folder in chain){
            var name=Path.GetFileName(folder);
            if(name is "01-B站投稿流水线" or "02-追番监控" or "03-素材去重" or "04-达芬奇渲染" or "重构交接"||
                name=="工具"&&string.Equals(Path.GetFileName(Path.GetDirectoryName(folder)),"Snow Output",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请在旧系统目录以外保存核对表。");
            if(File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("导出目录不能包含链接或重解析点。");
        }
        if(File.Exists(path)||Directory.Exists(path))throw new InvalidDataException("不覆盖原文件，请使用新名称。");
        return path;
    }

    static string TextCell(string value){
        if(string.IsNullOrWhiteSpace(value)||value.Length>512||value.Any(c=>char.IsControl(c)||
            char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            throw new InvalidDataException("导出字段为空、过长或包含非法控制字符。");
        var normalized=value.Normalize(NormalizationForm.FormKC).TrimStart();
        if(normalized.Length==0||normalized[0] is '=' or '+' or '-' or '@' or '\'')
            throw new InvalidDataException("导出字段含疑似表格公式。");
        return "\""+value.Replace("\"","\"\"")+"\"";
    }
    static string Number(long? value)=>value?.ToString(CultureInfo.InvariantCulture)??"";
    static string Line(EpisodeCell row,string prefix,string suffix){
        if(row.Kind is not ("已有" or "新增" or "缺口" or "无源")||row.Aid is <=0 or >9007199254740991||
            row.Bvid==null||row.Collection==null||row.Collection!=""&&!ArchiveCapture.Id(row.Collection)||
            row.Bvid!=""&&(row.Bvid.Length!=12||!row.Bvid.StartsWith("BV",StringComparison.Ordinal)||!row.Bvid.All(char.IsAsciiLetterOrDigit))||
            row.Current is <=0 or >ArchiveCapture.MaxRows||row.Proposed is <=0 or >ArchiveCapture.MaxRows)
            throw new InvalidDataException("逐集分类、稿件 ID、合集 ID 或位置字段无效。");
        return string.Join(",",prefix,Number(row.Episode),row.SourceText,row.LocalText,row.RenderedText,
            TextCell(row.State),TextCell(row.Membership),row.Kind,row.NeedsAttention?"是":"否",TextCell(row.Action),
            Number(row.Aid),row.Bvid,row.Collection,Number(row.Current),Number(row.Proposed),suffix);
    }

    public static void Write(string destination,string site,string id,int season,string status,DateTimeOffset captured,
        IReadOnlyList<EpisodeCell> rows){
        if(!ArchiveCapture.Site(site)||!ArchiveCapture.Site(id)||season is <1 or >9999||captured<DateTimeOffset.UnixEpoch)
            throw new InvalidDataException("来源、站点 ID、季号或采集时间无效。");
        if(rows==null||rows.Count is <1 or >99999)throw new InvalidDataException("没有逐集明细，或条目数超出限制。");
        var prefix=string.Join(",",TextCell(site),TextCell(id),Number(season));
        var suffix=string.Join(",",TextCell(status),captured.ToString("O",CultureInfo.InvariantCulture),"离线核对 · 非调度指令");
        var ordered=rows.ToArray();
        if(ordered.Any(x=>x==null||x.Episode is <1 or >99999)||ordered.DistinctBy(x=>x.Episode).Count()!=ordered.Length)
            throw new InvalidDataException("集号缺失、重复或超出范围。");
        Array.Sort(ordered,(a,b)=>a.Episode.CompareTo(b.Episode));
        var target=Destination(destination);
        var stage=Path.Combine(Path.GetDirectoryName(target)!,"xuji-episodes-"+Guid.NewGuid().ToString("N")+".partial");
        bool owned=false;
        try{
            using(var output=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;
                using(var csv=new StreamWriter(output,new UTF8Encoding(true,true),65536,leaveOpen:true){NewLine="\r\n"}){
                    csv.WriteLine(Header);
                    foreach(var row in ordered)csv.WriteLine(Line(row,prefix,suffix));
                }
                output.Flush(true);
            }
            File.Move(stage,target,false);
            owned=false;
        }finally{
            if(owned)File.Delete(stage);
        }
    }
}
