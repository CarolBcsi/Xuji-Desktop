using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// A read-only preflight. The queue has no authoritative AID/BVID for a new
// submission. A title can raise a warning, never prove an episode's identity.
public sealed record CreatorDirectoryPlan(string Action,string Message,string Collection,string Title){
    static readonly Regex Noise=new(@"全\s*[0-9]+\s*[集话話]|【[^】]*字幕\s*】|周[一二三四五六日天]\s*更新",RegexOptions.NonBacktracking);
    static readonly Regex Episode=NativeOrder.Labels;
    static readonly Regex Subtitle=new(@"【\s*(简中字幕|中文字幕|繁中字幕)\s*】",RegexOptions.NonBacktracking);

    // Match season_registry.matchKey without losing the season number or arc.
    static string Key(string title){
        var text=Noise.Replace(title.Normalize(NormalizationForm.FormKC),"");
        return string.Concat(text.Where(c=>!char.IsWhiteSpace(c)&&!"【】[]()《》『』「」·・.,、:-—_!?~".Contains(c))).ToLowerInvariant();
    }
    static string State(int state)=>state switch{
        0=>"公开",-30 or -1=>"审核中",-60=>"转码中",-6=>"处理中",-2=>"退回",-4=>"锁定",
        -50=>"仅自见",_=>$"状态 {state}"
    };

    public static CreatorDirectoryPlan Evaluate(CreatorDirectory data,CreatorQueueItem item,int weekday=0,string[]? aliases=null){
        static CreatorDirectoryPlan Hold(string reason)=>new("需复核",reason,"","");
        var now=DateTimeOffset.UtcNow;
        if(data==null||data.Pages<1||data.Captured>now||now-data.Captured>TimeSpan.FromMinutes(40)||
           data.Videos==null||data.Seasons==null)
            return Hold("目录缺页或超过 40 分钟，请重新同步。");
        if(item==null||string.IsNullOrWhiteSpace(item.Show)||string.IsNullOrWhiteSpace(item.Title)||
           item.Episode is <1 or >99999||weekday is <0 or >7||item.Collection==null||
           item.Collection!=""&&!ArchiveCapture.Id(item.Collection))return Hold("番名、集号、更新日或原合集编号异常。");
        if(!item.Enabled||item.HasReceipt||item.Review||item.Replacement||item.Upload!="pending"||
           item.Render!="done"||item.Throttled||item.RetryAt>now||string.IsNullOrWhiteSpace(item.File))
            return Hold("请核对三开、成片、限流、补档及既有回执；不发起重投。");
        var key=Key(item.Show);
        var normalized=item.Title.Normalize(NormalizationForm.FormKC);
        var requested=Key(normalized);
        var labels=Episode.Matches(normalized);
        if(key==""||labels.Count!=1||!NativeOrder.TryNumber(labels[0],out var n)||n!=item.Episode)
            return Hold("队列标题缺少唯一对应集号，请核实。");
        var videos=new Dictionary<long,DirectoryVideo>();
        var codes=new HashSet<string>(StringComparer.Ordinal);
        foreach(var v in data.Videos){
            if(v==null||v.Aid<=0||string.IsNullOrWhiteSpace(v.Title)||string.IsNullOrWhiteSpace(v.Bvid)||
               !videos.TryAdd(v.Aid,v)||!codes.Add(v.Bvid))return Hold("稿件编号重复或缺失，未据此排除重复。");
        }
        var owners=new Dictionary<long,long>();
        var ids=new HashSet<long>();
        foreach(var group in data.Seasons){
            if(group==null||group.Id<=0||!ids.Add(group.Id)||string.IsNullOrWhiteSpace(group.Title)||
               !group.Complete||group.Members==null||group.Count!=group.Members.Length)
                return Hold("合集目录或成员数未经完整核对，请刷新后再判断。");
            foreach(var aid in group.Members)
                if(!videos.ContainsKey(aid)||!owners.TryAdd(aid,group.Id))
                    return Hold($"成员 AID {aid} 未见于稿件目录或存在重复归属，禁止自动调整。");
        }
        var names=new NativeAlias.Names(item.Show,aliases);
        if(!names.Usable)return Hold("缺少本番独占的名称证据，不能自动配对。");
        var matches=data.Seasons.Where(x=>names.Exact(x.Title)).ToArray();
        if(matches.Length==0){
            // Keep old platform titles usable when only punctuation, subtitle
            // suffixes, or a translated historical alias changed. Compatibility
            // is accepted only for a unique strong match and never rebinds a
            // conflicting explicit collection id.
            var compatible=data.Seasons.Where(x=>names.Compatible(x.Title)).ToArray();
            if(compatible.Length==1)matches=compatible;
        }
        if(matches.Length>1)return Hold("同名合集不唯一，不自动重绑或新建。");
        var target=matches.SingleOrDefault();
        if(target==null){
            var hints=data.Seasons.Select(x=>(Group:x,Score:names.Hint(x.Title))).Where(x=>x.Score>=.82)
                .OrderByDescending(x=>x.Score).Take(3).Select(x=>$"{x.Group.Title}（{x.Group.Id}，{x.Score:P0}）").ToArray();
            if(hints.Length>0)return Hold("仅模糊命中："+string.Join("、",hints)+"。核对别名、季号和年份，不重绑、不新建。");
        }
        var id=target?.Id.ToString(CultureInfo.InvariantCulture)??"";
        if(item.Collection!=""&&ids.Contains(long.Parse(item.Collection,CultureInfo.InvariantCulture))&&id!=item.Collection)
            return Hold("原合集编号仍在线，但番名或季度不符，请核对别名。");
        if(target?.State is <0)return Hold($"目标合集状态异常（{target.State}），不改绑、不新建。");
        CreatorDirectoryPlan Result(string action,string message)=>new(action,message,id,target?.Title??"");
        // A member-level rejection is not a series verdict. NativeSeriesHold
        // counts exhausted episodes and withdraws the upload grant; a small
        // collection without a public member must still accept other episodes.
        if(target is {Count:>0}&&target.Members.All(aid=>videos[aid].State is -2 or -4)&&
           target.Members.Any(aid=>NativeReview.SubmissionForbidden(videos[aid].Reason)))
            return Result("需复核","目标合集的稿件均已退回或锁定，且含平台明确的投稿限制或权利投诉。");

        var warnings=new List<DirectoryVideo>();
        // A directory is not a section readback. Refuse contradictory member labels
        // before transfer, but still require NativeOrder.Plan on the live section.
        var memberNumbers=new HashSet<int>();
        int duplicateMember=0;
        bool ambiguous=false;
        foreach(var video in videos.Values){
            var title=video.Title.Normalize(NormalizationForm.FormKC);
            bool member=owners.GetValueOrDefault(video.Aid)==target?.Id;
            if(Key(title)==requested){warnings.Add(video);continue;}
            var hits=Episode.Matches(title);
            if(!member){
                if(hits.Count==1&&NativeOrder.TryNumber(hits[0],out var other)&&other!=item.Episode)continue;
                var withoutEpisode=Episode.Replace(title,"");
                if(!names.Exact(withoutEpisode)&&!names.Compatible(withoutEpisode)){
                    if(names.Hint(withoutEpisode)>=.82)ambiguous=true;
                    continue;
                }
            }
            if(hits.Count!=1||!NativeOrder.TryNumber(hits[0],out var number)){
                ambiguous=true;continue;
            }
            if(member&&!memberNumbers.Add(number))duplicateMember=number;
            if(number==item.Episode)warnings.Add(video);
        }
        if(warnings.Count>1){
            var examples=warnings.OrderByDescending(v=>v.State==0).Take(3).Select(v=>$"{v.Bvid}（{State(v.State)}）");
            return Result("疑似重复",$"同集线索 {warnings.Count} 条：{string.Join("、",examples)}。先核实公开版本，禁止重投。");
        }
        if(warnings.Count==1){
            var v=warnings[0];
            var owner=owners.GetValueOrDefault(v.Aid);
            var action=v.State==0&&owner==0?"疑似漏入集":owner!=0&&owner!=target?.Id?"疑似错集":"疑似同集";
            var where=owner==0?"未入集":$"合集 {owner}";
            return Result(action,$"{State(v.State)} · AID {v.Aid} / {v.Bvid} · {where}。仅为线索，核对季集与稿件身份前不重投。");
        }
        if(duplicateMember>0)return Result("需复核",$"目标合集的稿件标题存在多个第 {duplicateMember} 集。请核对实际小节及季集，暂不上传。");
        if(ambiguous)return Result("需复核","存在模糊同番稿件、缺失或歧义集号，禁止推断缺集。");
        if(target!=null){
            if(id!=item.Collection)return Result("核实重绑",item.Collection==""?"唯一同名候选，须核实番季再绑定。":
                "未见原编号；须核实旧合集已失效、候选番季及旧稿归属，先回填公开稿。");
            return Result("已匹配","合集编号和名称一致；未发现同集标题线索，不代表查重或投稿获准。");
        }
        var tags=Subtitle.Matches(item.Title);
        if(tags.Count!=1||Noise.IsMatch(item.Show)||item.Show.Any(char.IsControl)||
           Key(Episode.Replace(normalized,""))!=key)
            return Hold("字幕模板或站名待核实，暂不拟建合集。");
        var suffix=weekday==0?"":"周"+"一二三四五六日"[weekday-1]+"更新";
        var proposed=$"【{item.Show.Trim()}】【{tags[0].Groups[1].Value}】{suffix}";
        var old=item.Collection!=""?"原编号未见，先核实失效并规划旧稿回填。":"";
        return new(item.Collection==""?"新建候选":"重建候选",
            old+"仅预案；须核实别名、本番素材、封面、可投额度及授权，持锁重查后才能创建。","",proposed);
    }
}
