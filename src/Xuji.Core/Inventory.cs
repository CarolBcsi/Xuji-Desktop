using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
namespace Xuji.Core;

public sealed record AssetPreview(string Name,long Size,string Target,string Status,string Digest="",bool Copy=false){
    public string Protection{get;init;}="";
}
public static class Inventory {
    const string Numerals="[0-9零〇一二两兩三四五六七八九十百千万萬]+";
    const RegexOptions IgnoreCase=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    static readonly Regex Episode=new(@"第\s*(?<episode>"+Numerals+@")\s*[集话話]|(?:^|[\s_-])S(?<season>[0-9]+)E(?<episode>[0-9]+)",IgnoreCase);
    static readonly Regex Season=new(@"(?:第\s*(?<value>"+Numerals+@")\s*季|(?<![A-Za-z])S\s*(?<value>[0-9]+))$",IgnoreCase);
    static readonly Regex Extra=new(@"预告|預告|花絮|特典|番外|特别篇|特別篇|先导片|先導片|(?<![A-Z])(?:PV|OP|ED|OVA|OAD|SP|NCOP|NCED|TRAILER)(?![A-Z])",IgnoreCase);
    static int Number(string text){
        if(text.All(char.IsAsciiDigit))return int.TryParse(text,out var n)?n:0;
        const string digits="零一二三四五六七八九";
        text=text.Replace('〇','零').Replace('两','二').Replace('兩','二');
        if(text.All(digits.Contains)){
            int number=0;
            foreach(char c in text){
                number=number*10+digits.IndexOf(c);
                if(number>99999)return 0;
            }
            return number;
        }
        int total=0,last=100000,pending=-1;
        bool zero=false;
        foreach(var ch in text){
            var digit=digits.IndexOf(ch);
            if(digit==0){
                if(total==0||pending>=0||zero||last<=10)return 0;
                zero=true;continue;
            }
            if(digit>0){
                if(pending>=0)return 0;
                pending=digit;continue;
            }
            int unit=ch switch{'十'=>10,'百'=>100,'千'=>1000,'万' or '萬'=>10000,_=>0};
            if(unit==0||unit>=last||(pending<0&&(unit!=10||total!=0))||
               (total>0&&zero!=(unit*10<last)))return 0;
            total+=Math.Max(1,pending)*unit;pending=-1;last=unit;zero=false;
        }
        // 一百二 could mean 102 or 120. Require 一百零二 or 一百二十.
        if(zero&&pending<0||pending>=0&&last>10&&!zero)return 0;
        return total+Math.Max(0,pending);
    }
    static string? Version(string rest){
        string part="",source="";
        while(rest!=""){
            rest=rest.TrimStart(' ','-','_');
            var token=Regex.Match(rest,@"^(?:\(([^()]+)\)|\[([^\[\]]+)\]|【([^【】]+)】|(上篇?|下篇?|MV|CR|IQ|[ABCD]))",IgnoreCase);
            if(!token.Success)return null;
            var value=token.Groups.Cast<Group>().Skip(1).First(g=>g.Success).Value.Trim().ToUpperInvariant();
            switch(value){
                case "上" or "下" or "上篇" or "下篇" when part=="": part=" "+value[0]+"篇"; break;
                case "MV" or "CR" or "IQ" or "A" or "B" or "C" or "D" when source=="": source=" "+value; break;
                default:return null;
            }
            rest=rest[token.Length..].Trim();
        }
        return part+source;
    }
    static AssetPreview Parse(string name,long length){
        AssetPreview Hold(string reason)=>new(name,length,"",reason);
        var stem=Path.GetFileNameWithoutExtension(name).Normalize(NormalizationForm.FormKC).Trim();
        if(stem.EndsWith(".part",StringComparison.OrdinalIgnoreCase))return Hold("临时文件");
        if(length==0)return Hold("空文件");
        if(Extra.IsMatch(stem))return Hold("非正片");
        var clean=Regex.Replace(stem,@"\s*\([0-9]+\)$","");
        var hits=Episode.Matches(clean);
        if(hits.Count!=1)return Hold("身份待核");
        var hit=hits[0];
        var ep=Number(hit.Groups["episode"].Value);
        if(ep is <1 or >99999)return Hold("身份待核");
        var title=clean[..hit.Index].Trim();
        var rest=clean[(hit.Index+hit.Length)..].Trim();
        if(title==""){
            var bracket=Regex.Match(rest,@"^(?:【(?<name>[^【】]+)】|\[(?<name>[^\[\]]+)\])");
            if(!bracket.Success)return Hold("身份待核");
            title=bracket.Groups["name"].Value.Trim();rest=rest[bracket.Length..].Trim();
        }
        static string Unquote(string s)=>s.StartsWith('《')&&s.EndsWith('》')?s[1..^1].Trim():s;
        title=Unquote(title);
        var season=Season.Match(title);
        var label="";
        if(season.Success||hit.Groups["season"].Success){
            if(season.Success&&hit.Groups["season"].Success)return Hold("身份待核");
            var s=Number(season.Success?season.Groups["value"].Value:hit.Groups["season"].Value);
            if(s is <1 or >9999)return Hold("身份待核");
            label=" S"+s;
            if(season.Success)title=Unquote(title[..season.Index].Trim());
            if(Season.IsMatch(title))return Hold("身份待核");
        }
        if(title==""||title.IndexOfAny(Path.GetInvalidFileNameChars())>=0||title.Contains('《')||title.Contains('》'))
            return Hold("身份待核");
        var version=Version(rest);
        if(version==null)return Hold("身份待核");
        var target=$"{title}{label} 第{ep:D2}集{version}{Path.GetExtension(name).ToLowerInvariant()}";
        return new(name,length,target,name==target?"名称一致":"改名预览","",clean!=stem);
    }
    static bool Media(string name)=>Path.GetExtension(name).ToLowerInvariant() is ".mp4" or ".mkv";
    public static Task<List<AssetPreview>> Scan(string folder,CancellationToken token)=>ScanDirectory(folder,null,token);

    public static async Task EnsureUnambiguous(string path,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        if(!Media(path))return;
        // Decide from the basename first. Arbitrary names need no directory access.
        var target=Parse(Path.GetFileName(path),1).Target;
        if(target=="")return;
        var folder=Path.GetDirectoryName(Path.GetFullPath(path))!;
        var rows=await ScanDirectory(folder,target,token).ConfigureAwait(false);
        if(rows.Any(x=>x.Status=="内容冲突"))
            throw new InvalidOperationException("同集同版本存在内容冲突，请先人工核对来源。");
    }
    static async Task<List<AssetPreview>> ScanDirectory(string folder,string? only,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var dir=new DirectoryInfo(folder);
        MediaEngine.RejectLinks(dir.FullName);
        if(!dir.Exists)throw new IOException("目录不存在或为链接");
        var rows=new List<AssetPreview>();
        foreach(var file in dir.EnumerateFiles()){
            token.ThrowIfCancellationRequested();
            if(!Media(file.Name)||file.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
            var row=Parse(file.Name,file.Length);
            if(only==null||string.Equals(row.Target,only,StringComparison.OrdinalIgnoreCase))rows.Add(row);
        }
        // Keep the extension in the key. Different containers are distinct assets.
        foreach(var group in rows.Select((row,i)=>(row,i)).Where(x=>x.row.Target!="").GroupBy(x=>x.row.Target,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1)){
            token.ThrowIfCancellationRequested();
            var sorted=group.OrderBy(x=>x.row.Copy).ThenBy(x=>x.row.Name!=x.row.Target).ThenBy(x=>x.row.Name,StringComparer.Ordinal).ToArray();
            if(sorted.Select(x=>x.row.Size).Distinct().Count()>1){
                foreach(var x in sorted)rows[x.i]=x.row with{Status="内容冲突"};
                continue;
            }
            foreach(var x in sorted){
                var source=Path.Combine(dir.FullName,x.row.Name);
                MediaEngine.RejectLinks(source);
                await using var stream=File.OpenRead(source);
                if(stream.Length!=x.row.Size)throw new IOException("核对期间素材大小发生变化，请重新扫描。");
                var digest=Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false));
                rows[x.i]=x.row with{Digest=digest};
            }
            var conflict=sorted.Select(x=>rows[x.i].Digest).Distinct().Count()!=1;
            foreach(var x in sorted)rows[x.i]=rows[x.i] with{Status=conflict?"内容冲突":x.i==sorted[0].i?"建议保留":"重复副本"};
        }
        return rows.OrderBy(x=>x.Name,StringComparer.Ordinal).ToList();
    }
}
