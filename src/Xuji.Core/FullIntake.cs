namespace Xuji.Core;

public sealed partial class Store {
    // A migrated flag can display the plan, but is not evidence of local user approval.
    void InitFullIntake()=>Exec("""
      CREATE TABLE IF NOT EXISTS full_intake_authority(
          show_id TEXT PRIMARY KEY,revision TEXT NOT NULL UNIQUE);
      CREATE TABLE IF NOT EXISTS inbox_full_guard(
          inbox_id INTEGER PRIMARY KEY REFERENCES local_inbox(id),show_id TEXT NOT NULL,revision TEXT NOT NULL);
      CREATE INDEX IF NOT EXISTS inbox_full_show ON inbox_full_guard(show_id);
      """);
    string? FullRevision(string id){
        InitFullIntake();
        using var row=Cmd("SELECT revision FROM full_intake_authority WHERE show_id=$0",id);
        return row.ExecuteScalar() as string;
    }
    // Called inside the same transaction that changes the list. Never undo a completed handoff.
    void UpdateFullIntake(string id,bool value){
        InitFullIntake();
        if(value){
            Exec("INSERT OR IGNORE INTO full_intake_authority VALUES($0,$1)",id,Guid.NewGuid().ToString("N"));
            return;
        }
        InitInbox();
        RetireFullBatches(id);
        Exec("DELETE FROM full_intake_authority WHERE show_id=$0",id);
        Exec("""
          UPDATE local_inbox SET state='已取消',due=0,note='整部补全已移除，未改动原件'
          WHERE show_id=$0 AND state IN ('等待','复检')
            AND id IN (SELECT inbox_id FROM inbox_full_guard WHERE show_id=$0)
          """,id);
    }
    public EpisodePick PrepareFullIntake(EpisodeStamp stamp){
        if(stamp.FullRevision==null)throw new InvalidOperationException("请先在「名称与合集绑定」中加入整部补全，再刷新「快照分集明细」。");
        var current=ReadEpisodeWork(stamp.Target);
        if(!current.Full||current.Stamp!=stamp||current.Status!="可信")
            throw new InvalidOperationException("补全名单、权限或证据已变化，请重新核对。");
        var list=current.FullPlan.Where(x=>x.Value=="可选收件").Select(x=>x.Key).Order().Take(200).ToArray();
        if(list.Length==0)throw new InvalidOperationException("暂无可接收的缺集，请检查权限、目录与已有任务。");
        return new(stamp,list){IsFull=true};
    }
    public bool IsFullIntakeCurrent(EpisodePick pick){
        var id=pick.Stamp.Target.Id;
        return pick.IsFull&&pick.Stamp.FullRevision is {} revision&&FullRevision(id)==revision&&FullCompletion(id)&&!IsShowRemoved(id);
    }
    void RegisterFullInbox(long id,EpisodePick? pick){
        if(pick is not {IsFull:true})return;
        // ValidateEpisodePick already rechecked this revision in the insertion transaction.
        Exec("INSERT INTO inbox_full_guard VALUES($0,$1,$2)",id,pick.Stamp.Target.Id,pick.Stamp.FullRevision!);
    }
    bool IsCurrentFullInbox(long id){
        InitFullIntake();InitLibrary();
        using var row=Cmd("""
          SELECT 1 FROM inbox_full_guard g
          LEFT JOIN full_intake_authority a ON a.show_id=g.show_id AND a.revision=g.revision
          LEFT JOIN library_flags f ON f.id=g.show_id AND f.removed=0 AND f.full_completion=1
          WHERE g.inbox_id=$0 AND (a.show_id IS NULL OR f.id IS NULL)
          """,id);
        return row.ExecuteScalar()==null;
    }
}
