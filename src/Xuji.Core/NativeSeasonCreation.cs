using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record SeasonCandidate(string Show,int Subject,string Title,string[] Names) {
    public string Label=>$"{Title} · Bangumi {Subject}";
    static string Key(string name)=>Regex.Replace(name.Normalize(NormalizationForm.FormKC),
        @"全\s*\d+\s*[集话話]|【[^】]*字幕】|[周週][一二三四五六日天]\s*更(?:新)?|[^\p{L}\p{Nd}]","").ToLowerInvariant();
    public void CheckDirectory(CreatorDirectory directory){
        if(directory.Seasons.Any(x=>!x.Complete||x.Count!=x.Members.Length))
            throw new InvalidDataException("合集目录不完整，不能创建。");
        var keys=Names.Append(Title).Select(Key).Where(k=>k.Length>0).Distinct().ToArray();
        var aliases=Names.Select(x=>new NativeAlias.Names(x,null)).Where(x=>x.Usable).ToArray();
        if(keys.Length==0||aliases.Length==0)throw new InvalidDataException("无法核实番名。");
        foreach(var x in directory.Seasons){
            var name=Key(x.Title);
            if(keys.Any(k=>name==k||k.Length>=4&&name.Contains(k))||aliases.Any(a=>a.Exact(x.Title)||a.Hint(x.Title)>=.82))
                throw new InvalidDataException($"已存在相近合集《{x.Title}》，请先核对。");
        }
        foreach(var v in directory.Videos){
            var name=Key(v.Title);
            if(keys.Any(k=>name.Contains(k)))throw new InvalidDataException($"已有相关稿件 {v.Bvid}，请先核对。");
        }
    }
}

public sealed partial class Store {
    internal IEnumerable<SeasonCandidate> UnboundSeasons(){
        var entries=BangumiEntries().ToDictionary(e=>e.Id);
        foreach(var row in Shows().Where(s=>s.Season=="")){
            if(BangumiFor(row.Id) is not int id||!entries.TryGetValue(id,out var item)||IsShowRemoved(row.Id)||
               IsReviewBlocked(row.Id))continue;
            string name=Regex.Replace(row.Site.Normalize(NormalizationForm.FormKC),@"全\s*\d+\s*[集话話]|【[^】]*字幕】|周[一二三四五六日天]\s*更新","").Trim();
            var match=Regex.Match(name,"【([^】]+)】");
            if(match.Success)name=match.Groups[1].Value.Trim();
            var title=name+(item.Weekday is >0 and <=7?" 周"+"一二三四五六日"[item.Weekday-1]+"更新":"");
            if(name.Length==0||title.Length>50||title.Any(char.IsControl))continue;
            yield return new(row.Id,id,title,[name,row.Site,row.Local,item.Name,item.Chinese,..AliasNames(row.Aliases),..AliasNames(row.Aliases,"localAliases")]);
        }
    }
    internal void GuardSeason(SeasonCandidate candidate){
        var current=UnboundSeasons().SingleOrDefault(c=>c.Show==candidate.Show);
        if(current==null||candidate.Title!=current.Title||candidate.Subject!=current.Subject||!current.Names.SequenceEqual(candidate.Names))
            throw new InvalidDataException("本机番剧绑定或名称已变化。");
    }
    internal void BindNewSeason(SeasonCandidate candidate,long id,long uid,bool automatic=false)=>Atomic(()=>{
        GuardSeason(candidate);
        if(PendingSeasonResult(uid,candidate) is {} result&&id!=result.Id)
            throw new InvalidDataException($"本机回执为合集 {result.Id}，不绑定其他编号。");
        if(automatic)GuardSeasonPermission(candidate);
        if(id<=0||Shows().Any(x=>x.Season==id.ToString()))throw new InvalidDataException("合集编号已占用，请核对绑定。");
        Exec("UPDATE shows SET season=$0 WHERE id=$1 AND season='' ",id.ToString(),candidate.Show);
        BindSeriesMode(uid,candidate.Show,candidate.Subject,0,id);
        if(MigrationTable("native_season_attempt"))
            Exec("DELETE FROM native_season_attempt WHERE uid=$0 AND subject=$1",uid,candidate.Subject);
        if(MigrationTable("native_season_result"))
            Exec("DELETE FROM native_season_result WHERE uid=$0 AND subject=$1 AND season=$2",uid,candidate.Subject,id);
        Event("SEASON_BOUND",$"{uid} · {id} · {candidate.Show} · Bangumi {candidate.Subject}");
        return true;
    });
}

public sealed partial class NativeCreator {
    public async Task<string> UploadCoverAsync(byte[] jpeg,CancellationToken ct){
        if(jpeg.Length>5*1024*1024||jpeg is not [0xff,0xd8,0xff,..,0xff,0xd9])
            throw new InvalidDataException("封面不是有效的 JPEG 或超过 5 MB。");
        var form=jar.GetCookies(new Uri(Member))["bili_jct"]?.Value;
        if(Account==null||string.IsNullOrEmpty(form))throw new InvalidDataException("当前登录未取得上传授权。");
        var content=new FormUrlEncodedContent(new Dictionary<string,string>{
            ["cover"]="data:image/jpeg;base64,"+Convert.ToBase64String(jpeg),["csrf"]=form
        });
        var reply=Data(await Send(site,new(HttpMethod.Post,Member+"/x/vu/web/cover/up?csrf="+Escape(form)){Content=content},ct));
        var url=S(reply,"url");
        if(url.StartsWith("//"))url="https:"+url;
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||uri.Scheme is not ("https" or "http")||
           !uri.IsDefaultPort||uri.UserInfo!=""||!(uri.IdnHost.EndsWith(".hdslb.com",StringComparison.OrdinalIgnoreCase)||
           uri.IdnHost.EndsWith(".biliimg.com",StringComparison.OrdinalIgnoreCase))||uri.AbsolutePath=="/")
            throw new InvalidDataException("平台返回的封面地址异常。");
        return url;
    }

    internal async Task<long> CreateSeasonAsync(string database,long uid,SeasonCandidate candidate,byte[] jpeg,CancellationToken ct,string? previewSummary=null,Action? guard=null){
        guard?.Invoke();
        if(Account?.Uid!=uid)throw new InvalidDataException("当前账号已变化。");
        var directory=await Sync(null,ct);
        guard?.Invoke();
        candidate.CheckDirectory(directory);
        using var db=new Store(database);
        return await CreateCheckedSeason(db,uid,candidate,jpeg,directory,null,ct,previewSummary,guard);
    }
    async Task<long> CreateCheckedSeason(Store db,long uid,SeasonCandidate candidate,byte[] jpeg,
        CreatorDirectory directory,Action? beforeWrite,CancellationToken ct,string? previewSummary=null,Action? manualGuard=null){
        void Check(){beforeWrite?.Invoke();manualGuard?.Invoke();}
        Check();
        db.GuardSeason(candidate);
        db.CheckSeasonAttempt(uid,candidate);
        var summary=BangumiSynopsis.RequiredSeason(previewSummary??await SeasonSummaryAsync(candidate.Subject,ct));
        ct.ThrowIfCancellationRequested();
        Check();
        db.GuardSeason(candidate);
        if(Account?.Uid!=uid||Directory!=directory)throw new InvalidDataException("账号目录已变化。");
        var cover=await UploadCoverAsync(jpeg,ct);
        await Identity(ct);
        Check();
        db.GuardSeason(candidate);
        ct.ThrowIfCancellationRequested();
        if(Account?.Uid!=uid||Directory!=directory)throw new InvalidDataException("账号目录已变化。");
        db.ReserveSeason(uid,candidate,beforeWrite!=null);
        var result=await Post("/x2/creative/web/season/add",_=>SeasonBody(candidate.Title,summary,cover),ct);
        if(!long.TryParse(result.ToString(),out var id)||id<=0||directory.Seasons.Any(x=>x.Id==id))
            throw new InvalidDataException("创建回执未返回新的合集编号。");
        var saved=new SeasonResult(id,candidate.Title,summary,CoverLeaf(cover));
        db.RecordSeasonResult(uid,candidate,saved);
        await ConfirmCreatedAsync(saved,()=>{
            Check();
            if(Account?.Uid!=uid||Directory!=directory)throw new InvalidDataException("账号目录已变化。");
            db.GuardSeason(candidate);
        },ct);
        if(beforeWrite!=null){
            var created=await ReadMembers(id,ct);
            if(created.Title!=candidate.Title||created.OnlySection==null||created.Members is not [])
                throw new InvalidDataException($"新建合集 {id} 未核实唯一空小节，停止自动绑定。");
            Check();
        }
        Check();
        db.BindNewSeason(candidate,id,uid,beforeWrite!=null);
        return id;
    }
}
