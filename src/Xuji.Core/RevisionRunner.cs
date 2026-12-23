using System.Security.Cryptography;
using System.Text.Json;
namespace Xuji.Core;

// This protocol is local-only. The independent fixture stores only the revised field,
// the predecessor, and the media digest, never the user's filesystem path.
public sealed record RevisionPayload(string Parent,string Field,string Value,string Digest,string Version);
sealed class RevisionFixture(Store queue,RevisionRow job,string path,long generation):IOfflinePlatform {
    readonly DurableOfflinePlatform inner=new(path);
    public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken token)=>inner.Find(account,attempt,token);
    public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(!queue.RevisionMaySend(job,generation,attempt))throw new OperationCanceledException("修订证据已变化");
        using var remote=new Store(path);
        remote.SaveRevisionPayload(attempt,Store.Payload(job.Proof!));
        if(!queue.RevisionMaySend(job,generation,attempt))throw new OperationCanceledException("已暂停");
        return inner.Submit(account,attempt,token);
    }
}

public sealed partial class Store {
    internal static RevisionPayload Payload(RevisionProof p)=>new(p.Target.Old.Attempt,p.Target.Field,p.Target.Field=="封面"?p.CoverDigest:p.Value,p.Digest,p.Version);
    internal void SaveRevisionPayload(string attempt,RevisionPayload payload){
        Exec("CREATE TABLE IF NOT EXISTS fixture_revisions(attempt TEXT PRIMARY KEY,payload TEXT NOT NULL)");
        Exec("INSERT INTO fixture_revisions VALUES($0,$1)",attempt,JsonSerializer.Serialize(payload));
    }
    public RevisionPayload? ReadRevisionPayload(string attempt){
        if(!MigrationTable("fixture_revisions"))return null;
        using var c=Cmd("SELECT payload FROM fixture_revisions WHERE attempt=$0",attempt);
        return c.ExecuteScalar() is string raw?JsonSerializer.Deserialize<RevisionPayload>(raw):null;
    }
    bool RevisionAllowed(RevisionRow row,long generation){
        var old=row.Target.Old;
        return Control()==("simulation",generation)&&Dispatch().Mode==WorkMode.Auto&&!IsTransferOnly()&&
            CanRunScope("upload",old.Show)&&CanRunScope("preparation",old.Show)&&QuotaFor(SampleAccount)==null&&
            row.Proof!=null&&row.Target==row.Proof.Target&&row.Proof.Version==RevisionVersion(row.Target,row.Proof.Value,row.Proof.Digest,row.Proof.CoverDigest)&&row.State=="已确认"&&ConfiguredEncoder()==row.Proof.Encoder&&
            RevisionEligible(row.Target.Entry,row.Proof.Version);
    }
    internal bool RevisionMaySend(RevisionRow row,long generation,string attempt){
        var item=Submissions().SingleOrDefault(x=>x.Attempt==attempt);
        return item!=null&&item.State=="intent"&&item.Version==row.Proof?.Version&&ReviewPolicy.SameEpisode(item,row.Target.Old)
            &&RevisionRows().Contains(row)&&RevisionAllowed(row,generation);
    }
    void GuardRevisionIntent(string account,string show,int season,int episode,string version,long generation){
        if(!version.StartsWith("rev1-",StringComparison.Ordinal))return;
        var row=RevisionRows().SingleOrDefault(x=>x.Proof?.Version==version&&x.State=="已确认");
        if(row==null||!RevisionAllowed(row,generation)||(account,show,season,episode)!=(SampleAccount,row.Target.Old.Show,row.Target.Old.Season,row.Target.Old.Episode))
            throw new InvalidOperationException("修订确认已失效。");
    }
    IEnumerable<DispatchRow> RevisionPlan(DispatchSettings settings){
        foreach(var item in RevisionRows().Where(x=>x.State is "已确认" or "待补源" or "待回查")){
            var old=item.Target.Old;
            var state=item.Proof==null?null:Submissions().SingleOrDefault(x=>x.Version==item.Proof.Version)?.State;
            var reason=item.Proof==null?"待补源":state=="accepted"?"修订回读":
                item.State=="待回查"||state is "intent" or "unknown"?"待回账":
                settings.Mode!=WorkMode.Auto?"仅正常自动模式执行":
                state=="rejected"?"需人工核实":!RevisionAllowed(item,Control().Generation)?"暂停、限额或凭据待核":"已确认修订";
            yield return new(reason=="修订回读"?"修订回读":"模拟修订",item.Id,old.Show,old.Season,old.Episode,"补档",reason);
        }
    }
    void RevisionState(RevisionRow item,string state,string note,SubmissionRow? receipt=null)=>Atomic(()=>{
        if(!RevisionRows().Contains(item))return false;
        Exec("UPDATE revision_queue SET state=$0,note=$1,attempt=$2,bvid=$3,version=CASE WHEN $0='需重新预览' THEN NULL ELSE version END WHERE id=$4",
            state,note,receipt?.Attempt??"",receipt?.Bvid??"",item.Id);
        Event("REVISION_PROGRESS",$"#{item.Id} {state} {note}");
        return true;
    });
    bool ExactRevisionReceipt(Store remote,SubmissionRow row){
        var found=remote.FindFixtureReceipt(row.Account,row.Attempt);
        using var c=Cmd("SELECT accepted_at FROM offline_submissions WHERE attempt=$0 AND state='accepted'",row.Attempt);
        return found!=null&&found.Aid==row.Aid&&found.Bvid==row.Bvid&&
            OfflineSubmissionFlow.IsExactReceipt(found,row.Account,row.Attempt,SubmissionIntentAt(row.Attempt),DateTimeOffset.UtcNow)&&
            c.ExecuteScalar() as string==found.Completed.ToUniversalTime().ToString("O");
    }
    async Task ExecuteRevision(DispatchRow plan,long generation,CancellationToken token){
        var item=RevisionRows().SingleOrDefault(x=>x.Id==plan.TaskId);
        if(item?.Proof is not {} proof||item.State is not ("已确认" or "待回查"))return;
        var old=item.Target.Old;
        var path=db.DataSource+".simulated-platform.db";
        try{
            using var remote=new Store(path);
            if(!ExactRevisionReceipt(remote,old)){
                RevisionState(item,"需人工核实","原回执未匹配，未放行");return;
            }
            var row=Submissions().SingleOrDefault(x=>x.Version==proof.Version);
            if(row==null||row.State=="retry_ready"){
                if(!RevisionAllowed(item,generation)||item.State!="已确认")return;
                if(item.Target.Field=="封面"&&await PostCover.Verify(proof.Value,proof.Encoder,token)!=proof.CoverDigest){
                    RevisionState(item,"需重新预览","封面已变化，未提交");return;
                }
                IntakePath(proof.File);
                await MediaEngine.CheckSourceIdentity(proof.File,token);
                using var stream=File.OpenRead(proof.File);
                var hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
                if(hash!=proof.Digest){RevisionState(item,"需重新预览","文件指纹变化，未提交");return;}
                token.ThrowIfCancellationRequested();
                if(!RevisionAllowed(item,generation)||!RevisionRows().Contains(item))return;
                var flow=new SubmissionCoordinator(this,new RevisionFixture(this,item,path,generation));
                row=await flow.Execute(SampleAccount,old.Show,old.Season,old.Episode,proof.Version,generation,token);
            }
            if(row.State=="throttled")return;
            if(row.State!="accepted"){
                RevisionState(item,row.State is "intent" or "unknown"?"待回查":"需人工核实","未确认受理，不重复提交",row);return;
            }
            if(!ReviewPolicy.SameEpisode(row,old)||!ExactRevisionReceipt(remote,row)||remote.ReadRevisionPayload(row.Attempt)!=Payload(proof)){
                RevisionState(item,"需人工核实","修订回执或字段不一致",row);return;
            }
            Atomic(()=>{
                if(Control()!=("simulation",generation)||!RevisionRows().Contains(item)||token.IsCancellationRequested)return false;
                if(!ReviewHistory().Any(x=>x.Evidence.Receipt==row))
                    ReviewCore(new(row,null,"待审核回查",proof.Recipe,false,true,old.Attempt),true);
                Exec("UPDATE revision_queue SET state='回读一致',attempt=$0,bvid=$1,note='模拟受理，仍须核对审核结果' WHERE id=$2",row.Attempt,row.Bvid,item.Id);
                Event("REVISION_RECEIVED",old.Attempt+" → "+row.Attempt);return true;
            });
        }catch(OperationCanceledException) when(!token.IsCancellationRequested){}
        catch(Exception ex) when(ex is InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or FormatException){
            if(Control()!=("simulation",generation))return;
            var result=Submissions().SingleOrDefault(x=>x.Version==proof.Version);
            if(result==null&&ex is InvalidOperationException&&ex.Message.Contains("账号上传页忙"))return;
            RevisionState(item,result==null?"需重新预览":"需人工核实","请检查素材、占用或审核记录："+ex.GetType().Name,result);
        }
    }
}
