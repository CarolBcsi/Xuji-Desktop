using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Xuji.Core;

// Anonymous RSS catalogue evidence only. Never retain or resolve enclosure,
// link, guid, description, magnet or tracker values.
internal static class AnimekoFeeds {
    const int MaxBytes=2*1024*1024,MaxItems=2048;
    static Regex Rule(string text)=>new(text,RegexOptions.CultureInvariant|RegexOptions.IgnoreCase|
        RegexOptions.NonBacktracking,TimeSpan.FromMilliseconds(120));
    static readonly Regex Excluded=Rule(
        @"合集|全集|全[\s0-9一二三四五六七八九十]+[话話集]|批量|合辑|合輯|总集篇|總集篇|预告|預告|特典|先行|先導|先导|花絮|番外|剧场版|劇場版|特别篇|特別篇|特別編|特别编|修正包|总篇集|總篇集|"+
        @"(?:^|[^A-Z])(?:BATCH|COMPLETE|COLLECTION|PACK|SPECIALS?|EXTRAS?|RECAP|BONUS|OVA|OAD|SP|CM|PV|OP|ED|NCOP|NCED|PREVIEW|TRAILER|MOVIE)(?:[^A-Z]|$)");
    static readonly Regex Range=Rule(
        @"[0-9](?:v[0-9]+)?\s*(?:[集话話\]】)]\s*)?(?:[-–—~至到+&、,]|\bTO\b)\s*(?:[\[【(]\s*)?(?:第|S[0-9]+E|EP?)?\s*[0-9]");
    static readonly Regex Episode=Rule(
        @"(?:^|[\s._\[【(])S(?<season>[0-9]{1,3})[ ._-]*E(?<n>[0-9]{1,5})(?:v[0-9]+)?"+
        @"|第\s*(?<n>[0-9]{1,5})\s*[话話集]"+
        @"|(?:^|[\s._\[【(])(?:EP(?:ISODE)?\.?|E|#|[-–—])\s*(?<n>[0-9]{1,5})(?:v[0-9]+)?"+
        @"|[\[【(]\s*(?<n>[0-9]{1,4})(?:v[0-9]+)?\s*(?:END|FIN|完(?:结|結)?)?\s*[\]】)]");
    static readonly Regex Ending=Rule(@"\A(?:$|[\s_\[【\]】()（）]|END\b|完(?:结|結)?|\.(?:mkv|mp4|webm)\z)");
    static readonly Regex Season=Rule(@"(?:^|[^A-Z0-9])(?:S|Season\s*)([0-9]{1,3})(?:$|E|[^0-9])");
    static readonly Regex OrdinalSeason=Rule(@"(?:^|[^A-Z0-9])([0-9]{1,3})(?:ST|ND|RD|TH)\s+SEASON\b");
    static readonly Regex WordSeason=Rule(@"(?:^|[^A-Z0-9])(?:FIRST|SECOND|THIRD|FOURTH)\s+SEASON\b");
    static readonly Regex Separators=Rule(@"\s*(?:[|/]|[\]】]\s*[\[【])\s*");
    static readonly Regex GroupTag=Rule(@"字幕|製作|制作|小组|小組|新番|合成|(?:SUBS?|GROUP|RAWS?|TEAM)$");
    static readonly Regex Romanized=Rule(@"\A[A-Z]{2,32}(?:[ '\-][A-Z]{1,32}){1,12}\z");
    static readonly Regex ChineseSeason=Rule(@"第\s*[0-9零一二三四五六七八九十两]{1,4}\s*[季期]");
    static readonly Regex LeadTag=Rule(@"\A(?:\[([^\[\]]+)\]|【([^【】]+)】)\s*");
    sealed record Candidate(int Number,bool Explicit,string Publisher,string ParallelName);

    sealed class Names {
        readonly SourceMatching.Parts[] aliases;
        readonly int season,year,part;
        readonly bool needsYear;
        readonly List<Candidate> candidates=[];
        bool mixed;
        static int Expected(IEnumerable<int> values){
            var known=values.Where(n=>n>0).Distinct().Take(2).ToArray();
            return known.Length switch{0=>0,1=>known[0],_=>-1};
        }
        internal Names(string[] names,int requestedSeason,int requestedYear){
            if(names==null||names.Length>128||requestedSeason is <0 or >999||requestedYear is <0 or >9999)throw Invalid();
            aliases=names.Where(x=>!string.IsNullOrWhiteSpace(x)&&x.Length<=512&&!x.Any(char.IsControl))
                .Select(SourceMatching.Parse).Where(x=>!x.Invalid&&x.Key.Length>0).Distinct().ToArray();
            season=Expected(aliases.Select(x=>x.Season).Append(requestedSeason));
            year=Expected(aliases.Select(x=>x.Year).Append(requestedYear));
            needsYear=aliases.Any(x=>x.Year>0);
            part=Expected(aliases.Select(x=>x.Part));
        }
        static string TrimTitle(string raw){
            raw=raw.Replace('_',' ').Trim(' ','-','–','—','[',']','【','】');
            return raw.Length>=2&&raw[0]=='('&&raw[^1]==')'?raw[1..^1].Trim():raw;
        }
        bool Exact(string raw,int marker){
            raw=TrimTitle(raw);
            if(raw.Length is 0 or >512)return false;
            var title=SourceMatching.Parse(raw);
            if(title.Invalid||title.Key.Length==0||title.Part!=part||(needsYear||title.Year!=0)&&title.Year!=year||
               marker>0&&title.Season>0&&title.Season!=marker)return false;
            int actual=marker>0?marker:title.Season;
            if(season<=1?actual>1:actual!=season)return false;
            return aliases.Any(x=>x.Key==title.Key);
        }
        bool MatchPrefix(string prefix,int marker,DateTimeOffset? date,out string group,out string parallel,out bool marked){
            group=parallel="";
            marked=marker>0;
            for(int i=0;i<8&&LeadTag.Match(prefix) is {Success:true} tag&&tag.Length<prefix.Length;i++){
                string token=tag.Groups[1].Value+tag.Groups[2].Value;
                string rest=prefix[tag.Length..].Trim();
                if(Exact(token,marker)||rest.Length==0||!GroupTag.IsMatch(token)&&(i>0||rest[0] is '[' or '【'))break;
                if(i==0)group=SourceMatching.Normalize(token);
                prefix=rest;
            }
            if(prefix.Length==0)return false;
            if(Exact(prefix,marker)){
                marked|=SourceMatching.Parse(TrimTitle(prefix)).Season>0;
                return true;
            }
            var pair=Separators.Split(prefix);
            if(pair.Length==1&&prefix.Count(c=>c=='_')==1)pair=prefix.Split('_');
            if(pair.Length is <2 or >3)return false;
            if(pair.All(x=>Exact(x,marker))){
                marked|=pair.Any(x=>SourceMatching.Parse(TrimTitle(x)).Season>0);
                return true;
            }
            // Some feeds add a transliteration not in the two Bangumi names.
            // Never accept it on its own. Require an exact primary name, a
            // dated release, and independent agreement for this very episode.
            if(pair.Length!=2||!Exact(pair[0],marker)||group==""||date==null||year==0||
               date.Value.Year<year||date.Value.Year>year+1||aliases.Any(x=>x.Key.All(char.IsAsciiLetter))||
               SourceMatching.Normalize(TrimTitle(pair[0])).Length<4)return false;
            string other=TrimTitle(pair[1]);
            if(!Romanized.IsMatch(other)||other.Any(c=>!char.IsAscii(c)))return false;
            marked|=SourceMatching.Parse(TrimTitle(pair[0])).Season>0;
            parallel=SourceMatching.Normalize(other);
            return true;
        }
        internal void Add(string raw,DateTimeOffset? date){
            if(raw.Length is 0 or >1024||aliases.Length==0||season<0||year<0||part<0||
                raw.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==UnicodeCategory.Format)||
                date!=null&&date.Value.Year<year)return;
            string title=raw.Normalize(NormalizationForm.FormKC).Trim();
            if(title.Contains("://",StringComparison.Ordinal)||title.Contains("magnet:",StringComparison.OrdinalIgnoreCase))return;
            void Conflict(){
                string key=SourceMatching.Normalize(title[..Math.Min(512,title.Length)].Replace('_',' '));
                if(aliases.Any(a=>key.Contains(a.Key,StringComparison.Ordinal)))mixed=true;
            }
            foreach(Match value in Season.Matches(title).Concat(OrdinalSeason.Matches(title))){
                if(!int.TryParse(value.Groups[1].Value,out var s)||s!=Math.Max(1,season)){Conflict();return;}
            }
            foreach(Match value in ChineseSeason.Matches(title).Concat(WordSeason.Matches(title))){
                var parsed=SourceMatching.Parse("作品 "+value.Value.TrimStart(' ','[','(','/','【','-','_'));
                if(parsed.Invalid||parsed.Season!=Math.Max(1,season)){Conflict();return;}
            }
            if(Excluded.IsMatch(title))return;
            Candidate? accepted=null;
            foreach(Match match in Episode.Matches(title)){
                if(!int.TryParse(match.Groups["n"].Value,out var n)||n<1||n is 480 or 720 or 1080 or 2160 or 4320||
                    n is >=1900 and <=2100||!Ending.IsMatch(title[(match.Index+match.Length)..]))continue;
                if(accepted!=null)return;
                int marker=match.Groups["season"].Success?int.Parse(match.Groups["season"].Value,CultureInfo.InvariantCulture):0;
                var prefix=title[..match.Index].Trim(' ','_','-','–','—');
                if(MatchPrefix(prefix,marker,date,out string group,out string parallel,out bool explicitSeason)){
                    if(Range.IsMatch(title[match.Index..]))return;
                    accepted=new(n,explicitSeason,group,parallel);
                }
            }
            if(accepted!=null)candidates.Add(accepted);
        }
        internal int[] Results(){
            // An unqualified title such as "Series - 38" cannot be attributed
            // to season 1 if the same page also carries its explicit sequels.
            var valid=candidates.Where(c=>!mixed||c.Explicit);
            return valid.GroupBy(c=>c.Number).Where(items=>items.Any(c=>c.ParallelName=="")||
                items.GroupBy(c=>c.ParallelName).Count(g=>g.Select(c=>c.Publisher).Distinct().Take(2).Count()==2)==1)
                .Select(g=>g.Key).Order().ToArray();
        }
    }
    static InvalidDataException Invalid()=>new("Animeko RSS 的内容、大小或结构无效。");
    static string Text(XmlReader reader){
        // Do not allow an embedded element to supply an item title.
        using var subtree=reader.ReadSubtree();
        var text=new StringBuilder();
        while(subtree.Read()){
            if(subtree.Depth==0)continue;
            if(subtree.NodeType==XmlNodeType.Element)return "";
            if(subtree.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace){
                if(text.Length+subtree.Value.Length>1024)return "";
                text.Append(subtree.Value);
            }
        }
        return text.ToString().Trim();
    }
    static void ReadItem(XmlReader reader,Names aliases,DateTimeOffset now){
        using var subtree=reader.ReadSubtree();
        string? title=null,date=null;
        while(subtree.Read()){
            if(subtree.Depth>32)throw Invalid();
            if(subtree.Depth!=1||subtree.NodeType!=XmlNodeType.Element||subtree.NamespaceURI!="")continue;
            if(subtree.LocalName=="title"){
                if(title!=null)return;
                title=Text(subtree);
            }else if(subtree.LocalName=="pubDate"){
                if(date!=null)return;
                date=Text(subtree);
            }
        }
        DateTimeOffset stamp=default;
        if(title==null||date!=null&&(!DateTimeOffset.TryParse(date,CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,out stamp)||stamp>now))return;
        aliases.Add(title,date==null?null:stamp);
    }
    internal static int[] Parse(string xml,string[] aliases,int requestedSeason=0,int requestedYear=0){
        if(string.IsNullOrWhiteSpace(xml)||xml.Length>MaxBytes||Encoding.UTF8.GetByteCount(xml)>MaxBytes)throw Invalid();
        try{
            var names=new Names(aliases,requestedSeason,requestedYear);
            using var reader=XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF')),new XmlReaderSettings{
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,IgnoreComments=true,IgnoreProcessingInstructions=true,
                MaxCharactersInDocument=MaxBytes,MaxCharactersFromEntities=1024
            });
            var now=DateTimeOffset.UtcNow;
            int channels=0,items=0;
            while(reader.Read()){
                if(reader.Depth>32)throw Invalid();
                if(reader.NodeType!=XmlNodeType.Element)continue;
                if(reader.Depth==0&&(reader.Name!="rss"||reader.NamespaceURI!=""))throw Invalid();
                if(reader.Depth!=1||reader.Name!="channel"||reader.NamespaceURI!="")continue;
                if(++channels!=1)throw Invalid();
                using var channel=reader.ReadSubtree();
                while(channel.Read()){
                    if(channel.Depth>32)throw Invalid();
                    if(channel.NodeType!=XmlNodeType.Element||channel.Depth!=1||channel.Name!="item"||channel.NamespaceURI!="")continue;
                    if(++items>MaxItems)throw Invalid();
                    ReadItem(channel,names,now);
                }
            }
            if(channels!=1)throw Invalid();
            return names.Results();
        }catch(Exception ex)when(ex is XmlException or RegexMatchTimeoutException or ArgumentException){
            throw Invalid();
        }
    }
}
