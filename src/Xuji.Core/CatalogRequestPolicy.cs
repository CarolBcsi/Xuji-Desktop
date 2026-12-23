using System.Collections.Concurrent;

namespace Xuji.Core;

// Public metadata only. No cross-request cache of bodies, account data, media
// URLs or errors. Existing site holds and verification checks remain authoritative.
internal sealed class CatalogRequestPolicy(TimeProvider clock) {
    internal static readonly CatalogRequestPolicy Shared=new(TimeProvider.System);
    readonly record struct Query(Uri Url,string Profile,bool Json,string Referrer,string Mode);
    readonly ConcurrentDictionary<Query,Lazy<Task<string>>> running=new();
    readonly record struct Delay(int Failures,DateTimeOffset Until);
    readonly ConcurrentDictionary<string,Delay> waits=new(StringComparer.OrdinalIgnoreCase);
    internal int Active=>running.Count;
    static string Service(Uri uri)=>uri.IdnHost is "api.xifanacg.com" or "next.xifanacg.com"?"xifanacg.com":uri.IdnHost;
    internal int Remaining(Uri url){
        if(!waits.TryGetValue(Service(url),out var state))return 0;
        return (int)Math.Clamp(Math.Ceiling((state.Until-clock.GetUtcNow()).TotalSeconds),0,int.MaxValue);
    }
    internal void Check(Uri url){
        var seconds=Remaining(url);
        if(seconds>0)
            throw new InvalidDataException($"来源暂缓请求，约 {seconds} 秒后可复查。");
    }
    internal void Failed(Uri url,TimeSpan? requested=null){
        var now=clock.GetUtcNow();
        Delay Later(Delay previous){
            int n=now-previous.Until>TimeSpan.FromMinutes(10)?1:Math.Min(5,previous.Failures+1);
            var delay=TimeSpan.FromSeconds(5<<(n-1));
            if(requested>delay)delay=requested.Value;
            var until=delay>DateTimeOffset.MaxValue-now?DateTimeOffset.MaxValue:now+delay;
            return new(n,until>previous.Until?until:previous.Until);
        }
        waits.AddOrUpdate(Service(url),_=>Later(default),(_,previous)=>Later(previous));
    }
    internal void Observe(Uri url,HttpResponseMessage response){
        if(response.IsSuccessStatusCode){
            string key=Service(url);
            if(waits.TryGetValue(key,out var previous)&&previous.Until<=clock.GetUtcNow())
                waits.TryRemove(new KeyValuePair<string,Delay>(key,previous));
            return;
        }
        var retry=response.Headers.RetryAfter;
        if(retry!=null||(int)response.StatusCode is 408 or 429 or 500 or 502 or 503 or 504 or 522)
            Failed(url,retry?.Delta??(retry?.Date-clock.GetUtcNow()));
    }
    internal async Task<string> Read(HttpRequestMessage request,bool json,string profile,
        Func<Task<string>> read,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(request.Method!=HttpMethod.Get||request.Content!=null||request.RequestUri is not
            {Scheme:"https",IsDefaultPort:true,UserInfo.Length:0} url||
            request.Headers.Any(h=>!h.Key.Equals("Referer",StringComparison.OrdinalIgnoreCase)))
            return await read().ConfigureAwait(false);
        var key=new Query(url,profile,json,request.Headers.Referrer?.AbsoluteUri??"",SourceNetwork.Mode);
        var owner=new Lazy<Task<string>>(read);
        var current=running.GetOrAdd(key,owner);
        if(owner!=current){
            try{return await current.Value.WaitAsync(ct).ConfigureAwait(false);}
            catch(OperationCanceledException)when(!ct.IsCancellationRequested&&current.IsValueCreated&&current.Value.IsCanceled){
                // A shorter-lived caller stopped. A surviving caller may do its
                // own read, once, with its own transport and cancellation budget.
                running.TryRemove(new KeyValuePair<Query,Lazy<Task<string>>>(key,current));
                current=running.GetOrAdd(key,owner);
                if(owner!=current)return await current.Value.WaitAsync(ct).ConfigureAwait(false);
            }
        }
        try{return await owner.Value.ConfigureAwait(false);}
        finally{running.TryRemove(new KeyValuePair<Query,Lazy<Task<string>>>(key,owner));}
    }
}

// Only wrap the fixed public catalogue. Media downloads and calls that require
// a per-request watch guard never share responses with interactive lookups.
internal sealed class CatalogTransport(HttpMessageHandler inner,CatalogRequestPolicy policy):DelegatingHandler(inner) {
    internal CatalogRequestPolicy Policy=>policy;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var url=request.RequestUri!;
        policy.Check(url);
        HttpResponseMessage reply;
        try{reply=await base.SendAsync(request,ct).ConfigureAwait(false);}
        catch(Exception ex)when(!ct.IsCancellationRequested&&ex is HttpRequestException{StatusCode:null} or IOException or TimeoutException){
            policy.Failed(url);
            throw;
        }
        policy.Observe(url,reply);
        return reply;
    }
}

internal sealed class CatalogClient(HttpMessageHandler handler):HttpClient(handler){
    internal CatalogRequestPolicy? Policy{get;}=(handler as CatalogTransport)?.Policy;
}
