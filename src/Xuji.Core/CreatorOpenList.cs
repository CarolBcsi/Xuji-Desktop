using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Xuji.Core;

public sealed record CreatorOpenVideo(string ResourceId,string Title,string Bvid,long? Aid,
    int? State,string Status,string Reason,long Created,int? Duration);

// ARC_BASE / 查询用户视频稿件列表. Caller owns the authorized, non-redirecting client.
// No browser session, account secrets, or media links are accepted or persisted here.
public static class CreatorOpenList {
    const int PageSize=50, MaxBytes=4*1024*1024;
    const string Endpoint="https://member.bilibili.com/arcopen/fn/archive/viewlist";
    sealed record Batch(int Total,int Size,CreatorOpenVideo[] Rows);

    // A list alone does not prove collection membership, account identity, or permission
    // to post. Unknown/empty results must not be used as clearance for a new upload.
    public static async Task<CreatorOpenVideo[]> ReadAsync(HttpClient client,
        IProgress<string>? progress=null,CancellationToken token=default){
        ArgumentNullException.ThrowIfNull(client);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(20));
        var ct=timeout.Token;
        try{
            ct.ThrowIfCancellationRequested();
            progress?.Report("读取全部状态稿件 · 第 1 页");
            var first=await Fetch(client,1,ct).ConfigureAwait(false);
            int pages=Math.Max(1,(first.Total+first.Size-1)/first.Size);
            var rows=new List<CreatorOpenVideo>(first.Total);
            var ids=new HashSet<string>(StringComparer.Ordinal);
            var bvids=new HashSet<string>(StringComparer.Ordinal);
            var aids=new HashSet<long>();
            void Check(Batch batch){
                if(batch.Total!=first.Total||batch.Size!=first.Size)
                    throw new InvalidDataException("分页总数或页容量发生变化，请重新同步。");
            }
            for(int n=1;n<=pages;n++){
                ct.ThrowIfCancellationRequested();
                if(n>1)progress?.Report($"正在获取稿件 · 第 {n}/{pages} 页");
                var page=n==1?first:await Fetch(client,n,ct).ConfigureAwait(false);
                Check(page);
                foreach(var row in page.Rows){
                    if(!ids.Add(row.ResourceId)||row.Bvid!=""&&!bvids.Add(row.Bvid)||
                       row.Aid is {} aid&&!aids.Add(aid))
                        throw new InvalidDataException("稿件编号重复或分页重叠，本次结果未采用。");
                    rows.Add(row);
                }
            }
            if(rows.Count!=first.Total)throw new InvalidDataException("实际稿件数与声明总数不符。");
            // There is no snapshot cursor. A second pass checks even middle-page
            // edits that do not affect the total or the first/last archive.
            if(pages>1)for(int n=1;n<=pages;n++){
                ct.ThrowIfCancellationRequested();
                progress?.Report($"核对分页变化 · 第 {n}/{pages} 页");
                var page=await Fetch(client,n,ct).ConfigureAwait(false);
                Check(page);
                for(int i=0;i<page.Rows.Length;i++)
                    if(rows[(n-1)*first.Size+i]!=page.Rows[i])
                        throw new InvalidDataException("读取期间稿件或排序发生变化，未合并不同批次。");
            }
            ct.ThrowIfCancellationRequested();
            return rows.ToArray();
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){
            throw new TimeoutException("读取稿件超时，本次结果未采用。");
        }catch(HttpRequestException){
            throw new IOException("稿件列表请求失败，或单页超过 4 MiB，请检查网络。");
        }catch(Exception e)when(e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException){
            throw new InvalidDataException("稿件列表字段或格式不符合开放平台约定。");
        }
    }

    static async Task<Batch> Fetch(HttpClient client,int page,CancellationToken token){
        var url=new Uri(FormattableString.Invariant($"{Endpoint}?pn={page}&ps={PageSize}&status=all"));
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.Accept.ParseAdd("application/json");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token)
            .ConfigureAwait(false);
        if(response.RequestMessage?.RequestUri is {} actual&&actual!=url)
            throw new InvalidDataException("稿件查询地址变化，本次读取已停止。");
        if(response.StatusCode!=HttpStatusCode.OK)
            throw new InvalidDataException($"稿件列表第 {page} 页 HTTP {(int)response.StatusCode}，已停止读取。");
        var body=response.Content;
        if(body.Headers.ContentLength is 0 or >MaxBytes||body.Headers.ContentRange!=null||
           !string.Equals(body.Headers.ContentType?.MediaType,"application/json",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("稿件列表响应非完整 JSON，或超过 4 MiB。");
        await body.LoadIntoBufferAsync(MaxBytes,deadline.Token).ConfigureAwait(false);
        var bytes=await body.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false);
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=24,AllowDuplicateProperties=false});
        var root=doc.RootElement;
        int code=root.GetProperty("code").GetInt32();
        if(code!=0)throw new InvalidDataException($"稿件查询未通过（平台代码 {code}），未读取后续页。");
        var data=root.GetProperty("data");
        var header=data.GetProperty("page");
        int number=header.GetProperty("pn").GetInt32(),size=header.GetProperty("ps").GetInt32(),
            total=header.GetProperty("total").GetInt32();
        if(number!=page||size is <1 or >PageSize||total is <0 or >ArchiveCapture.MaxRows)
            throw new InvalidDataException("稿件分页范围错误，未采用本次结果。");
        var list=data.GetProperty("list");
        if(list.GetArrayLength()!=Math.Min(size,total-(page-1)*size))
            throw new InvalidDataException($"稿件第 {page} 页缺行或多行，未采用本次结果。");
        return new(total,size,list.EnumerateArray().Select(ParseVideo).ToArray());
    }

    static JsonElement Field(JsonElement obj,string name)=>
        obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(name,out var value)?value:default;
    static string Text(JsonElement obj,string key,int limit){
        var value=Field(obj,key);
        var text=value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined?"":value.GetString()!.Trim();
        if(text.Length>limit||text.Contains('\0'))throw new InvalidDataException("稿件字段异常。");
        return text;
    }
    static int? OptionalInt(JsonElement obj,string key){
        var value=Field(obj,key);
        return value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined?null:value.GetInt32();
    }
    static bool IsBvid(string id)=>id.Length==12&&id.StartsWith("BV",StringComparison.Ordinal)
        &&id.All(char.IsAsciiLetterOrDigit);
    static CreatorOpenVideo ParseVideo(JsonElement obj){
        var id=Text(obj,"resource_id",128);
        var title=Text(obj,"title",512);
        if(id==""||id.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c))||title==""||title.Any(char.IsControl))
            throw new InvalidDataException("存在无法辨识的稿件编号或标题。");
        var review=Field(obj,"addit_info");
        var state=OptionalInt(review,"state");
        var status=Text(review,"state_desc",256);
        if(status=="")status=state switch{0=>"开放浏览",null=>"状态待核",_=>$"待核（{state}）"};
        var reason=Text(review,"reject_reason",4096);
        var date=Field(obj,"ctime");
        long created=date.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined?0:date.GetInt64();
        var info=Field(obj,"video_info");
        var duration=OptionalInt(info,"duration");
        if(created is <0 or >253402300799||duration<0)throw new InvalidDataException("稿件时间或时长异常。");
        string bv=IsBvid(id)?id:"";
        long? aid=null;
        void CheckBv(string value){
            if(!IsBvid(value)||bv!=""&&bv!=value)throw new InvalidDataException("播放页编号与稿件不一致。");
            bv=value;
        }
        // Parse identifiers only. Never follow a server-supplied URL or convert CID to AID.
        if(Uri.TryCreate(Text(info,"share_url",4096),UriKind.Absolute,out var share)&&
           share.Host=="www.bilibili.com"&&share.AbsolutePath.StartsWith("/video/BV",StringComparison.Ordinal))
            CheckBv(share.AbsolutePath[7..].TrimEnd('/'));
        var frame=Text(info,"iframe_url",4096);
        if(frame.StartsWith("player.bilibili.com/",StringComparison.Ordinal))frame="https://"+frame;
        if(frame.StartsWith("//",StringComparison.Ordinal))frame="https:"+frame;
        if(Uri.TryCreate(frame,UriKind.Absolute,out var player)&&player.Scheme is "https" or "http"&&
           player.IsDefaultPort&&player.UserInfo==""&&player.Host=="player.bilibili.com"&&player.AbsolutePath=="/player.html"){
            var parts=player.Query.TrimStart('?').Split('&');
            var bvParts=parts.Where(p=>p.StartsWith("bvid=",StringComparison.Ordinal)).ToArray();
            var aidParts=parts.Where(p=>p.StartsWith("aid=",StringComparison.Ordinal)).ToArray();
            if(bvParts.Length>1||aidParts.Length>1)throw new InvalidDataException("播放页编号重复。");
            if(bvParts.Length==1){
                CheckBv(bvParts[0][5..]);
                if(aidParts.Length==1&&ArchiveCapture.Id(aidParts[0][4..]))
                    aid=long.Parse(aidParts[0][4..],CultureInfo.InvariantCulture);
            }
        }
        return new(id,title,bv,aid,state,status,reason,created,duration);
    }
}
