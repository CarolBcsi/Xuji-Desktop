namespace Xuji.Core;

// Media GETs may follow redirects. Cookies are recomputed for every hop and never copied across hosts.
internal sealed class MediaRedirects(HttpMessageHandler initial,bool publicProbe=false,bool isolated=false):DelegatingHandler(initial){
    readonly HttpMessageInvoker foreign=new(Store.FeedTransport());
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token){
        if(req.Method!=HttpMethod.Get||req.Content!=null||req.Headers.Authorization!=null)
            throw new InvalidDataException("仅允许无凭据的媒体 GET。");
        var origin=req.RequestUri!;
        var uri=origin;
        var seen=new HashSet<Uri>();
        for(int i=0;i<=5;i++){
            PlaybackLineBlocklist.Check(uri);
            HlsDownload.CheckAddress(uri);
            if(uri.Fragment!=""||!seen.Add(uri))throw new InvalidDataException("媒体地址跳转循环或含片段。");
            using var hop=new HttpRequestMessage(HttpMethod.Get,uri);
            foreach(var agent in req.Headers.UserAgent)hop.Headers.UserAgent.Add(agent);
            if(req.Headers.Referrer is {} referer)hop.Headers.Referrer=referer;
            hop.Headers.Range=req.Headers.Range;
            hop.Headers.IfRange=req.Headers.IfRange;
            if(!publicProbe){
                var cookie=SiteCookieStore.Header(uri);
                if(cookie.Length>0)hop.Headers.TryAddWithoutValidation("Cookie",cookie);
            }
            // Only an explicitly injected, anonymous test transport owns all simulated hops.
            var response=uri.IdnHost==origin.IdnHost||publicProbe&&isolated
                ?await base.SendAsync(hop,token).ConfigureAwait(false)
                :await foreign.SendAsync(hop,token).ConfigureAwait(false);
            if(response.RequestMessage?.RequestUri!=uri){
                response.Dispose();throw new InvalidDataException("媒体地址发生未核对的跳转。");
            }
            if((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))return response;
            using(response){
                if(response.Headers.Location is not {} location||!Uri.TryCreate(uri,location,out var next))
                    throw new InvalidDataException("媒体跳转缺少有效地址。");
                uri=next;
            }
        }
        throw new InvalidDataException("媒体跳转超过五次。");
    }
    protected override void Dispose(bool disposing){if(disposing)foreign.Dispose();base.Dispose(disposing);}
}
