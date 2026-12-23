namespace Xuji.Core;

public sealed record SubmissionStep(long Id,string Time,string Stage,string Explanation);
public sealed record SubmissionHistory(SubmissionRow Identity,string Next,SubmissionStep[] Steps);

public sealed partial class Store {
    // Only show known markers tied to the selected attempt. Never reconstruct a
    // request body or infer that the remote service acted from a local marker.
    public SubmissionHistory SubmissionTrace(SubmissionRow selected){
        return Atomic(()=>{
            var row=Submissions().SingleOrDefault(x=>x.Attempt==selected.Attempt);
            if(row==null||row.Account!=selected.Account||row.Version!=selected.Version||
               row.Show!=selected.Show||row.Season!=selected.Season||row.Episode!=selected.Episode)
                throw new InvalidOperationException("原尝试已变化，重新选择后再查看。");
            var items=new List<SubmissionStep>();
            using var query=Cmd("""
                SELECT id,at,kind FROM events WHERE detail=$0
                  OR (kind='OFFLINE_SUBMISSION_REFUSED' AND substr(detail,1,length($0)+6)=$0||' code=')
                ORDER BY id
                """,row.Attempt);
            using var reader=query.ExecuteReader();
            while(reader.Read()){
                var (stage,detail)=reader.GetString(2) switch{
                    "OFFLINE_SUBMISSION_INTENT"=>("已记意图","本地已锁定此尝试；不能据此断定已发送。"),
                    "SUBMISSION_SEND_BOUNDARY"=>("准备提交","已完成最后检查。即使此处中断，也只查原尝试。"),
                    "SUBMISSION_RESPONSE"=>("收到响应","返回内容仍需核对账号、尝试、时间和双编号。"),
                    "OFFLINE_SUBMISSION_UNKNOWN"=>("结果未知","保留原尝试，不补投。"),
                    "SUBMISSION_LOOKUP"=>("开始回查","只读查询，不会再次提交。"),
                    "SUBMISSION_QUERY_EMPTY"=>("未命中","未找到回执不代表未受理。"),
                    "SUBMISSION_QUERY_AMBIGUOUS"=>("多条命中","不得任取一条补账。"),
                    "SUBMISSION_QUERY_RETURNED"=>("回查返回","仅凭唯一且完整的匹配回执入账。"),
                    "OFFLINE_SUBMISSION_ACCEPTED"=>("模拟受理","双编号已入账，尚不能证明公开。"),
                    "OFFLINE_SUBMISSION_REFUSED"=>("明确拒绝","不得把拒绝或限额记录算成受理。"),
                    _=>("","")
                };
                if(stage.Length==0)continue;
                var time=DateTimeOffset.TryParse(reader.GetString(1),out var t)
                    ?t.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss"):"时间未知";
                items.Add(new(reader.GetInt64(0),time,stage,detail));
            }
            var next=row.State switch{
                "accepted"=>"模拟受理日："+row.AcceptedDay+"。请继续核对回读及审核，勿重复提交。",
                "throttled"=>"当前受额度限制，先核验额度状态。",
                "rejected"=>"本次已拒绝，请先核实原因。",
                "retry_ready"=>"已有明确拒绝依据并已获准重试，仍需复查权限与队列状态。",
                _=>"结果未定，只能回查。在「待核实回执」查看下一次查询安排。"
            };
            return new SubmissionHistory(row,next,items.ToArray());
        });
    }
}
