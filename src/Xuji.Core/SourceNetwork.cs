using System.Collections.Concurrent;
using System.Net;
namespace Xuji.Core;

internal sealed class SourceNetwork:HttpMessageHandler {
    static string Setting=>Path.Combine(RuntimePaths.Data,"source-network.txt");
    internal static string Mode{
        get{
            try{
                if(!File.Exists(Setting))return "自动";
                MediaEngine.RejectLinks(Setting);
                var value=File.ReadAllText(Setting);
                if(value is "自动" or "直连" or "系统代理")return value;
            }
            catch(IOException){}catch(UnauthorizedAccessException){}
            return "系统代理";
        }
        set{
            if(value is not ("自动" or "系统代理" or "直连"))throw new ArgumentException();
            MediaEngine.RejectLinks(Setting);Directory.CreateDirectory(RuntimePaths.Data);
            var tmp=Setting+"."+Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp,value);File.Move(tmp,Setting,true);Preferred.Clear();
        }
    }
    static string ParallelismPath=>Path.Combine(RuntimePaths.Data,"source-parallelism.txt");
    internal static int SegmentParallelism{
        get{
            try{
                if(!File.Exists(ParallelismPath))return 4;
                MediaEngine.RejectLinks(ParallelismPath);
                if(new FileInfo(ParallelismPath).Length==1&&File.ReadAllText(ParallelismPath) is [var digit]&&digit is >= '1' and <= '4')
                    return digit-'0';
            }catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException){}
            return 1;
        }
        set{
            if(value is <1 or >4)throw new ArgumentOutOfRangeException(nameof(value));
            var file=ParallelismPath;
            MediaEngine.RejectLinks(file);Directory.CreateDirectory(RuntimePaths.Data);
            var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            bool owned=false;
            try{
                using(var data=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    owned=true;data.WriteByte((byte)('0'+value));
                }
                File.Move(tmp,file,true);owned=false;
            }finally{if(owned){MediaEngine.RejectLinks(tmp);File.Delete(tmp);}}
        }
    }
    static readonly ConcurrentDictionary<string,(bool Direct,long Until)> Preferred=new();
    readonly HttpMessageInvoker system,direct;
    internal SourceNetwork(bool catalog=false):this(Build(true,catalog),Build(false,catalog)){}
    // A manual review allows just one lookup. Never switch routes on failure.
    internal static HttpMessageHandler SingleCatalogRequest()=>Build(Mode!="直连",true);
    internal SourceNetwork(HttpMessageHandler proxy,HttpMessageHandler plain){
        system=new(proxy);direct=new(plain);
    }
    static SocketsHttpHandler Build(bool proxy,bool catalog)=>new(){
        AllowAutoRedirect=false,UseCookies=false,Credentials=null,UseProxy=proxy,
        AutomaticDecompression=catalog?DecompressionMethods.All:DecompressionMethods.None,
        ConnectTimeout=TimeSpan.FromSeconds(catalog?4:10),MaxResponseHeadersLength=32,
        MaxConnectionsPerServer=4,PooledConnectionLifetime=TimeSpan.FromMinutes(5)
    };
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        var mode=Mode;
        var host=request.RequestUri!.IdnHost;
        bool auto=mode=="自动"&&request.Method==HttpMethod.Get&&request.Content==null&&
            request.Headers.Authorization==null&&!request.Headers.Contains("Cookie")&&request.RequestUri.Scheme=="https";
        bool first=mode=="直连"||auto&&Preferred.TryGetValue(host,out var prior)&&prior.Until>Environment.TickCount64&&prior.Direct;
        HttpMessageInvoker Route(bool plain)=>plain?direct:system;
        void Remember(bool plain,HttpResponseMessage response){
            if(auto&&response.IsSuccessStatusCode)Preferred[host]=(plain,Environment.TickCount64+600000);
        }
        try{
            var response=await Route(first).SendAsync(request,ct).ConfigureAwait(false);
            if(!auto||(int)response.StatusCode is not (502 or 503 or 504 or 522)||response.Headers.RetryAfter!=null){
                Remember(first,response);return response;
            }
            response.Dispose();
        }catch(HttpRequestException e)when(auto&&!ct.IsCancellationRequested&&e.StatusCode==null&&
            e.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.ProxyTunnelError){}
        catch(OperationCanceledException)when(auto&&!ct.IsCancellationRequested){}
        ct.ThrowIfCancellationRequested();
        using var retry=new HttpRequestMessage(HttpMethod.Get,request.RequestUri){Version=request.Version,VersionPolicy=request.VersionPolicy};
        foreach(var header in request.Headers)retry.Headers.TryAddWithoutValidation(header.Key,header.Value);
        var next=await Route(!first).SendAsync(retry,ct).ConfigureAwait(false);
        Remember(!first,next);
        return next;
    }
    protected override void Dispose(bool disposing){if(disposing){system.Dispose();direct.Dispose();}base.Dispose(disposing);}
}
