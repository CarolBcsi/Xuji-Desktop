using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Xuji.Core;

// Only public, already released assets in an owner-maintained export.
// No directory listings, server file URLs, headers or credentials.
public sealed record ReleasedEpisode(int Episode,string Path,long Bytes);
public sealed record OwnerChannel(string Work,int Season,string Title,ReleasedEpisode[] Released){
    public const string Template="https://www.fsdm03.com/xuji/{id}.xml";
    public static string Export(IEnumerable<FsdmFeedTarget> selected){
        var channels=selected.Select(t=>{
            _=Store.FsdmChannelAddress(t,Template);
            if(t.Hit.Link!="https://www.fsdm03.com/voddetail/"+t.Hit.Show+".html"||
               t.Hit.Source!="FSDM"||t.Hit.Verdict!="精确")throw new InvalidDataException("需要精确的原站编号。");
            return new OwnerChannel(t.Hit.Show,t.Hit.Season,t.Hit.Title,[]);
        }).ToArray();
        Validate(channels);
        return JsonSerializer.Serialize(channels,new JsonSerializerOptions{WriteIndented=true,
            Encoder=System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)});
    }
    public static void Validate(OwnerChannel[] rows){
        if(rows.Length is <1 or >120||rows.Any(x=>x==null||x.Work==null||!Regex.IsMatch(x.Work,@"\A[a-zA-Z0-9]{1,64}\z")||
           x.Season is <1 or >9999||string.IsNullOrWhiteSpace(x.Title)||x.Title.Length>200||x.Title.Any(char.IsControl)||
           x.Released==null||x.Released.Length>1200)||rows.DistinctBy(x=>x.Work).Count()!=rows.Length)
            throw new InvalidDataException("站点目录的编号、季号或标题异常。");
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var row in rows){
            var eps=new HashSet<int>();
            foreach(var item in row.Released){
                if(item==null||item.Episode is <1 or >99999||!eps.Add(item.Episode)||item.Bytes<=0||
                   string.IsNullOrEmpty(item.Path)||item.Path.Length>1400||
                   !Regex.IsMatch(item.Path,@"\A/(?:[A-Za-z0-9_~-][A-Za-z0-9._~-]*/)*[A-Za-z0-9_~-][A-Za-z0-9._~-]*\.mp4\z",RegexOptions.NonBacktracking)||
                   !paths.Add(item.Path))throw new InvalidDataException("简中正片分集、路径或大小不正确。");
            }
        }
    }
    public string Rss(){
        Validate([this]);
        if(Released.Length==0)throw new InvalidDataException("站点尚未提供本季已发布简中正片。");
        XNamespace itunes="http://www.itunes.com/dtds/podcast-1.0.dtd";
        var xml=new XElement("rss",new XAttribute("version","2.0"),new XAttribute(XNamespace.Xmlns+"itunes",itunes),
            new XElement("channel",new XElement("title",Title),
                new XElement("link","https://www.fsdm03.com/voddetail/"+Work+".html"),
                new XElement("description",Title+" · 简中正片"),
                Released.OrderBy(x=>x.Episode).Select(x=>new XElement("item",
                    new XElement("title",$"第{x.Episode}集【简中字幕】"),
                    new XElement(itunes+"episode",x.Episode),new XElement(itunes+"season",Season),
                    new XElement("enclosure",new XAttribute("url","https://www.fsdm03.com"+x.Path),
                        new XAttribute("length",x.Bytes),new XAttribute("type","video/mp4")))))).ToString();
        var parsed=FeedMonitor.Parse("FSDM",Work,Season,xml,true);
        if(parsed.Status!="ok"||parsed.Entries.Length!=Released.Length||SourceMatching.Normalize(parsed.Title)!=SourceMatching.Normalize(Title))
            throw new InvalidDataException("频道未能通过桌面端回读。");
        return xml;
    }
}
