namespace Xuji.Core;

// Subject is the calendar identity. Show is the persistent library key; a missing
// side is represented by zero or an empty string, never by a synthetic binding.
public sealed record BangumiWatchRow(int Subject,string Name,string Show,bool Tracking,
    bool Download,bool Upload,int Weekday,string Status);

public sealed record WatchLibraryView(BangumiWatchRow[] Rows,IReadOnlyDictionary<string,ShowRow> Shows,BangumiEntry[] Calendar);

public sealed partial class Store {
    public BangumiWatchRow[] BangumiWatchlist(bool bindExact=false)=>ReadWatchView(bindExact,false).Rows;
    public WatchLibraryView WatchLibrarySnapshot(bool bindExact=false)=>ReadWatchView(bindExact,true);
    WatchLibraryView ReadWatchView(bool apply,bool libraryOnly){
        if(apply)return Atomic(()=>ProjectBangumiWatchlist(true,false));
        WatchLibraryView? result=null;
        ReadHome(()=>result=ProjectBangumiWatchlist(false,libraryOnly));
        return result!;
    }

    // Parse the season from titles only: ShowRow.Season is a Bilibili collection ID.
    sealed record WatchIdentity(string[] Keys,int Season,int Year,int Part,bool Conflict);
    static WatchIdentity WatchNames(IEnumerable<string> names,int year=0){
        var parts=names.Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct()
            .Select(SourceMatching.Parse).ToArray();
        var cours=parts.Select(p=>p.Part).Where(n=>n>0).Distinct().ToArray();
        var part=cours.FirstOrDefault();
        var keys=parts.Where(p=>p.Part==part).Select(p=>p.Key).Where(k=>k!="").Distinct().ToArray();
        var seasons=parts.Select(p=>p.Season).Where(x=>x>0).Distinct().ToArray();
        var years=parts.Select(p=>p.Year).Append(year).Where(x=>x>0).Distinct().ToArray();
        return new(keys,seasons.FirstOrDefault(),years.FirstOrDefault(),part,
            parts.Any(p=>p.Invalid)||seasons.Length>1||years.Length>1||cours.Length>1);
    }

    WatchLibraryView ProjectBangumiWatchlist(bool apply,bool libraryOnly){
        if(apply&&Control().Intent!="stopped")
            throw new InvalidOperationException("请先停止队列，再批量关联 Bangumi 名单。");
        var calendar=BangumiEntries();
        var shows=Shows().Where(x=>!IsOfflineSample(x)).ToDictionary(x=>x.Id);
        var owners=BangumiOwners();
        var linked=owners.Values.ToHashSet();
        var flags=LibraryFlags();
        var blocks=ReviewBlocks().ToLookup(x=>x.Show);
        var excluded=new HashSet<string>();
        if(MigrationTable("migration_exclusion")){
            using var cmd=Cmd("SELECT id FROM migration_exclusion WHERE cleared=0");
            using var reader=cmd.ExecuteReader();
            while(reader.Read())excluded.Add(reader.GetString(0));
        }
        var holds=new Dictionary<string,string>();
        foreach(var id in shows.Keys){
            if(flags.GetValueOrDefault(id).Removed)holds[id]="已移出";
            else if(blocks[id].Any(b=>b.Season==0||b.Episode==0))holds[id]="审核暂停";
            else if(blocks.Contains(id))holds[id]="部分分集审核暂停";
            else if(excluded.Contains(id))holds[id]="旧上传排除";
        }
        // Only a read of the personal library can skip calendar-only candidate
        // rows. Discovery and every binding command still compare all names,
        // including already bound and removed titles.
        var identities=shows.Values.Where(s=>!libraryOnly||!linked.Contains(s.Id)).ToDictionary(s=>s.Id,s=>WatchNames(
            new[]{s.Site,s.Local}.Concat(AliasNames(s.Aliases)).Concat(AliasNames(s.Aliases,"localAliases"))));
        var index=identities.SelectMany(x=>x.Value.Keys.Select(key=>(key,id:x.Key))).ToLookup(x=>x.key,x=>x.id);
        var matches=new List<(int Subject,string Id)>();
        var conflicts=new HashSet<int>();
        var review=new HashSet<string>();
        // Construct both directions before writing anything. Even a removed or
        // already-bound namesake must not silently donate its alias to another show.
        if(identities.Count>0)foreach(var entry in calendar){
            var target=WatchNames([entry.Name,entry.Chinese],entry.Year);
            foreach(var id in target.Keys.SelectMany(key=>index[key]).Distinct()){
                var old=identities[id];
                if(target.Conflict||old.Conflict||target.Part!=old.Part||target.Season!=old.Season||
                   target.Year>0&&old.Year>0&&target.Year!=old.Year){
                    conflicts.Add(entry.Id);review.Add(id);continue;
                }
                matches.Add((entry.Id,id));
            }
        }
        var bySubject=matches.ToLookup(x=>x.Subject,x=>x.Id);
        var byShow=matches.ToLookup(x=>x.Id,x=>x.Subject);
        var added=new HashSet<int>();
        string Candidate(int subject){
            var ids=bySubject[subject].ToArray();
            if(ids.Length==0)return conflicts.Contains(subject)?"季年冲突，待核对":"未关联";
            if(ids.Length!=1||byShow[ids[0]].Count()!=1)return "多候选，待核对";
            var id=ids[0];
            if(linked.Contains(id))return "旧番已有其他关联";
            if(holds.TryGetValue(id,out var hold)&&hold!="旧上传排除")return hold+"，不自动关联";
            if(!apply)return "唯一精确候选";
            if(!BindBangumiCore(id,subject))throw new InvalidOperationException("绑定已变化，请刷新后重试。");
            owners.Add(subject,id);
            linked.Add(id);
            added.Add(subject);
            return "本次关联";
        }
        var rows=new List<BangumiWatchRow>();
        foreach(var entry in calendar){
            if(libraryOnly&&(!owners.TryGetValue(entry.Id,out var owner)||!shows.ContainsKey(owner)))continue;
            string status=owners.ContainsKey(entry.Id)?"已关联":Candidate(entry.Id);
            string name=entry.Chinese!=""?entry.Chinese:entry.Name;
            if(!owners.TryGetValue(entry.Id,out var id)){
                rows.Add(new(entry.Id,name,"",false,false,false,entry.Weekday,status));continue;
            }
            if(!shows.TryGetValue(id,out var show)){
                rows.Add(new(entry.Id,name,"",false,false,false,entry.Weekday,"原关联缺少番库条目"));continue;
            }
            rows.Add(new(entry.Id,name,id,show.Tracking,show.Download,show.Upload,entry.Weekday,
                holds.GetValueOrDefault(id,status)));
        }
        var projected=rows.Select(row=>row.Show).ToHashSet();
        foreach(var show in shows.Values.Where(s=>!projected.Contains(s.Id))){
            var status=linked.Contains(show.Id)?"已关联，日历缺项":
                byShow[show.Id].Any()?"待关联核对":review.Contains(show.Id)?"季年冲突，待核对":"未在日历命中";
            rows.Add(new(0,show.Site!=""?show.Site:show.Local,show.Id,show.Tracking,show.Download,show.Upload,
                0,holds.GetValueOrDefault(show.Id,status)));
        }
        if(added.Count>0)Event("BANGUMI_LIBRARY_SYNC",$"原名单按条目编号关联 {added.Count} 项，保留原开关与合集。");
        return new(rows.ToArray(),shows,calendar);
    }
}
