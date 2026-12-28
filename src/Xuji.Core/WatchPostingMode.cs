using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // An unbound show has no collection authority. Keep the preference
    // separate until the account has a verified collection result.
    SeriesSplitSetting[] PendingSeriesSettings(long uid,bool activeOnly){
        if(uid<=0||!MigrationTable("native_pending_series_split"))return [];
        using var query=Cmd("""
            SELECT show_id,subject,recipe,token FROM native_pending_series_split
            WHERE uid=$0 AND (enabled=1 OR $1=0)
            """,uid,activeOnly?1:0);
        using var rows=query.ExecuteReader();
        var result=new List<SeriesSplitSetting>();
        while(rows.Read()){
            if(JsonSerializer.Deserialize<EpisodeSplit>(rows.GetString(2)) is not {} recipe||
               !Guid.TryParse(rows.GetString(3),out var token)||token==Guid.Empty)
                throw new InvalidDataException("待绑定的分 P 方案不完整。");
            result.Add(new(rows.GetString(0),rows.GetInt32(1),0,recipe){Token=token});
        }
        return result.ToArray();
    }
    void SavePendingSeries(long uid,string show,int subject,EpisodeSplit? recipe){
        if(recipe==null&&!MigrationTable("native_pending_series_split"))return;
        recipe?.Validate();
        Exec("""
            CREATE TABLE IF NOT EXISTS native_pending_series_split(
              uid INTEGER NOT NULL,show_id TEXT NOT NULL,subject INTEGER NOT NULL,
              enabled INTEGER NOT NULL,recipe TEXT NOT NULL,token TEXT NOT NULL,
              PRIMARY KEY(uid,show_id,subject))
            """);
        if(recipe==null)
            Exec("UPDATE native_pending_series_split SET enabled=0 WHERE uid=$0 AND show_id=$1 AND subject=$2",uid,show,subject);
        else Exec("INSERT OR REPLACE INTO native_pending_series_split VALUES($0,$1,$2,1,$3,$4)",
            uid,show,subject,JsonSerializer.Serialize(recipe),Guid.NewGuid().ToString("N"));
        Event("NATIVE_SERIES_SPLIT",$"Bangumi {subject} · 待绑定合集 · "+(recipe==null?"普通投稿":"分 P 投稿"));
    }
    void BindSeriesMode(long uid,string show,int subject,long from,long to){
        if(uid<=0||subject<=0||to<=0||from==to)return;
        var previous=SeriesSplitSettings(uid).SingleOrDefault(x=>x.Collection==from&&x.Show==show&&x.Subject==subject);
        if(previous==null)return;
        if(ReadSeriesSplitSettings(uid,true,to).Length!=0)
            throw new InvalidDataException("新合集已有独立的分 P 方案，请先核对。");
        if(from==0)SavePendingSeries(uid,show,subject,null);
        else Exec("UPDATE native_series_split_policy SET enabled=0 WHERE uid=$0 AND season=$1 AND show_id=$2 AND subject=$3",
            uid,from,show,subject);
        SaveSeriesSplit(uid,to,show,subject,previous.Recipe);
        Event("NATIVE_SERIES_SPLIT",$"Bangumi {subject} · 已核实合集 {to}，沿用分 P 方案");
    }
    public Task<string> SetWatchPostingModeAsync(long uid,BangumiWatchRow expected,long collection,
        CreatorDirectory directory,SeriesSplitSetting? expectedSetting,PostingHold? expectedHold,
        EpisodeSplit? split,CancellationToken ct,Action? recheck=null){
        var id=expected.Show;
        var subject=expected.Subject;
        var key=collection==0?"":collection.ToString(CultureInfo.InvariantCulture);
        void Current(){
            ct.ThrowIfCancellationRequested();
            recheck?.Invoke();
            if(uid<=0||subject<=0||collection<0||!expected.Tracking||!expected.Download||!NativeRepairPlan.Complete(directory)||
               Shows().SingleOrDefault(s=>s.Id==id) is not {Tracking:true,Download:true} owner||
               owner.Upload!=expected.Upload||owner.Season!=key||IsShowRemoved(id)||IsReviewBlocked(id)||MigrationExcluded(id)||
               NativeSubjectsFor(uid).GetValueOrDefault(id)!=subject||BangumiFor(id)!=subject||
               SeriesSplitSettings(uid).SingleOrDefault(x=>x.Collection==collection&&x.Show==id&&x.Subject==subject)!=expectedSetting||
               SeriesUploadHeld(id)!=(expectedHold!=null)||
               expectedHold!=null&&(expectedHold.Series==null||expectedHold.Collection!=collection||expectedHold.ShowId!=id||
                   expectedHold.Subject!=subject||expected.Upload))
                throw new InvalidOperationException("账号、作品绑定、投稿模式或停投记录已变化，请刷新后重新选择。");
            if(collection==0){
                if(!UnboundSeasons().Any(c=>c.Show==id&&c.Subject==subject))
                    throw new InvalidOperationException("待绑定作品已变化，请重新选择。");
            }else{
                if(Shows().Count(s=>s.Season==key)!=1||directory.Seasons.SingleOrDefault(s=>s.Id==collection) is not {State:0} group)
                    throw new InvalidDataException("当前账号无法核实这部作品的唯一合集。");
                if(split!=null){
                    var names=new NativeAlias.Names(owner.Site,NativeAlias.For(this,key,directory));
                    if(!names.Usable||!names.Exact(group.Title)||directory.Seasons.Count(s=>names.Exact(s.Title)||names.Compatible(s.Title))!=1)
                        throw new InvalidDataException("番名或合集不唯一，未启用分 P。");
                }
            }
        }
        split?.Validate();
        if(expectedHold!=null){
            Current();
            return ResumeVerifiedHoldAsync(uid,expectedHold,directory,ct,split,null,Current);
        }
        return Task.FromResult(Atomic(()=>{
            Current();
            if(collection==0)SavePendingSeries(uid,id,subject,split);
            else SaveSeriesSplit(uid,collection,id,subject,split);
            ct.ThrowIfCancellationRequested();
            recheck?.Invoke();
            Exec("UPDATE shows SET upload=1 WHERE id=$0",id);
            var message=split==null?"已开启普通投稿。":"已开启分 P 投稿，每集单独成稿，后续新集沿用。";
            if(collection==0)message+="已保存选择，待首次绑定合集。";
            Event("NATIVE_SERIES_SPLIT",$"Bangumi {subject} · "+message);
            return message;
        }));
    }
}
