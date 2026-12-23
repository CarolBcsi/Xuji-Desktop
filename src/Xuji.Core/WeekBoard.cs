namespace Xuji.Core;

public sealed record WeekRow(string Show,string Title,int Subject,string Name,int Year,int Weekday,
    bool Tracking,bool Bound,bool CanBind,bool CanSearch,int Waiting,string Status,string Reason){
    internal string Keywords{get;init;}="";
    public string Day=>Weekday==0?"未定":"周"+"一二三四五六日"[Weekday-1];
    public string Permission=>Tracking?"追踪":"未追踪";
}
public sealed record WeekSheet(int Season,long Generation,string Intent,string Stamp,WeekRow[] Rows){
    public WeekRow[] Filter(int weekday,string query,string group){
        if(weekday is <0 or >8)throw new ArgumentOutOfRangeException(nameof(weekday));
        string key=SourceMatching.Normalize(query);
        bool Match(string name)=>SourceMatching.Normalize(name).Contains(key,StringComparison.Ordinal);
        return Rows.Where(x=>(weekday==0||(weekday==8?x.Weekday==0:x.Weekday==weekday))&&
            (string.IsNullOrWhiteSpace(query)||key!=""&&(Match(x.Title)||Match(x.Name)||Match(x.Show)||x.Subject>0&&Match(x.Subject.ToString())||x.Keywords.Contains(key,StringComparison.Ordinal)))&&
            (group switch{
                "全部"=>true,"可关联"=>x.CanBind,"已关联"=>x.Bound,"可联搜"=>x.CanSearch,
                "已排期"=>x.Waiting>0,"待核对"=>!x.Bound&&!x.CanBind||x.Status=="关联待核",
                _=>throw new ArgumentException("未知的周表筛选条件。")
            })).ToArray();
    }
}
public sealed record WeekItem(WeekRow Row,SweepPreview? Sweep,string Status){
    public string Title=>Row.Title;
    public string Day=>Row.Day;
    public int Episodes=>Sweep?.Routes.Length??0;
    public int Updates=>Sweep?.Rows.Count(r=>r.Write)??0;
    public int Schedules=>Sweep?.Rows.Count(r=>r.Schedule)??0;
}
public sealed record WeekPreview(WeekSheet Sheet,string Folder,WeekItem[] Items,bool CanApply,bool CanArm,string Stamp);

public sealed partial class Store {
    public WeekSheet ReadWeek(int season,CancellationToken token=default){
        WeekSheet? result=null;
        ReadHome(()=>result=WeekSnapshot(season,token));
        return result!;
    }
    WeekSheet WeekSnapshot(int season,CancellationToken token){
        var state=Control();
        var flags=LibraryFlags();
        var library=Shows().Where(s=>!flags.GetValueOrDefault(s.Id).Removed)
            .OrderBy(s=>s.Id,StringComparer.Ordinal).ToArray();
        var entries=BangumiEntries();
        var calendar=entries.ToDictionary(e=>e.Id);
        var candidates=WeekMatches.Find(library,entries,season,token).ToLookup(x=>x.Show);
        var bindings=new Dictionary<string,int>();
        using(var q=Cmd("SELECT show_id,subject FROM bangumi_binding ORDER BY show_id"))
        using(var r=q.ExecuteReader())while(r.Read())bindings.Add(r.GetString(0),r.GetInt32(1));
        var owners=bindings.ToDictionary(b=>b.Value,b=>b.Key);
        var paused=ReviewBlocks().Where(b=>b.Season==0).Select(b=>b.Show).ToHashSet();
        var plans=ShelfSchedules().Where(p=>p.Hit.Season==season&&p.State=="等待").ToArray();
        var waiting=plans.ToLookup(p=>p.Hit.Show);
        var rows=new List<WeekRow>();
        var linked=new HashSet<int>();
        static string Name(BangumiEntry? e)=>e==null?"":e.Chinese==""?e.Name:e.Chinese;
        foreach(var show in library){
            token.ThrowIfCancellationRequested();
            string aliases=string.Join("\n",new[]{show.Site}.Concat(AliasNames(show.Aliases))
                .Concat(AliasNames(show.Aliases,"localAliases")).Select(SourceMatching.Normalize));
            void Add(int id,string status,string reason,bool bound=false,bool bind=false,bool search=false){
                var entry=calendar.GetValueOrDefault(id);
                if(id!=0)linked.Add(id);
                rows.Add(new(show.Id,show.Local,id,Name(entry),entry?.Year??0,entry?.Weekday??0,show.Tracking,
                    bound,bind,search,waiting[show.Id].Count(),status,reason){Keywords=aliases+"\n"+SourceMatching.Normalize(entry?.Name??"")});
            }
            var matches=candidates[show.Id];
            if(bindings.TryGetValue(show.Id,out int subject)){
                var match=matches.FirstOrDefault(m=>m.Subject==subject);
                bool eligible=match!=null&&show.Tracking&&!paused.Contains(show.Id);
                var status=match==null?"关联待核":!show.Tracking?"未追踪":!eligible?"审核暂停":"已关联";
                Add(subject,status,match==null?"保留原关联，请单独核对名称与季年。":
                    !eligible?"请先核对追踪权限或审核限制。":"已确认条目 ID · "+match.Reason,true,false,eligible);
            }else if(!matches.Any())Add(0,"待匹配","日历无精确条目，请核对别名、年份和季度。");
            else foreach(var match in matches){
                bool taken=owners.ContainsKey(match.Subject);
                bool ok=match.Unique&&!taken&&!paused.Contains(show.Id);
                Add(match.Subject,taken?"已有归属":paused.Contains(show.Id)?"审核暂停":!ok?"同名待核":"可关联",
                    taken?"已关联其他番剧，不自动覆盖。":match.Reason,false,ok&&state.Intent=="stopped");
            }
        }
        foreach(var e in entries.Where(e=>!linked.Contains(e.Id)))
            rows.Add(new("","",e.Id,Name(e),e.Year,e.Weekday,false,false,false,false,0,
                owners.ContainsKey(e.Id)?"已有归属":"仅日历","不自动添加至番库。"){Keywords=SourceMatching.Normalize(e.Name)});
        // A revoke/regrant or unbind/rebind invalidates even an identical looking selection.
        using var rev=Cmd("""
            SELECT coalesce(max(id),0) FROM events WHERE kind IN
            ('BANGUMI_IMPORT','BANGUMI_BOUND','BANGUMI_UNBOUND','PERMISSION','SOURCE_BIND','SHELF_ARM','SHELF_CANCEL')
            """);
        var stamp=SweepHash(new{season,state.Generation,state.Intent,entries,library,bindings,rows,policyEpoch=SourcePolicyEpoch(),
            plans=plans.Select(x=>new{x.Id,x.Hit,x.Last,x.Weekday,x.Hour,x.Minute,x.File}),epoch=rev.ExecuteScalar()});
        token.ThrowIfCancellationRequested();
        return new(season,state.Generation,state.Intent,stamp,rows.OrderBy(r=>r.Weekday==0)
            .ThenBy(r=>r.Weekday).ThenBy(r=>r.Subject).ThenBy(r=>r.Show,StringComparer.Ordinal).ToArray());
    }

    WeekRow[] CheckWeek(WeekSheet sheet,WeekRow[] selected,int limit,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(selected.Length<1||selected.Length>limit||selected.Any(r=>r==null||r.Show==""||r.Subject<1)||
            selected.DistinctBy(x=>x.Show).Count()!=selected.Length||selected.DistinctBy(x=>x.Subject).Count()!=selected.Length)
            throw new InvalidOperationException($"请选择 1–{limit} 个不同番剧及不同条目。");
        var current=WeekSnapshot(sheet.Season,token);
        var choices=selected.ToHashSet();
        var result=current.Rows.Where(choices.Contains).ToArray();
        if((sheet with{Rows=current.Rows})!=current||!current.Rows.SequenceEqual(sheet.Rows)||result.Length!=selected.Length)
            throw new InvalidOperationException("名单、权限、星期或计划已变化，请刷新重选。");
        return result;
    }

    public int BindWeek(WeekSheet sheet,WeekRow[] selected,CancellationToken token=default){
        var picks=selected.ToArray();
        return Atomic(()=>{
            ShelfStopped();
            var rows=CheckWeek(sheet,picks,100,token);
            if(rows.Any(r=>!r.CanBind))throw new InvalidOperationException("请选择双向唯一的未关联候选，不能覆盖已有归属。");
            foreach(var row in rows){
                token.ThrowIfCancellationRequested();
                BindBangumiCore(row.Show,row.Subject);
            }
            token.ThrowIfCancellationRequested();
            return rows.Length;
        });
    }

    public int CancelWeek(WeekSheet sheet,WeekRow[] selected,CancellationToken token=default){
        var picks=selected.ToArray();
        return Atomic(()=>{
            var rows=CheckWeek(sheet,picks,100,token);
            if(sheet.Intent!="simulation"||rows.Any(r=>!r.Bound||r.Waiting<1))
                throw new InvalidOperationException("请选择本代有等待计划的已关联番季。");
            var ids=rows.Select(r=>r.Show).ToHashSet();
            var plans=ShelfSchedules().Where(p=>p.State=="等待"&&p.Hit.Season==sheet.Season&&ids.Contains(p.Hit.Show)).ToArray();
            if(plans.Length!=rows.Sum(r=>r.Waiting))throw new InvalidOperationException("计划已变化，请刷新。");
            foreach(var plan in plans){
                token.ThrowIfCancellationRequested();
                if(!CancelShelfCore(plan.Id))throw new InvalidOperationException("部分计划已失效，整批未撤销。");
            }
            token.ThrowIfCancellationRequested();
            return plans.Length;
        });
    }
}
