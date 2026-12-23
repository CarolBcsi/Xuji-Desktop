using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Xuji.Core;

// Create returns the official ARC_BASE list-only client. No WebView login/session material.
// https://open.bilibili.com/doc/4/8673959e-f7bb-56e6-6e68-d225f971b81b
public static partial class CreatorOpenClient {
    const string Origin="https://member.bilibili.com/";
    const string Path="arcopen/fn/archive/viewlist";

    public static HttpClient Create(string clientId,string appSecret,string accessToken){
        CheckInputs(clientId,appSecret,accessToken);
        return new HttpClient(new ListHandler(clientId,appSecret,accessToken)){
            BaseAddress=new Uri(Origin),Timeout=TimeSpan.FromSeconds(25)
        };
    }
    static void CheckInputs(string clientId,string appSecret,string accessToken){
        static bool Valid(string? value,int length)=>!string.IsNullOrEmpty(value)&&
            value.Length<=length&&value.All(c=>c is >= '!' and <= '~');
        if(!Valid(clientId,256)||!Valid(appSecret,1024)||!Valid(accessToken,4096))
            throw new ArgumentException("请核对开放平台应用信息与已授权的访问令牌，不能包含空白或换行。");
    }

    // Do not forward caller-supplied headers or an arbitrary request target to the signed transport.
    static Uri Target(HttpRequestMessage request){
        if(request.Method==HttpMethod.Get&&request.Content==null&&request.RequestUri is {IsAbsoluteUri:true} uri){
            const string prefix=Origin+Path+"?pn=";
            const string suffix="&ps=50&status=all";
            var url=uri.AbsoluteUri;
            if(url.Length>prefix.Length+suffix.Length&&url.StartsWith(prefix,StringComparison.Ordinal)&&
                url.EndsWith(suffix,StringComparison.Ordinal)&&
                int.TryParse(url.AsSpan(prefix.Length,url.Length-prefix.Length-suffix.Length),
                    NumberStyles.None,CultureInfo.InvariantCulture,out int page)&&page is >=1 and <=200000)
                return new Uri(prefix+page.ToString(CultureInfo.InvariantCulture)+suffix);
        }
        throw new InvalidOperationException("此连接仅支持按页读取全部状态的视频稿件列表。");
    }

    sealed partial class ListHandler : HttpMessageHandler {
        readonly HttpMessageInvoker transport;
        static SocketsHttpHandler Connection()=>new(){
            AllowAutoRedirect=false,UseCookies=false,Credentials=null,
            AutomaticDecompression=DecompressionMethods.All,ConnectTimeout=TimeSpan.FromSeconds(10),
            MaxResponseHeadersLength=32
        };
        readonly string id;
        readonly byte[] key;
        string? token;
        public ListHandler(string clientId,string appSecret,string accessToken,HttpMessageHandler? offline=null){
            transport=new(offline??Connection(),disposeHandler:offline==null);
            id=clientId;
            key=Encoding.UTF8.GetBytes(appSecret);
            token=accessToken;
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            using var signed=new HttpRequestMessage(HttpMethod.Get,Target(request));
            Sign(signed,"d41d8cd98f00b204e9800998ecf8427e");
            try{
                var response=await transport.SendAsync(signed,ct).ConfigureAwait(false);
                try{
                    response.RequestMessage=request;
                    if(Inspect!=null&&response.StatusCode==HttpStatusCode.OK){
                        await response.Content.LoadIntoBufferAsync(4*1024*1024,ct).ConfigureAwait(false);
                        Inspect(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
                    }
                    return response;
                }catch{response.Dispose();throw;}
            }finally{signed.Headers.Clear();}
        }
        internal Action<byte[]>? Inspect{get;init;}
        void Sign(HttpRequestMessage signed,string digest){
            signed.Headers.Add("Accept","application/json");
            KeyValuePair<string,string>[] fields=[
                new("x-bili-accesskeyid",id),
                new("x-bili-content-md5",digest),
                new("x-bili-signature-method","HMAC-SHA256"),
                new("x-bili-signature-nonce",Guid.NewGuid().ToString("D")),
                new("x-bili-signature-version","2.0"),
                new("x-bili-timestamp",DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture))
            ];
            foreach(var field in fields)signed.Headers.Add(field.Key,field.Value);
            var data=Encoding.UTF8.GetBytes(string.Join("\n",fields.Select(x=>x.Key+":"+x.Value)));
            lock(key){
                ObjectDisposedException.ThrowIf(token==null,this);
                signed.Headers.Add("Access-Token",token);
                signed.Headers.Add("Authorization",Convert.ToHexStringLower(HMACSHA256.HashData(key,data)));
            }
        }
        protected override void Dispose(bool disposing){
            if(disposing){
                lock(key){
                    token=null;
                    CryptographicOperations.ZeroMemory(key);
                }
                transport.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
