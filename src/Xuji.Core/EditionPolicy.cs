namespace Xuji.Core;

public sealed record EditionReview(string Show,int Season,string Title,string Intent,long Generation,
    string CurrentMode,bool CurrentExclude,string Mode,bool Exclude,EditionRow[] Rows,string Stamp);
public sealed record EditionRow(int Episode,string Source,string Provider,string Line,string Language,
    bool Extra,string Reason,bool Eligible,bool Winner,bool Changed,bool Attachment);

public sealed record EditionRule(string Mode,bool Exclude,long Revision){
    internal bool Valid=>Mode is "不限" or "简中优先" or "仅简中";
    internal bool Active=>Mode!="不限"||Exclude;
    internal bool Accepts(EditionMark mark)=>Valid&&(!Exclude||!mark.Extra)&&
        (Mode!="仅简中"||HasHans(mark));
    internal static bool HasHans(EditionMark mark)=>mark.Language is "简中" or "简繁";
    internal int Priority(EditionMark mark)=>Mode=="简中优先"&&HasHans(mark)?0:1;
}

public sealed partial class Store {
    static readonly EditionRule DefaultEdition=new("不限",false,0);
    internal bool CaptionAllowed(string show,int season,EditionMark mark)=>CurrentEdition(show,season).Accepts(mark);
    EditionRule CurrentEdition(string show,int season){
        if(!MigrationTable("edition_rule"))return DefaultEdition;
        using var revision=Cmd("SELECT coalesce(max(id),0) FROM events WHERE kind='EDITION_RULE' AND substr(detail,1,length($0))=$0",show+" S"+season+" · ");
        long id=(long)revision.ExecuteScalar()!;
        using var query=Cmd("SELECT mode,exclude_extra FROM edition_rule WHERE show=$0 AND season=$1",show,season);
        using var r=query.ExecuteReader();
        if(!r.Read())return DefaultEdition with{Revision=id};
        if(r.GetValue(0) is string mode&&r.GetValue(1) is long flag&&flag is 0 or 1){
            var rule=new EditionRule(mode,flag==1,id);
            if(rule.Valid&&rule.Active&&!r.Read())return rule;
        }
        // A corrupted row can only close this season. Never silently broaden the selection.
        return new("异常",true,id);
    }
    EditionMark Mark(SourceRoute route){
        var tag=EditionTags.Classify(route.Title,route.Line);
        if(route.Attachment||tag.Language!="未知"||tag.Extra||!WatchSupported(route.Source))return tag;
        // A local snapshot may use a provider name but have no corresponding
        // online work. Apply defaults only to an actual provider detail binding.
        if(PackLine(route.Revision) is not {} map)return tag;
        if(route.Source=="FSDM"||route.Source==RiceFlowId){
            if(!MigrationTable("online_caption_map"))return tag;
            using var evidence=Cmd("SELECT 1 FROM online_caption_map WHERE revision=$0 AND provider=$1 AND work=$2",
                route.Revision,route.Source,map.Work);
            if(evidence.ExecuteScalar()==null)return tag;
        }
        var hit=new SourceCandidate(route.Show,route.Season,route.Source,route.Provider,route.Title,map.Work,"精确",true);
        try{_=PublicDetail(hit);}
        catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or FormatException){return tag;}
        return PlaybackMark(hit,route.Line);
    }
    SourceRoute[] ApplyEdition(SourceRoute[] raw,EditionRule rule){
        static SourceRoute Canonical(SourceRoute r)=>r.Attachment?r with{Line=""}:r;
        if(rule==DefaultEdition)return raw.Select(Canonical).ToArray();
        var marks=new Dictionary<(string,string,string),EditionMark>();
        EditionMark Tag(SourceRoute route){
            var key=(route.Source,route.Title,route.Line);
            if(!marks.TryGetValue(key,out var mark))marks[key]=mark=Mark(route);
            return mark;
        }
        return raw.Where(r=>rule.Accepts(Tag(r))).OrderBy(r=>rule.Priority(Tag(r)))
            .Select(r=>Canonical(r) with{Edition=rule}).ToArray();
    }
    EditionReview DescribeEdition(string show,int season,EditionRule? requested,CancellationToken token){
        token.ThrowIfCancellationRequested();
        EditionReview? report=null;
        ReadHome(()=>{
            var item=ShelfShow(show,season);
            var control=Control();
            var old=CurrentEdition(show,season);
            if(!old.Valid)throw new InvalidDataException("本季版本规则异常，已停用候选，请核对资料库。");
            var rule=requested??old;
            var raw=RawSourceOptions(show,season);
            var prior=ApplyEdition(raw,old).DistinctBy(x=>x.Episode).ToDictionary(x=>x.Episode,x=>x.Source);
            var next=ApplyEdition(raw,rule).DistinctBy(x=>x.Episode).ToDictionary(x=>x.Episode,x=>x.Source);
            var marks=new Dictionary<(string,string,string),EditionMark>();
            var rows=raw.OrderBy(r=>r.Episode).Select(route=>{
                token.ThrowIfCancellationRequested();
                var key=(route.Source,route.Title,route.Line);
                if(!marks.TryGetValue(key,out var mark))marks[key]=mark=Mark(route);
                var eligible=rule.Accepts(mark);
                bool winner=next.GetValueOrDefault(route.Episode)==route.Source;
                bool changed=eligible!=old.Accepts(mark)||winner!=(prior.GetValueOrDefault(route.Episode)==route.Source);
                string why=!eligible?rule.Exclude&&mark.Extra?"排除非正片":"不符合仅简中":
                    !winner?"备选":rule.Mode=="简中优先"?EditionRule.HasHans(mark)?"含简中优先":"无简中标记，按原序回落":"按来源顺序";
                return new EditionRow(route.Episode,route.Source,route.Provider,route.Line,mark.Language,
                    mark.Extra,why+" · "+mark.Reason,eligible,winner,changed,route.Attachment);
            }).ToArray();
            using var epoch=Cmd("SELECT coalesce(max(id),0) FROM events");
            var stamp=SweepHash(new{db=Path.GetFullPath(db.DataSource),item,season,old,rule,rows,raw,
                control.Intent,control.Generation,epoch=epoch.ExecuteScalar(),pin=PinnedSource(show,season),order=SeasonProviders(show,season)});
            report=new(show,season,item.Local,control.Intent,control.Generation,old.Mode,old.Exclude,
                rule.Mode,rule.Exclude,rows,(requested==null?"":"draft:")+stamp);
        });
        token.ThrowIfCancellationRequested();
        return report!;
    }
    public EditionReview ReadEdition(string show,int season,CancellationToken token=default)=>
        DescribeEdition(show,season,null,token);
    public EditionReview PreviewEdition(EditionReview previous,string mode,bool excludeExtras,CancellationToken token=default){
        var requested=new EditionRule(mode,excludeExtras,0);
        if(!requested.Valid)throw new ArgumentException("未知的字幕偏好。");
        EditionReview? result=null;
        ReadHome(()=>{
            var live=ReadEdition(previous.Show,previous.Season,token);
            if(live.Intent!="stopped")throw new InvalidOperationException("请先全部停止，再调整版本偏好。");
            if(SweepHash(previous)!=SweepHash(live))throw new InvalidOperationException("来源或设置已变化，请刷新重选。");
            result=DescribeEdition(live.Show,live.Season,requested,token);
        });
        return result!;
    }
    public void SaveEdition(EditionReview preview,CancellationToken token=default)=>Atomic(()=>{
        token.ThrowIfCancellationRequested();
        var current=ReadEdition(preview.Show,preview.Season,token);
        var expected=PreviewEdition(current,preview.Mode,preview.Exclude,token);
        if(SweepHash(preview)!=SweepHash(expected))throw new InvalidOperationException("预览已变化，请重新核对。");
        if(current.Mode==expected.Mode&&current.Exclude==expected.Exclude)throw new InvalidOperationException("版本偏好未变化。");
        Exec("""
            CREATE TABLE IF NOT EXISTS edition_rule(
                show TEXT NOT NULL,season INTEGER NOT NULL,mode TEXT NOT NULL,exclude_extra INTEGER NOT NULL,
                PRIMARY KEY(show,season))
            """);
        if(expected.Mode=="不限"&&!expected.Exclude)Exec("DELETE FROM edition_rule WHERE show=$0 AND season=$1",current.Show,current.Season);
        else Exec("INSERT OR REPLACE INTO edition_rule VALUES($0,$1,$2,$3)",current.Show,current.Season,expected.Mode,expected.Exclude?1:0);
        Event("EDITION_RULE",$"{current.Show} S{current.Season} · {expected.Mode} · 排除非正片={(expected.Exclude?"是":"否")} · 变化 {expected.Rows.Where(r=>r.Changed).Select(r=>r.Episode).Distinct().Count()} 集");
        token.ThrowIfCancellationRequested();
        return true;
    });
}
