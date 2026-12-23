using System.Net;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public static class BangumiOnline {
    const int Limit=8*1024*1024;
    static readonly HttpClient Client=new(new SocketsHttpHandler {
        AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.All,
        ConnectTimeout=TimeSpan.FromSeconds(8),PooledConnectionLifetime=TimeSpan.FromMinutes(5)
    });

    // The fixed public listing receives no search, library or account data.
    public static async Task<BangumiEntry[]> FetchAsync(CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var ct=timeout.Token;
        using var request=new HttpRequestMessage(HttpMethod.Get,"https://api.bgm.tv/calendar");
        var version=typeof(BangumiOnline).Assembly.GetName().Version;
        request.Headers.UserAgent.ParseAdd($"XujiStudio/XujiDesktop ({version}; Windows)");
        request.Headers.Accept.ParseAdd("application/json");
        try{
            using var response=await Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK)
                throw new InvalidDataException(response.StatusCode==HttpStatusCode.TooManyRequests?
                    "Bangumi 请求频繁，请稍后刷新。":$"Bangumi 返回 HTTP {(int)response.StatusCode}，请稍后重试。");
            var content=response.Content;
            if(!string.Equals(content.Headers.ContentType?.MediaType,"application/json",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Bangumi 未返回 JSON 日历。");
            if(content.Headers.ContentLength is 0 or >Limit)throw new InvalidDataException("日历为空或超过 8 MiB。");
            await content.LoadIntoBufferAsync(Limit,ct).ConfigureAwait(false);
            var body=await content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            var text=new UTF8Encoding(false,true).GetString(body).TrimStart('\uFEFF');
            using var doc=JsonDocument.Parse(text,new JsonDocumentOptions{MaxDepth=30,AllowDuplicateProperties=false});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Array||root.GetArrayLength()!=7||
                !root.EnumerateArray().All(g=>g.GetProperty("items").ValueKind==JsonValueKind.Array)||
                !root.EnumerateArray().Select(g=>g.GetProperty("weekday").GetProperty("id").GetInt32()).Order().SequenceEqual(Enumerable.Range(1,7)))
                throw new InvalidDataException("Bangumi 未返回完整的一周日历。");
            var entries=BangumiCalendar.Parse(text);
            ct.ThrowIfCancellationRequested();
            return entries;
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){
            throw new TimeoutException("Bangumi 连接或读取超时，请稍后重试。");
        }catch(HttpRequestException e){
            throw new IOException("未能读取 Bangumi 日历，请检查网络或稍后重试。",e);
        }catch(Exception e)when(e is JsonException or InvalidOperationException or KeyNotFoundException or DecoderFallbackException or FormatException){
            throw new InvalidDataException("Bangumi 日历格式异常，未导入。",e);
        }
    }
}

public sealed partial class Store {
    public Dictionary<int,string> BangumiOwners(){
        InitBangumi();
        using var query=Cmd("SELECT subject,show_id FROM bangumi_binding");
        using var reader=query.ExecuteReader();
        var result=new Dictionary<int,string>();
        while(reader.Read())result.Add(reader.GetInt32(0),reader.GetString(1));
        return result;
    }

    // Only a user's explicit "追踪并搜索" choice can create a show. Never infer publication rights.
    public string TrackBangumi(BangumiEntry entry)=>Atomic(()=>{
        if(Control().Intent!="stopped")throw new InvalidOperationException("请先全部停止，再添加追番。");
        if(!BangumiEntries().Contains(entry))throw new InvalidOperationException("日历已变化，请刷新重选。");
        if(BangumiOwners().ContainsKey(entry.Id))throw new InvalidOperationException("条目已有归属，请刷新后打开对应番剧。");
        string id="BGM"+entry.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string title=CleanName(entry.Chinese==""?entry.Name:entry.Chinese);
        string[] aliases=entry.Name==""||entry.Name==title?[]:[CleanName(entry.Name)];
        var keys=new[]{title,entry.Name}.Select(SourceMatching.Normalize).Where(k=>k!="").ToHashSet();
        if(keys.Count==0)throw new InvalidOperationException("番名无有效字词，无法追踪。");
        foreach(var row in Shows()){
            if(IsOfflineSample(row))continue;
            if(string.Equals(row.Id,id,StringComparison.OrdinalIgnoreCase)||
               new[]{row.Site,row.Local}.Concat(AliasNames(row.Aliases)).Concat(AliasNames(row.Aliases,"localAliases"))
                  .Any(n=>keys.Contains(SourceMatching.Normalize(n))))
                throw new InvalidOperationException($"番库已有同名或同编号条目「{row.Site}」· {row.Id}，请先核对并关联，已移出条目须恢复。");
        }
        if(IsReviewBlocked(id)||IsShowRemoved(id))throw new InvalidOperationException("该番剧已移出或审核暂停，请先复核。");
        Exec("INSERT INTO shows(id,site,local,tracking,download,upload,aliases,season) VALUES($0,$1,$1,1,0,0,$2,'')",
            id,title,JsonSerializer.Serialize(new{aliases,localAliases=Array.Empty<string>()}));
        Event("LIBRARY_ADDED",id);
        BindBangumiCore(id,entry.Id);
        Event("PERMISSION",id+" tracking=True");
        return id;
    });
}
