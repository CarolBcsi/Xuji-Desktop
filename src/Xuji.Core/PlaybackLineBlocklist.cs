using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record PlaybackLineRule(string Source,string Line,string Reason);

// Line names belong to a provider. On MX the same label has a different sid on each work.
public static class PlaybackLineBlocklist {
    internal const string Rejected="播放线路在黑名单中，已跳过。可在「来源与分集」编辑线路黑名单。";
    internal static readonly string MxId=Store.FlowId("MX动漫");
    static readonly string GiriId=Store.FlowId("girigiri愛動漫"),FanId=Store.FlowId("Fantuan"),AgeId=Store.FlowId("AGE动漫"),BusId=Store.FlowId("动漫巴士"),
        RepublicId=Store.FlowId("动漫共和国(应该只是个蹭热度的网站)"),RiceStarId=Store.FlowId("大米星球");
    static readonly PlaybackLineRule[] Initial=[
        new(MxId,"高清","小狸猫与小狐狸片尾、佐藤第 1 话片中出现博彩广告"),
        new(MxId,"非凡","佐藤第 1 话 06:07 片段与已核实的博彩广告逐帧一致"),
        new(FanId,"线路二","佐藤第 1 话 08:28 和片尾出现博彩广告"),
        new(AgeId,"非凡","佐藤第 1 话 06:07 出现博彩广告"),
        new(BusId,"线路1","佐藤第 1 话 05:08 出现博彩广告"),
        new(RepublicId,"备用线","佐藤第 1 话 06:07 出现博彩广告"),
        new(RiceStarId,"极速蓝光-s","佐藤第 1 话时长正常，画面出现博彩叠字广告")];
    static readonly object Sync=new();
    sealed record Site(string Source,string[] Hosts,string Prefix,string Play,string Detail);
    static readonly Site[] Sites=[
        new(RiceStarId,["www.dmxq30.com","dmxq30.com"],"/vodplay/",
            @"/vodplay/(\d+)-(\d+)-(\d+)\.html",@"/voddetail/(\d+)\.html"),
        new(MxId,["www.880nnn.com","880nnn.com","www.dcc3.com","dcc3.com"],"/play/",
            @"/+play/+(\d+)-(\d+)-(\d+)(?:/|\.html?)?",@"/detail/(\d+)/?"),
        new(FanId,["acgfta.com","www.acgfta.com"],"/anime/",
            @"/anime/(\d+)/play/(\d+)/(\d+)/?",@"/anime/(\d+)/?"),
        new(AgeId,["www.agedm.io","agedm.io"],"/play/",
            @"/play/(\d+)/(\d+)/(\d+)/?",@"/(?:voddetail|detail)/(\d+)(?:/|\.html)?"),
        new(BusId,["dmbus.cc","www.dmbus.cc"],"/p/",@"/p/(\d+)-(\d+)-(\d+)\.html",@"/v/(\d+)\.html"),
        new(RepublicId,["dmghg1.com","www.dmghg1.com"],"/index.php/vod/play/",
            @"/index\.php/vod/play/id/(\d+)/sid/(\d+)/nid/(\d+)\.html",@"/index\.php/vod/detail/id/(\d+)\.html")];
    static readonly ConcurrentDictionary<(string Source,int Work,int Id),string> Known=new(){
        [(MxId,20340,3)]="高清",[(MxId,20380,1)]="高清",[(MxId,20513,2)]="高清",
        [(MxId,20380,3)]="非凡",[(MxId,20340,1)]="非凡",
        [(FanId,12915,2)]="线路二",[(AgeId,20260287,2)]="非凡",
        [(BusId,6313,1)]="线路1",[(RepublicId,135979,2)]="备用线"
    };
    static string? cachePath;
    static (long Size,long Stamp) key;
    static PlaybackLineRule[] cache=[];
    static string FileName=>Path.Combine(RuntimePaths.Data,"playback-blocklist.json");
    internal static bool IsMx(string source)=>source==MxId||source=="MX动漫";
    internal static bool SameLine(string source,string a,string b)=>LineKey(source,a)==LineKey(source,b);
    static string Key(string value)=>Regex.Replace(value.Normalize(NormalizationForm.FormKC),@"[\p{Z}\p{Cf}\s]","").ToUpperInvariant();
    static string LineKey(string source,string line){
        var text=Key(line);
        if(source==GiriId||source=="AK-girigiri-ai-dongman"){
            if(text is "简中" or "簡中")return "CHS";
            if(text=="繁中")return "CHT";
        }
        if(IsMx(source)&&MxHighDefinition.IsMatch(text))return "高清";
        if((IsMx(source)||source==AgeId)&&Regex.IsMatch(text,@"\A非凡(?:线路|線路|播放|播放线路|播放線路|源|版)?(?:\d+|\(\d+[集话話]?\))?(?:简中|簡中|繁中|简繁|簡繁)?\z",RegexOptions.NonBacktracking))return "非凡";
        if(source==FanId&&text is "线路二" or "線路二" or "线路2" or "線路2")return "线路二";
        if(source==BusId&&text is "线路一" or "線路一" or "线路1" or "線路1")return "线路1";
        if(source==RepublicId&&text=="備用線")return "备用线";
        return text;
    }
    static readonly Regex MxHighDefinition=new(@"\A高清(?:线路|線路|播放|播放线路|播放線路|源|版)?(?:\d+|\(\d+[集话話]?\))?\z",RegexOptions.NonBacktracking);
    // Match the general MX rule against labelled variants without changing the
    // identity of a user's existing, more specific rule in the editor or file.
    static bool Applies(PlaybackLineRule[] rules,string source,string line){
        string value=LineKey(source,line);
        if(rules.Any(x=>x.Source==source&&LineKey(source,x.Line)==value))return true;
        return IsMx(source)&&value.Length>2&&value[^2..] is "简中" or "簡中" or "繁中" or "简繁" or "簡繁"&&
            MxHighDefinition.IsMatch(value[..^2])&&rules.Any(x=>x.Source==source&&LineKey(source,x.Line)=="高清");
    }
    static PlaybackLineRule[] Validate(PlaybackLineRule[]? rules){
        if(rules==null||rules.Length>1024)throw new InvalidDataException("线路黑名单为空文件或超出 1024 条。");
        var keys=new HashSet<(string,string)>();
        foreach(var rule in rules){
            if(rule==null||rule.Source==null||!Regex.IsMatch(rule.Source,@"\A[A-Za-z0-9_-]{1,64}\z")||
               string.IsNullOrWhiteSpace(rule.Line)||rule.Line.Length>64||rule.Line.Any(char.IsControl)||
               rule.Reason==null||rule.Reason.Length>120||rule.Reason.Any(char.IsControl)||
               LineKey(rule.Source,rule.Line).Length==0||!keys.Add((rule.Source,LineKey(rule.Source,rule.Line))))
                throw new InvalidDataException("线路名须为 1–64 字且同来源不可重复，原因最多 120 字。");
        }
        return rules;
    }
    static PlaybackLineRule[] Current(){
        lock(Sync){
            string file=FileName;
            var info=new FileInfo(file);
            if(!info.Exists)return Initial;
            if(info.Length is 0 or >1048576)throw new InvalidDataException("线路黑名单文件大小异常，暂停选线。");
            var stamp=(info.Length,info.LastWriteTimeUtc.Ticks);
            if(cachePath==file&&key==stamp)return cache;
            MediaEngine.RejectLinks(file);
            try{
                var rules=Validate(JsonSerializer.Deserialize<PlaybackLineRule[]>(File.ReadAllBytes(file)));
                cachePath=file;key=stamp;cache=rules;
                return rules;
            }catch(JsonException ex){throw new InvalidDataException("线路黑名单损坏，暂停选线，未覆盖原件。",ex);}
        }
    }
    public static PlaybackLineRule[] Read()=>[..Current()];
    public static PlaybackLineRule[] Defaults()=>[..Initial];
    public static string Notice=>"线路黑名单　"+Read().Length+" 条生效，自动选线和手动下载均排除";
    public static void Save(PlaybackLineRule[] expected,PlaybackLineRule[] rules){
        var next=Validate([..rules]);
        Update(current=>{
            if(!current.SequenceEqual(expected))throw new InvalidOperationException("黑名单已被另一窗口修改，请重新打开。");
            using var db=new Store(RuntimePaths.Database);
            if(db.Control().Intent!="stopped")throw new InvalidOperationException("请先停止队列再更改线路黑名单。");
            var known=db.SourceProviders().Select(x=>x.Id).ToHashSet();
            if(next.Any(x=>!known.Contains(x.Source)&&!expected.Contains(x)&&!Initial.Contains(x)))
                throw new InvalidDataException("来源不可用，请刷新目录。");
            return next;
        });
    }

    // Merge against the current file while holding the same interprocess lock as the
    // manual editor. A scan cannot silently discard edits made in another window.
    internal static bool BlockDetected(string source,string line,ProgrammeAdReport report){
        if(report.ConfirmedHit is not {} hit||string.IsNullOrWhiteSpace(line))return false;
        var reason=$"画面检测到广告 · {(int)hit.Seconds/60:D2}:{(int)hit.Seconds%60:D2} · 见线路检测记录";
        return Update(current=>Applies(current,source,line)
            ?null:Validate([..current,new(source,line,reason)]));
    }

    static FileStream Acquire(string latch){
        for(int tries=0;;tries++){
            try{return File.Open(latch,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException e)when((e.HResult&65535) is 32 or 33 && tries<20){Thread.Sleep(25);}
        }
    }
    static bool Update(Func<PlaybackLineRule[],PlaybackLineRule[]?> change){
        lock(Sync){
            var file=FileName;
            MediaEngine.RejectLinks(file);
            Directory.CreateDirectory(RuntimePaths.Data);
            string latch=file+".lock";
            MediaEngine.RejectLinks(latch);
            using var lease=Acquire(latch);
            cachePath=null;
            var next=change(Current());
            if(next==null)return false;
            string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    JsonSerializer.Serialize(output,next);
                    output.Flush(true);
                }
                File.Move(tmp,file,true);
                cachePath=null;
                return true;
            }finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
    }
    internal static bool Listed(string source,string line){
        if(string.IsNullOrWhiteSpace(line))return false;
        if(source=="MX动漫")source=MxId;
        if(source=="大米星球")source=RiceStarId;
        var rules=Current();
        if(!rules.Any(x=>x.Source==source))return false;
        return Applies(rules,source,line);
    }
    const RegexOptions Options=RegexOptions.CultureInvariant|RegexOptions.IgnoreCase|RegexOptions.NonBacktracking;
    static Site? Website(Uri? uri){
        if(uri is not {IsAbsoluteUri:true,Scheme:"https" or "http"})return null;
        var host=uri.IdnHost.TrimEnd('.');
        return Sites.FirstOrDefault(site=>site.Hosts.Contains(host,StringComparer.OrdinalIgnoreCase));
    }
    static (string Source,int Work,int Id,int Episode)? PageKey(Uri? page){
        if(Website(page) is not {} site)return null;
        var match=Regex.Match(Uri.UnescapeDataString(page!.AbsolutePath),@"\A"+site.Play+@"\z",Options);
        return match.Success&&int.TryParse(match.Groups[1].Value,out int work)&&int.TryParse(match.Groups[2].Value,out int id)&&
            int.TryParse(match.Groups[3].Value,out int episode)?(site.Source,work,id,episode):null;
    }
    internal static bool FilterGroup(SourceCandidate hit,string name,IEnumerable<string?> links){
        bool blocked=Listed(hit.Source,name);
        if(!Uri.TryCreate(hit.Link,UriKind.Absolute,out var detail)||Website(detail) is not {} site||site.Source!=hit.Source)
            return blocked;
        var selected=Regex.Match(detail.AbsolutePath,@"\A"+site.Detail+@"\z",Options);
        if(!selected.Success||!int.TryParse(selected.Groups[1].Value,out int work))return blocked;
        foreach(string? href in links){
            if(string.IsNullOrWhiteSpace(href)||!Uri.TryCreate(detail,href,out var page)||
                PageKey(page) is not {} position||position.Source!=site.Source||position.Work!=work)continue;
            var key=(site.Source,work,position.Id);
            if(Known.TryGetValue(key,out var old)&&Listed(hit.Source,old))return true;
            Known[key]=name;
        }
        return blocked;
    }
    public static bool Listed(Uri? page)=>PageKey(page) is {} key&&
        Known.TryGetValue((key.Source,key.Work,key.Id),out var label)&&Listed(key.Source,label);
    public static bool NavigationAllowed(Uri? original,Uri target){
        if(Listed(original)||Listed(target))return false;
        if(PageKey(original) is not {} expected||Website(target) is not {} site||site.Source!=expected.Source)return true;
        var path=Uri.UnescapeDataString(target.AbsolutePath);
        if(!("/"+path.TrimStart('/')).StartsWith(site.Prefix,StringComparison.OrdinalIgnoreCase))return true;
        if(site.Source==FanId&&!path.Contains("/play/",StringComparison.OrdinalIgnoreCase))return true;
        return PageKey(target)==expected;
    }
    internal static void CheckCapture(Uri requested,PlayMedia media){
        if(Listed(requested)||Listed(media.Page)||Listed(media.Url))throw new InvalidDataException(Rejected);
        if(media.Page is {} page&&!NavigationAllowed(requested,page))
            throw new InvalidDataException("播放页面切换了作品、线路或集号，已停止接收。");
    }
    internal static bool ListedLink(string source,string? href){
        var site=Sites.FirstOrDefault(s=>s.Source==source);
        return site!=null&&!string.IsNullOrWhiteSpace(href)&&Uri.TryCreate(new Uri("https://"+site.Hosts[0]+"/"),href,out var url)&&Listed(url);
    }
    internal static void Check(string source,string line){
        if(Listed(source,line))throw new InvalidDataException(Rejected);
    }
    public static void Check(Uri? page){
        if(Listed(page))throw new InvalidDataException(Rejected);
    }
    internal static EpisodePack Filter(EpisodePack pack){
        var allowed=pack.Lines.Where(line=>!Listed(pack.Source,line.Name)).ToArray();
        if(allowed.Length==0)throw new InvalidDataException(Rejected);
        return allowed.Length==pack.Lines.Length?pack:pack with{Lines=allowed};
    }
}
