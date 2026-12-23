using System.Text.Json;

namespace Xuji.Core;

internal sealed record SeasonResult(long Id,string Title,string Summary,string Cover);

public sealed partial class Store {
    // Persist the returned collection ID before the first GET. The platform may still
    // be processing its cover or description, but a second POST is never necessary.
    internal void RecordSeasonResult(long uid,SeasonCandidate candidate,SeasonResult result)=>Atomic(()=>{
        if(result.Id<=0||result.Title!=candidate.Title||string.IsNullOrEmpty(result.Cover))
            throw new InvalidDataException("新建合集回执不完整。");
        using(var q=Cmd("SELECT 1 FROM native_season_attempt WHERE uid=$0 AND subject=$1 AND show_id=$2 AND title=$3",
            uid,candidate.Subject,candidate.Show,candidate.Title))
            if(q.ExecuteScalar()==null)throw new InvalidDataException("新建合集对应的本地记录已变化。");
        Exec("""
            CREATE TABLE IF NOT EXISTS native_season_result(
                uid INTEGER NOT NULL,subject INTEGER NOT NULL,show_id TEXT NOT NULL,
                season INTEGER NOT NULL,title TEXT NOT NULL,summary TEXT NOT NULL,cover TEXT NOT NULL,
                PRIMARY KEY(uid,subject),UNIQUE(uid,season))
            """);
        Exec("INSERT INTO native_season_result VALUES($0,$1,$2,$3,$4,$5,$6)",uid,candidate.Subject,
            candidate.Show,result.Id,result.Title,result.Summary,result.Cover);
        Event("SEASON_CREATED",$"{candidate.Show} · {result.Id} · 等待回读");
        return true;
    });
    internal SeasonResult? PendingSeasonResult(long uid,SeasonCandidate candidate){
        if(!MigrationTable("native_season_result"))return null;
        using var q=Cmd("SELECT show_id,season,title,summary,cover FROM native_season_result WHERE uid=$0 AND subject=$1",uid,candidate.Subject);
        using var row=q.ExecuteReader();
        if(!row.Read())return null;
        if(row.GetString(0)!=candidate.Show||row.GetString(2)!=candidate.Title)
            throw new InvalidDataException("待核合集的番剧名或条目归属发生变化，停止自动绑定。");
        return new(row.GetInt64(1),row.GetString(2),row.GetString(3),row.GetString(4));
    }
}

public sealed partial class NativeCreator {
    internal static string CoverLeaf(string cover)=>cover.Split('?')[0].Split('/').Last();
    // Retry only successful but incomplete reads of a collection just created
    // by this account. HTTP/permission/identity errors and cancellation propagate.
    async Task ConfirmCreatedAsync(SeasonResult target,Action guard,CancellationToken ct,bool requireOpen=false){
        string discrepancy="";
        foreach(int delay in new[]{0,1000,2200,4200}){
            ct.ThrowIfCancellationRequested();
            if(delay>0)await Task.Delay(delay,ct).ConfigureAwait(false);
            guard();
            var season=Field(await Get(Member+"/x2/creative/web/season?id="+target.Id,ct),"season");
            Check(season);
            if(N(season,"id")!=target.Id)throw new InvalidDataException("合集回读编号不符，未绑定。");
            var state=N(season,"state");
            var differences=new List<string>();
            if(state is <0||requireOpen&&state!=0)differences.Add("状态 "+(state?.ToString()??"待返回"));
            if(S(season,"title")!=target.Title)differences.Add("名称");
            if(!season.TryGetProperty("desc",out _)||
                BangumiSynopsis.Clean(S(season,"desc"),BangumiSynopsis.SeasonLimit)!=target.Summary)differences.Add("简介");
            if(CoverLeaf(S(season,"cover"))!=target.Cover)differences.Add("封面");
            if(differences.Count==0){guard();return;}
            discrepancy=string.Join("、",differences);
        }
        throw new InvalidDataException($"合集 {target.Id} 已创建，{discrepancy}仍待核。已保留编号，不重复创建。");
    }
}
