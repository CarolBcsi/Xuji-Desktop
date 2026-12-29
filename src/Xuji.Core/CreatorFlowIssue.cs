using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace Xuji.Core;

// Do not copy exception messages, response bodies, filenames or credentials
// into the event log. Fixed typed diagnostic codes supplement stage/location.
internal sealed record CreatorFlowIssue(string Stage,int Subject=0,int Episode=0) {
    internal string Where=>Stage+(Subject>0?$" · Bangumi {Subject}":"")+(Episode>0?$" · 第 {Episode} 集":"");
    internal string Code(Exception error)=>error switch{
        _ when NativeCreator.VerificationRequired(error)=>"verificationWait",
        _ when CreatorReadRecovery.DirectoryFailure(error) is {} read=>$"directory/{read.Code}",
        NativeTransferException transfer=>transfer.DiagnosticCode,
        SqliteException db=>$"SQLite {db.SqliteErrorCode}/{db.SqliteExtendedErrorCode}",
        System.Net.Sockets.SocketException socket=>$"Socket {socket.SocketErrorCode} ({socket.NativeErrorCode})",
        HttpRequestException http when http.StatusCode is {} status=>$"HTTP {(int)status}",
        HttpRequestException http=>http.HttpRequestError.ToString(),
        IOException io=>$"{io.GetType().Name} 0x{io.HResult:X8}",
        _=>error.GetType().Name
    };
    internal string Explain(Exception error){
        if(NativeCreator.VerificationRequired(error))return $"平台验证或限流（{NativeCreator.ResponseCode(error)}），稍后自动核对";
        if(MemberTitleIssue.Explain(error) is {} reason)return reason;
        if(error is NativeTransferException transfer)return transfer.SafeReason;
        if(CreatorReadRecovery.DirectoryFailure(error) is {} read)return $"{read.Page}读取未完成，平台返回 {read.Code}";
        if(NativeCreator.ResponseCode(error) is {} response)return $"平台返回 {response}";
        if(error is ArchiveRefreshRequiredException {Explanation.Length:>0} changed)return changed.Explanation;
        if(CreatorDirectory.Refreshable(error)&&error.InnerException is {} change&&
           CreatorDirectory.Refreshable(change)&&change.InnerException==null)
            return "核对期间目录分页或审核状态变化，已丢弃不完整数据";
        if(NativeCreator.LocalProxyRefused(error))return "本机代理未响应";
        if(error is PreSubmitInterruption)return "传输中断，尚未发送最终投稿请求";
        if(error is HttpRequestException {HttpRequestError:HttpRequestError.Unknown,StatusCode:null}&&CreatorReadRecovery.Temporary(error))
            return "网络请求未取得响应";
        if(error is EpisodeSynopsisException synopsis)return synopsis.SafeReason+"，视频尚未传输";
        if(WatchNetworkRecovery.Temporary(error))return error is TimeoutException or TaskCanceledException
            ?"连接超时":"网络连接中断";
        return error switch{
            SqliteException {SqliteErrorCode:5 or 6}=>"资料库正被占用",
            SqliteException=>"本机资料库未完成读写",
            UnauthorizedAccessException=>"没有文件访问权限",
            FileNotFoundException or DirectoryNotFoundException=>"文件或目录已移动",
            IOException io when (io.HResult&65535) is 32 or 33=>"文件正被其他任务占用",
            IOException io when (io.HResult&65535) is 80 or 183=>"同名文件已存在，未覆盖",
            IOException io when (io.HResult&65535) is 39 or 112=>"可用磁盘空间不足",
            System.Text.Json.JsonException=>"返回数据格式不完整",
            InvalidDataException=>"资料未通过核对",
            HttpRequestException=>"请求未完成",
            InvalidOperationException=>"操作条件已变化或任务冲突",
            IOException=>"读取或写入未完成",
            _=>"操作未完成"
        };
    }
    internal string Details(Exception error){
        var methods=new List<string>();
        for(var e=error;e!=null&&methods.Count<4;e=e.InnerException){
            var method=new StackTrace(e,false).GetFrames().Select(f=>f.GetMethod()).FirstOrDefault(m=>
                m?.DeclaringType?.Namespace is "Xuji.Core" or "Xuji.Desktop");
            if(method?.DeclaringType is not {} owner)continue;
            string name=owner.Name;
            int close=name.IndexOf('>');
            if(name.StartsWith('<')&&close>1&&owner.DeclaringType!=null)
                methods.Add(owner.DeclaringType.Name+"."+name[1..close]);
            else methods.Add(owner.Name+"."+method.Name);
        }
        var cause=error.InnerException==null||CreatorReadRecovery.DirectoryFailure(error)!=null?"":" / "+Code(error.InnerException);
        if(error.InnerException is HttpRequestException {InnerException:{} transport})cause+=" / "+Code(transport);
        var endpoint=NativeCreator.ResponseEndpoint(error)??CreatorReadRecovery.DirectoryFailure(error)?.Endpoint;
        var route=string.IsNullOrEmpty(endpoint)?"":" · API "+endpoint;
        return $"{Where}{route} · {Explain(error)} · {Code(error)}{cause} · {string.Join(" → ",methods)}".TrimEnd(' ','·');
    }
}
public sealed partial class Store {
    internal void NoteFocusedFallback(string reason)=>Event("NATIVE_FOCUSED_REFRESH",reason);
    internal void NoteDirectoryChanges(string summary)=>Event("NATIVE_DIRECTORY_CHANGES",summary);
    internal void NoteFocusedRead(int checkedPosts,int pending,int groups,int uploading,
        IReadOnlyDictionary<long,PendingReadReason>? reasons=null){
        var suffix=reasons is {Count:>0}?" · "+string.Join(" · ",reasons.Take(8).Select(x=>$"AID {x.Key} {x.Value}")):"";
        Event("NATIVE_FOCUSED_READ",$"{(uploading>0?$"上传 E{uploading} 时":"排片时")}核对稿件 {checkedPosts} · 待显示 {pending} · 合集 {groups}"+suffix);
    }
    internal void NoteRenderOrigin(LocalQueueEntry task,string reason)=>
        Event("NATIVE_ORIGIN_DEFERRED",$"Bangumi {task.Subject} · {task.Collection} E{task.Raw.Episode} · {reason}");
    internal void NoteReviewPreparation(NativeReview row,string state){
        string identity=$"{row.Collection} E{row.Episode} · AID {row.Aid} · {row.Action} · ";
        string detail=identity+state;
        using(var prior=Cmd("SELECT detail FROM events WHERE kind='NATIVE_REVIEW_RENDER' AND detail LIKE $0 ORDER BY id DESC LIMIT 1",identity+"%"))
        using(var reader=prior.ExecuteReader())
            if(reader.Read()&&reader.GetString(0)==detail)return;
        Event("NATIVE_REVIEW_RENDER",detail);
    }
    internal void RecordCreatorIssue(CreatorFlowIssue step,Exception error,bool deferred)=>
        Event(deferred?"CREATOR_DEFERRED":"CREATOR_PAUSE",step.Details(error));
}
