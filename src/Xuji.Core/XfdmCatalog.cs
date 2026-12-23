namespace Xuji.Core;

public sealed partial class Store {
    // These read-only RPCs are POSTs. Do not replay a submitted body or treat an
    // empty connection close as a successful search miss, challenge or bad JSON.
    static async Task<HttpResponseMessage> SendXfdmHeaders(HttpClient client,HttpRequestMessage request,
        AnimeProfile profile,CancellationToken token){
        string? stage=request.RequestUri?.AbsoluteUri switch{
            "https://api.xifanacg.com/rest/v1/rpc/search_animes"=>"搜索",
            "https://api.xifanacg.com/rest/v1/rpc/get_anime_detail"=>"详情",
            _=>null
        };
        try{
            return await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        }catch(HttpRequestException e)when(stage!=null&&request.Method==HttpMethod.Post&&
            e.HttpRequestError==HttpRequestError.ResponseEnded&&e.StatusCode==null&&
            AnimeFlowProfiles.UpstreamLayouts.TryGetValue("xfdmnext",out var original)&&profile==original){
            token.ThrowIfCancellationRequested();
            throw new InvalidDataException($"稀饭{stage}连接在收到完整响应头前中断（ResponseEnded），本次未重试。");
        }
    }
}
