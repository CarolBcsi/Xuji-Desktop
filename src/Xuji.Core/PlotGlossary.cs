using System.Text;
using System.Text.Json;

namespace Xuji.Core;

internal sealed record PlotTerm(string Original,string Machine,string Preferred);

// A user preference, never a stored copy of a plot. Only the matched subject's
// machine-translated result passes through these exact, non-recursive rules.
internal static class PlotGlossary {
    internal static PlotTerm[] Default(int subject)=>subject switch{
        586255=>[new("アキ","小晶","秋"),new("アキ","小秋","秋")],
        637802=>[new("シャンプー","洗发水","珊璞")],
        499474=>[new("タケミチ","竹道","武道"),new("イヌピー","犬皮","乾青宗"),new("パーちん","帕珍","阿帕"),
            new("ぺーやん","佩杨","阿呸"),new("マイキー","麦奇","佐野万次郎"),new("ドラケン","德拉肯","龙宫寺坚")],
        657084=>[new("獣使い","兽使","驯兽师")],
        _=>[]
    };
    static string Location(int subject){
        if(subject<=0)throw new InvalidDataException("需要有效的 Bangumi 条目。");
        return Path.Combine(RuntimePaths.Data,"PlotTerms",FormattableString.Invariant($"{subject}.json"));
    }
    static PlotTerm[] Verify(IEnumerable<PlotTerm> terms){
        var items=new List<PlotTerm>();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in terms){
            if(items.Count>=128)throw new InvalidDataException("每部作品最多可设置 128 条译名。");
            var original=row?.Original?.Trim()??"";
            var machine=row?.Machine?.Trim()??"";
            var preferred=row?.Preferred?.Trim()??"";
            if(original.Length is <1 or >64||machine.Length is <2 or >64||preferred.Length is <1 or >64||
               new[]{original,machine,preferred}.Any(s=>s.Any(char.IsControl)||!ChineseMachineTranslation.Accepts(s))||
               !ChineseMachineTranslation.IsChinese(preferred))
                throw new InvalidDataException($"第 {items.Count+1} 行请填原文、至少 2 个字符的机翻用词和中文译名，每项不超过 64 字。");
            if(!seen.Add(machine))throw new InvalidDataException($"第 {items.Count+1} 行的机翻用词重复，请只保留一个对应译名。");
            items.Add(new(original,machine,preferred));
        }
        return items.ToArray();
    }
    internal static PlotTerm[] Read(int subject){
        var file=Location(subject);
        if(!File.Exists(file))return Default(subject);
        MediaEngine.RejectLinks(file);
        try{
            using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if(input.Length>256*1024)throw new InvalidDataException("本作译名表过大。");
            return Verify(JsonSerializer.Deserialize<PlotTerm[]>(input,new JsonSerializerOptions{AllowDuplicateProperties=false})
                ??throw new InvalidDataException("译名表缺少词条。"));
        }catch(JsonException e){throw new InvalidDataException("本作译名文件无法读取，请检查文件格式。",e);}
    }
    internal static void Save(int subject,IEnumerable<PlotTerm> terms){
        var file=Location(subject);
        var checkedTerms=Verify(terms);
        var directory=Path.GetDirectoryName(file)!;
        MediaEngine.RejectLinks(file);
        Directory.CreateDirectory(directory);
        ShelfFiles.Folder(directory);
        var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(output,checkedTerms);
                output.Flush(true);
            }
            File.Move(tmp,file,true);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static string Apply(int subject,string original,string translated){
        if(subject<=0||translated=="")return translated;
        var rules=Read(subject).Where(x=>original.Contains(x.Original,StringComparison.Ordinal)&&
            translated.Contains(x.Machine,StringComparison.Ordinal)).OrderByDescending(x=>x.Machine.Length).ToArray();
        if(rules.Length==0)return translated;
        var output=new StringBuilder();
        for(int i=0;i<translated.Length;){
            var match=rules.FirstOrDefault(r=>translated.AsSpan(i).StartsWith(r.Machine,StringComparison.Ordinal));
            if(match==null)output.Append(translated[i++]);
            else{output.Append(match.Preferred);i+=match.Machine.Length;}
        }
        return output.ToString();
    }
}
