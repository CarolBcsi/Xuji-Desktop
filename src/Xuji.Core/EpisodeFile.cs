using System.Text;
using System.Text.RegularExpressions;
namespace Xuji.Core;

public static class EpisodeFile {
    public static string Version(string title,string line){
        var mark=EditionTags.Classify(title,line);
        return mark.Extra?"疑似特典":mark.Language switch{"未知"=>"字幕待核","冲突"=>"字幕冲突",_=>mark.Language+"字幕"};
    }
    public static string Name(string title,int season,long episode,string source,string line,string caption=""){
        static string Clean(string text,int limit){
            var clean=new string(text.Normalize(NormalizationForm.FormC).Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'＿':c).ToArray()).Trim();
            if(clean.Length>limit)clean=clean[..limit].TrimEnd();
            return clean.Length==0?"未标注":clean;
        }
        if(episode<=0||string.IsNullOrWhiteSpace(title))throw new InvalidDataException("缺少作品或集号。");
        string label=line+" "+caption;
        var quality=Regex.Match(label,@"(?i)(?<![0-9])(?:4K|2160P|1080P|720P|480P)(?![0-9])");
        var tag=quality.Success?"【"+quality.Value.ToUpperInvariant()+"】":"";
        var seasonLabel=season>0?$"【S{season:D2}】":"";
        return $"『{Clean(title,88)}』第{episode}话{seasonLabel}【{Version(title,label)}】【{Clean(source,30)}·{Clean(line,44)}】{tag}.mp4";
    }
    internal static string Publish(string file,string folder,string name){
        var path=Path.Combine(folder,name);
        MediaEngine.RejectLinks(path);
        if(File.Exists(path))throw new IOException("同名正片已存在，未覆盖。");
        File.Move(file,path,false);
        return path;
    }
}
