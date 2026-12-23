using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

public static partial class CreatorOpenClient {
    // Official ARC_BASE / 视频稿件删除. Never convert a local identifier into a resource_id.
    // https://open.bilibili.com/doc/4/23d78390-4119-1e5f-2bbe-b45bd5cecdb0
    internal static Task<string[]> DeleteLockedAsync(string clientId,string appSecret,string accessToken,
        ArchiveRemoval[] targets,long uid,CreatorDirectory snapshot,Action guard,IProgress<string>? progress,CancellationToken ct)=>
        RemoveBatch(clientId,appSecret,accessToken,targets,uid,snapshot,guard,progress,ct,null,true);
    internal static Task<string[]> DeleteSelectedAsync(string clientId,string appSecret,string accessToken,
        ArchiveRemoval[] targets,long uid,CreatorDirectory snapshot,Action guard,IProgress<string>? progress,CancellationToken ct)=>
        RemoveBatch(clientId,appSecret,accessToken,targets,uid,snapshot,guard,progress,ct,null,false);

    internal static Task<string[]> CheckLockedOffline(HttpMessageHandler mock,ArchiveRemoval[] targets,long uid,
        CreatorDirectory snapshot,Action guard,CancellationToken ct=default,bool lockedOnly=true){
        ArgumentNullException.ThrowIfNull(mock);
        return RemoveBatch("offline-client","offline-secret","offline-access",targets,uid,snapshot,guard,null,ct,mock,lockedOnly);
    }

    static async Task<string[]> RemoveBatch(string clientId,string appSecret,string accessToken,ArchiveRemoval[] targets,
        long uid,CreatorDirectory snapshot,Action guard,IProgress<string>? progress,CancellationToken ct,HttpMessageHandler? offline,bool lockedOnly){
        if(targets==null||targets.Length==0)return [];
        var selected=targets.ToArray();
        var results=Enumerable.Repeat("未轮到：前项未完成，已停止本批操作。",selected.Length).ToArray();
        int i=0;
        bool sent=false;
        string failure="未提交：请先填写已获授权的开放平台应用信息和访问令牌。";
        void Check(){
            ct.ThrowIfCancellationRequested();
            guard();
            ct.ThrowIfCancellationRequested();
            var age=DateTimeOffset.UtcNow-snapshot.Captured;
            if(age<TimeSpan.Zero||age>TimeSpan.FromMinutes(40)||!targets.SequenceEqual(selected)||
               !ArchiveRemoval.MatchesBatch(selected,uid,snapshot))throw new InvalidDataException();
        }
        try{
            CheckInputs(clientId,appSecret,accessToken);
            failure=lockedOnly?"未提交：仅支持同一账号下明确锁定且编号唯一的所选稿件，请重新同步。":
                "未提交：账号或稿件编号不一致，或开放平台暂不支持核对该状态。";
            Check();
            if(uid>9007199254740991||selected.Any(t=>lockedOnly&&t.Row.State!=-4||t.Row.Aid is not (>0 and <=9007199254740991)||
                !SameState(t.Row,t.Row.State,t.Row.Status)||t.Row.Title.Any(char.IsControl)))throw new InvalidDataException();
            var expected=selected.ToDictionary(x=>x.Row.Bvid,x=>x.Row,StringComparer.Ordinal);
            var verifiedIds=new HashSet<string>(StringComparer.Ordinal);
            using var handler=new ListHandler(clientId,appSecret,accessToken,offline){
                Inspect=bytes=>InspectOpenRows(bytes,uid,expected,lockedOnly?null:verifiedIds)
            };
            using var client=new HttpClient(handler,false){Timeout=TimeSpan.FromSeconds(25)};
            var ids=new Dictionary<string,string>(StringComparer.Ordinal);
            for(;i<selected.Length;i++){
                failure="未提交：账号、选择或本次授权已经变化。";
                Check();
                progress?.Report($"核对授权目录和所选稿件状态 · 第 {i+1}/{selected.Length} 条");
                failure="未提交：开放平台授权、稿件状态或编号未核实，请检查权限和目录。";
                verifiedIds.Clear();
                var live=await CreatorOpenList.ReadAsync(client,progress,ct);
                failure="未提交：授权账号的稿件编号、标题或状态不一致，或平台未提供该状态的完整信息。";
                foreach(var t in selected.Skip(i)){
                    var row=t.Row;
                    var v=live.SingleOrDefault(v=>v.Bvid==row.Bvid||v.Aid==row.Aid);
                    if(v==null||v.Bvid!=row.Bvid||v.Aid!=null&&v.Aid!=row.Aid||v.Title!=row.Title||
                        !SameState(row,v.State,v.Status)||!lockedOnly&&v.Aid==null&&!verifiedIds.Contains(v.ResourceId)||
                        string.IsNullOrWhiteSpace(v.ResourceId)||
                        row.ResourceId!=""&&v.ResourceId!=row.ResourceId||
                        ids.TryGetValue(row.Bvid,out var prior)&&v.ResourceId!=prior)
                        throw new InvalidDataException();
                    ids[row.Bvid]=v.ResourceId;
                }
                failure="未提交：账号、选择或本次授权已经变化。";
                progress?.Report($"提交所选稿件 · 第 {i+1}/{selected.Length} 条");
                Check();
                var outcome=await handler.Remove(ids[selected[i].Row.Bvid],()=>sent=true,ct);
                results[i]=outcome;
                if(!outcome.StartsWith("已受理",StringComparison.Ordinal))break;
                sent=false;
            }
        }catch(Exception ex)when(ex is not OutOfMemoryException){
            results[i]=sent?"结果未明：删除请求可能已发出，请回查，勿重复提交。":
                ct.IsCancellationRequested?"未提交：本次操作已取消。":failure;
        }
        return results;
    }
    static bool LockLabel(string text)=>text.Trim().TrimEnd('。') is "已锁定" or "锁定" or "被锁定" or "已被锁定"
        or "稿件已锁定" or "稿件锁定" or "稿件被锁定" or "稿件已被锁定";
    static bool SameState(NativeArchiveItem row,int? state,string status){
        if(row.State!=state)return false;
        string value=status.Trim().TrimEnd('。');
        return state switch{
            -4=>LockLabel(value),
            -2=>value is "退回" or "被退回" or "已退回" or "已被退回" or "审核退回" or "审核未通过" or "稿件退回" or "稿件已退回",
            0 when NativeReview.TrafficAffected(0,row.Reason)=>value is "公开限流" or "稿件流量受影响" or "稿件流量受到影响",
            0=>value is "公开" or "已公开" or "开放浏览" or "已开放浏览" or "已发布",
            -50=>value is "仅自见" or "仅自己可见",
            -30=>value=="审核中",
            -60=>value=="转码中",
            -6=>value=="处理中",
            _=>false
        };
    }

    // The list projection permits optional IDs. Do not silently drop an additional
    // contradictory identifier when the same response authorizes a removal.
    static void InspectOpenRows(byte[] bytes,long uid,Dictionary<string,NativeArchiveItem> expected,HashSet<string>? verified){
        using var json=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false});
        var data=json.RootElement.GetProperty("data");
        static void Require(JsonElement value,string key,string id){
            if(value.TryGetProperty(key,out var field)&&field.ToString()!=id)throw new InvalidDataException();
        }
        void Owner(JsonElement row){
            var id=uid.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Require(row,"mid",id);Require(row,"uid",id);
        }
        Owner(data);
        foreach(var row in data.GetProperty("list").EnumerateArray()){
            Owner(row);
            var id=row.GetProperty("resource_id").GetString()!;
            if(id!=id.Trim())throw new InvalidDataException();
            var title=row.GetProperty("title").GetString();
            if(!expected.TryGetValue(id,out var value))value=expected.Values.FirstOrDefault(r=>r.Title==title);
            if(value==null)continue;
            if(value.Title!=title)throw new InvalidDataException();
            if(verified!=null&&string.IsNullOrWhiteSpace(row.GetProperty("addit_info").GetProperty("state_desc").GetString()))
                throw new InvalidDataException();
            void Match(JsonElement obj){
                Require(obj,"aid",value.Aid!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Require(obj,"bvid",value.Bvid);
                if(obj.TryGetProperty("aid",out _))verified?.Add(id);
            }
            Match(row);
            if(row.TryGetProperty("video_info",out var info)&&info.ValueKind==JsonValueKind.Object){
                Match(info);
                if(info.TryGetProperty("iframe_url",out var frame)&&frame.ValueKind==JsonValueKind.String){
                    var query=frame.GetString()!.Split('?',2);
                    if(query.Length==2){
                        var args=System.Web.HttpUtility.ParseQueryString(query[1].Split('#',2)[0]);
                        if(args.GetValues("aid") is {} aid&&(aid.Length!=1||aid[0]!=value.Aid!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))||
                           args.GetValues("bvid") is {} bv&&(bv.Length!=1||bv[0]!=value.Bvid))throw new InvalidDataException();
                    }
                }
            }
        }
    }
    sealed partial class ListHandler {
        internal async Task<string> Remove(string resource,Action sending,CancellationToken ct){
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(25));
            var token=deadline.Token;
            var bytes=JsonSerializer.SerializeToUtf8Bytes(new{resource_id=resource});
            using var request=new HttpRequestMessage(HttpMethod.Post,Origin+"arcopen/fn/archive/delete"){
                Content=new ByteArrayContent(bytes),Version=HttpVersion.Version11,VersionPolicy=HttpVersionPolicy.RequestVersionExact
            };
            request.Headers.ConnectionClose=true;
            request.Content.Headers.ContentType=new("application/json");
            Sign(request,Convert.ToHexStringLower(MD5.HashData(bytes)));
            try{
                token.ThrowIfCancellationRequested();sending();
                using var response=await transport.SendAsync(request,token).ConfigureAwait(false);
                if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    return "平台拒绝：未取得本次删除授权。";
                if(response.StatusCode!=HttpStatusCode.OK||response.Content.Headers.ContentRange!=null||
                    !string.Equals(response.Content.Headers.ContentType?.MediaType,"application/json",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                await response.Content.LoadIntoBufferAsync(65536,token).ConfigureAwait(false);
                using var result=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false),
                    new JsonDocumentOptions{AllowDuplicateProperties=false});
                return result.RootElement.GetProperty("code").GetInt32()==0?
                    "已受理：等待重新读取账号目录和合集。":"平台拒绝：请求未获批准，请在创作中心核对。";
            }finally{request.Headers.Clear();}
        }
    }
}
