using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed record AniChItem(long Id,string Title,long Episode);
public sealed record AniChLine(string Caption,string Url,string Source,long Episode,string Type="",int Sort=0){
    public string WorkTitle{get;init;}="";
    public int LineIndex{get;init;}
    internal string SubtitleLabel()=>EpisodeFile.Version("",Caption+" "+Source+" "+Type);
    internal static AniChLine[] ForEpisode(IEnumerable<AniChLine> lines,long number){
        // LineIndex participates in saved receipts. Assign it in historical upstream
        // sort order before moving lines for presentation or excluding blocked routes.
        return lines.Where(x=>x.Episode==0||x.Episode==number).OrderBy(x=>x.Sort)
            .Select((x,i)=>x with{LineIndex=i+1})
            .Where(x=>!PlaybackLineBlocklist.Listed("AniCh",x.Caption)&&
                !PlaybackLineBlocklist.Listed("AniCh",x.Source)&&!PlaybackLineBlocklist.Listed(x.Media))
            .OrderBy(x=>x.SubtitleLabel() switch{
                "简中字幕"=>0,"简繁字幕"=>1,"繁中字幕"=>2,"字幕待核"=>3,_=>4
            }).ToArray();
    }
    public Uri? Media{get{
        var decoded=AniChClient.DecodeUrl(Url);
        return Uri.TryCreate(decoded,UriKind.Absolute,out var uri)&&uri.Scheme=="https"?uri:null;
    }}
}
public sealed record AniChEpisode(long Number,double Seconds,string Title);
public sealed record AniChLogin(bool Ok,string Message,string Token,string User);

// Wire helpers for the public client's request and response envelopes only.
static class Proto {
    public static byte[] Strings(params (int Field,string Value)[] fields){
        var output=new List<byte>();
        foreach(var (field,value) in fields){
            var bytes=Encoding.UTF8.GetBytes(value);
            output.Add((byte)(field<<3|2));
            Varint(output,(uint)bytes.Length);
            output.AddRange(bytes);
        }
        return output.ToArray();
    }
    static void Varint(List<byte> output,uint value){
        while(value>=0x80){output.Add((byte)(value|0x80));value>>=7;}
        output.Add((byte)value);
    }
    public static IEnumerable<(int Field,int Wire,uint Number,byte[] Bytes)> Read(byte[] b){
        int i=0;
        while(i<b.Length){
            uint key=0;int shift=0;
            while(true){if(i>=b.Length)yield break;byte x=b[i++];key|=(uint)(x&0x7f)<<shift;shift+=7;if(x<0x80)break;}
            int field=(int)(key>>3),wire=(int)(key&7);
            if(field<=0)yield break;
            if(wire==0){
                uint value=0;shift=0;
                while(true){if(i>=b.Length)yield break;byte x=b[i++];value|=(uint)(x&0x7f)<<shift;shift+=7;if(x<0x80)break;}
                yield return(field,0,value,[]);
            }else if(wire==2){
                uint length=0;shift=0;
                while(true){if(i>=b.Length)yield break;byte x=b[i++];length|=(uint)(x&0x7f)<<shift;shift+=7;if(x<0x80)break;}
                if(length>b.Length-i)yield break;
                var slice=new byte[length];Array.Copy(b,i,slice,0,(int)length);i+=(int)length;
                yield return(field,2,0,slice);
            }else if(wire==5){if(i+4>b.Length)yield break;var slice=new byte[4];Array.Copy(b,i,slice,0,4);i+=4;yield return(field,5,0,slice);}
            else if(wire==1){if(i+8>b.Length)yield break;var slice=new byte[8];Array.Copy(b,i,slice,0,8);i+=8;yield return(field,1,0,slice);}
            else yield break;
        }
    }
    public static string Text(byte[] b)=>Encoding.UTF8.GetString(b);
}

public static class AniChClient {
    public const string Origin="https://ani.emmmm.eu.org";
    const string Agent="com.sle2p.anich Android 1.0.0";
    static HttpClient Client()=>new(new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false}){
        Timeout=TimeSpan.FromSeconds(20),MaxResponseContentBufferSize=8*1024*1024
    };
    static string Csv(byte[] b)=>string.Join(",",b);
    static string? Header(string? token)=>string.IsNullOrEmpty(token)?null:
        Csv(Proto.Strings((1,token),(2,(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+60000).ToString("x",CultureInfo.InvariantCulture))));
    static async Task<(HttpStatusCode Status,byte[] Body,string Type)> Send(HttpMethod method,string path,string? token,
        HttpContent? content,CancellationToken cancellation){
        using var client=Client();
        using var request=new HttpRequestMessage(method,Origin+path){Content=content};
        request.Headers.UserAgent.ParseAdd(Agent);
        if(Header(token) is {} header)request.Headers.TryAddWithoutValidation("_",header);
        using var response=await client.SendAsync(request,cancellation).ConfigureAwait(false);
        if(response.RequestMessage?.RequestUri is {} actual&&actual!=request.RequestUri)
            throw new InvalidDataException("接口发生跳转，已停止。");
        return(response.StatusCode,await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false),
            response.Content.Headers.ContentType?.MediaType??"");
    }
    static bool Json(byte[] body,out JsonElement root){
        root=default;
        var text=Proto.Text(body).TrimStart('\uFEFF',' ','\n','\r','\t');
        if(!text.StartsWith('{')&&!text.StartsWith('['))return false;
        try{
            using var document=JsonDocument.Parse(text,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=16});
            root=document.RootElement.Clone();return true;
        }
        catch(JsonException){return false;}
    }
    static string Str(JsonElement obj,params string[] names){
        foreach(var name in names)
            if(obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String)return v.GetString()??"";
        return "";
    }

    public static async Task<AniChLogin> LoginAsync(string user,string password,CancellationToken token){
        if(string.IsNullOrWhiteSpace(user)||user.Length>128||string.IsNullOrEmpty(password)||password.Length>128)
            throw new InvalidOperationException("请输入账号和密码。");
        var content=new FormUrlEncodedContent(new[]{new KeyValuePair<string,string>("data",Csv(Proto.Strings((1,user.Trim()),(2,password))))});
        var (status,body,_)=await Send(HttpMethod.Post,"/login",null,content,token).ConfigureAwait(false);
        if(status!=HttpStatusCode.OK)return new(false,$"登录接口返回 HTTP {(int)status}。","","");
        return ParseLogin(body,user.Trim());
    }

    internal static AniChLogin ParseLogin(byte[] body,string typed){
        if(Json(body,out var root)&&root.ValueKind==JsonValueKind.Object){
            bool error=root.TryGetProperty("error",out var e)&&e.ValueKind==JsonValueKind.True;
            string message=Str(root,"message");
            var account=root.TryGetProperty("body",out var b)&&b.ValueKind==JsonValueKind.Object?b:default;
            string accountToken=account.ValueKind==JsonValueKind.Object?Str(account,"token"):"";
            var who=account.ValueKind==JsonValueKind.Object&&account.TryGetProperty("user",out var u)&&u.ValueKind==JsonValueKind.Object?u:default;
            string name=who.ValueKind==JsonValueKind.Object?Str(who,"name","email","user"):"";
            if(!error&&accountToken.Length is >0 and <=4096)return new(true,"登录成功。",accountToken,Display(name,typed));
            return new(false,message.Length>0?message:"账号或密码不正确。","","");
        }
        bool failed=false;string note="",value="",owner="";
        foreach(var (field,wire,number,bytes) in Proto.Read(body)){
            if(field==1&&wire==0)failed=number!=0;
            else if(field==2&&wire==2)note=Proto.Text(bytes);
            else if(field==3&&wire==2)
                foreach(var (inner,innerWire,_,innerBytes) in Proto.Read(bytes)){
                    if(inner==2&&innerWire==2)value=Proto.Text(innerBytes);
                    else if(inner==1&&innerWire==2){
                        string email="";
                        foreach(var (who,whoWire,_,whoBytes) in Proto.Read(innerBytes)){

                            if(who==3&&whoWire==2)owner=Proto.Text(whoBytes);
                            else if(who==2&&whoWire==2)email=Proto.Text(whoBytes);
                        }
                        if(owner.Length==0)owner=email;
                    }
                }
        }
        return value.Length is >0 and <=4096&&!failed?new(true,"登录成功。",value,Display(owner,typed)):new(false,note.Length>0?note:"账号或密码不正确。","","");
    }
    static string Display(string name,string typed)=>
        name.Length is >0 and <=128&&!name.Any(char.IsControl)?name:typed;
    static void RequireSuccess(HttpStatusCode status,string operation){
        if(status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidDataException($"AniCh 拒绝{operation}请求，请重新登录或检查账号权限。");
        if(status!=HttpStatusCode.OK)throw new InvalidDataException($"{operation}接口返回 HTTP {(int)status}。");
    }
    static bool QueryJson(byte[] body,out JsonElement root){
        if(body.Length<128&&Proto.Text(body).Trim().Equals("unauthorized",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("AniCh 登录已失效，请重新登录。");
        if(!Json(body,out root))return false;
        if(root.ValueKind==JsonValueKind.Object){
            if(Str(root,"message","error").Contains("unauthorized",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("AniCh 登录已失效，请重新登录。");
            if(root.TryGetProperty("error",out var err)&&err.ValueKind==JsonValueKind.True)
                throw new InvalidDataException("AniCh 服务返回错误，请稍后再试。");
        }
        return true;
    }
    public static Task<AniChItem[]> SearchAsync(string keyword,string? token,CancellationToken cancellation)=>SearchPageAsync(keyword,0,token,cancellation);
    public static async Task<AniChItem[]> SearchPageAsync(string keyword,long skip,string? token,CancellationToken cancellation){
        if(string.IsNullOrWhiteSpace(keyword)||keyword.Length>180)throw new InvalidOperationException("请输入搜索词。");
        if(skip<0)throw new ArgumentOutOfRangeException(nameof(skip));
        var (status,body,_)=await Send(HttpMethod.Get,"/bangumi/search?keyword="+Uri.EscapeDataString(keyword)+"&skip="+skip.ToString(CultureInfo.InvariantCulture),token,null,cancellation).ConfigureAwait(false);
        RequireSuccess(status,"搜索");
        return ParseSearch(body);
    }
    internal static AniChItem[] ParseSearch(byte[] body){
        if(QueryJson(body,out var root)){
            var list=root.ValueKind==JsonValueKind.Array?root:root.TryGetProperty("data",out var d)&&d.ValueKind==JsonValueKind.Array?d:default;
            if(list.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("搜索返回了未识别的结构。");
            var rows=new List<AniChItem>();
            foreach(var item in list.EnumerateArray())
                if(item.ValueKind==JsonValueKind.Object&&item.TryGetProperty("id",out var id)&&id.TryGetInt64(out long value)&&value>0)
                    rows.Add(new(value,Str(item,"title","name"),0));
            return rows.ToArray();
        }
        RejectHtml(body);
        var found=new List<AniChItem>();
        foreach(var (field,wire,_,bytes) in Proto.Read(body)){
            if(field!=1||wire!=2)continue;
            long id=0,episode=0;string title="";
            foreach(var (inner,innerWire,number,innerBytes) in Proto.Read(bytes)){
                if(inner==1&&innerWire==0)id=number;
                else if(inner==2&&innerWire==2)title=Proto.Text(innerBytes);
                else if(inner==3&&innerWire==0)episode=number;
            }
            if(id>0&&title.Length>0)found.Add(new(id,title,episode));
        }
        return found.ToArray();
    }

    public static async Task<AniChEpisode[]> EpisodesAsync(long id,string? token,CancellationToken cancellation){
        if(id<=0)throw new InvalidOperationException("请先选择作品。");
        var (status,body,_)=await Send(HttpMethod.Get,"/bangumi/episodes/"+id.ToString(CultureInfo.InvariantCulture),token,null,cancellation).ConfigureAwait(false);
        RequireSuccess(status,"分集");
        return ParseEpisodes(body);
    }
    static void RejectHtml(byte[] body){
        if(Proto.Text(body.AsSpan(0,Math.Min(body.Length,64)).ToArray()).TrimStart('\uFEFF',' ','\r','\n','\t').StartsWith("<html",StringComparison.OrdinalIgnoreCase)||body.AsSpan().StartsWith("<!"u8))
            throw new InvalidDataException("AniCh 返回网页，未收到作品数据，请检查连接。");
    }
    internal static AniChEpisode[] ParseEpisodes(byte[] body){
        var rows=new List<AniChEpisode>();
        if(QueryJson(body,out var root)){
            var list=root.ValueKind==JsonValueKind.Array?root:root.TryGetProperty("data",out var d)?d:default;
            if(list.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("分集返回了未识别的结构。");
            foreach(var item in list.EnumerateArray()){
                if(item.ValueKind!=JsonValueKind.Object||
                   !(item.TryGetProperty("episode",out var ep)||item.TryGetProperty("number",out ep))||
                   ep.ValueKind!=JsonValueKind.Number||!ep.TryGetInt64(out var n)||n<=0)continue;
                rows.Add(new(n,0,Str(item,"title","name")));
            }
            if(list.GetArrayLength()>0&&rows.Count==0)throw new InvalidDataException("无法识别分集编号。");
            return rows.OrderBy(x=>x.Number).ToArray();
        }
        RejectHtml(body);
        foreach(var (field,wire,_,bytes) in Proto.Read(body)){
            if(field!=1||wire!=2)continue;
            long number=0;double seconds=0;string title="";
            foreach(var (inner,innerWire,innerNumber,innerBytes) in Proto.Read(bytes)){
                if(inner==2&&innerWire==0)number=innerNumber;
                else if(inner==4&&innerWire==0)seconds=innerNumber;
                else if(inner==8&&innerWire==2)title=Proto.Text(innerBytes);
            }
            if(number>0)rows.Add(new(number,seconds,title));
        }
        return rows.OrderBy(x=>x.Number).ToArray();
    }

    public static async Task<AniChLine[]> VodAsync(long id,long episode,string? token,CancellationToken cancellation){
        if(id<=0||episode<=0)throw new InvalidOperationException("请先选择作品和分集。");
        var (status,body,_)=await Send(HttpMethod.Get,"/vod/"+id.ToString(CultureInfo.InvariantCulture)+"/"+episode.ToString(CultureInfo.InvariantCulture),token,null,cancellation).ConfigureAwait(false);
        RequireSuccess(status,"线路");
        return Lines(body);
    }

    // Episodes and lines are only readable with an account; the raw body is kept for inspection.
    public static Task<(HttpStatusCode Status,byte[] Body)> RawAsync(string path,string? token,CancellationToken cancellation)=>
        Send(HttpMethod.Get,path,token,null,cancellation).ContinueWith(t=>(t.Result.Status,t.Result.Body),cancellation);
    // The aggregator answers with the item bytes, either as a JSON number array or as objects.
    public static AniChLine[] Lines(byte[] body){
        if(!QueryJson(body,out var root))throw new InvalidDataException("线路返回了未识别的结构。");
        if(root.ValueKind==JsonValueKind.Array&&root.GetArrayLength()==0)return [];
        if(root.ValueKind==JsonValueKind.Object||root.ValueKind==JsonValueKind.Array&&root.EnumerateArray().FirstOrDefault().ValueKind==JsonValueKind.Object){
            var list=root.ValueKind==JsonValueKind.Array?root:root.TryGetProperty("data",out var d)&&d.ValueKind==JsonValueKind.Array?d:default;
            if(list.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("线路返回了未识别的结构。");
            var rows=new List<AniChLine>();
            foreach(var item in list.EnumerateArray()){
                if(item.ValueKind!=JsonValueKind.Object)continue;
                string url=Str(item,"url");
                if(url.Length==0)continue;
                int sort=item.TryGetProperty("sort",out var order)&&order.TryGetInt32(out int value)?value:0;
                rows.Add(new(Str(item,"caption","name"),url,Str(item,"source"), 
                    item.TryGetProperty("episode",out var ep)&&ep.TryGetInt64(out long e)?e:0,
                    Str(item,"type"),sort));
            }
            return rows.ToArray();
        }
        var numbers=root.ValueKind==JsonValueKind.Array?root.EnumerateArray().ToArray():[];
        if(numbers.Length==0||numbers.Any(x=>x.ValueKind!=JsonValueKind.Number))throw new InvalidDataException("线路返回了未识别的结构。");
        var stream=new byte[numbers.Length];
        for(int i=0;i<numbers.Length;i++)
            if(!numbers[i].TryGetByte(out stream[i]))throw new InvalidDataException("线路字节数据无效。");
        var found=new List<AniChLine>();
        foreach(var (field,wire,_,bytes) in Proto.Read(stream)){
            if(field!=1||wire!=2)continue;
            string url="",caption="",source="";long episode=0;
            foreach(var (inner,innerWire,number,innerBytes) in Proto.Read(bytes)){
                if(inner==1&&innerWire==2)url=Proto.Text(innerBytes);
                else if(inner==2&&innerWire==0)episode=number;
                else if(inner==4&&innerWire==2)caption=Proto.Text(innerBytes);
                else if(inner==5&&innerWire==2)source=Proto.Text(innerBytes);
            }
            if(url.Length>0)found.Add(new(caption,url,source,episode));
        }
        return found.ToArray();
    }    public static string DecodeUrl(string value){
        if(value.Length<5)return "";
        try{
            var normalized=value[..3]+value[4..];
            var padded=normalized.Replace('-','+').Replace('_','/');
            padded=padded.PadRight(padded.Length+(4-padded.Length%4)%4,'=');
            return Encoding.UTF8.GetString(Convert.FromBase64String(padded));
        }catch(FormatException){return "";}
    }
}

public sealed partial class Store {
    void InitAniCh()=>Exec("CREATE TABLE IF NOT EXISTS anich_account(id INTEGER PRIMARY KEY CHECK(id=1),token TEXT NOT NULL,user TEXT NOT NULL,saved INTEGER NOT NULL)");
    public (string Token,string User,DateTimeOffset Saved)? AniChAccount(){
        InitAniCh();
        using var q=Cmd("SELECT token,user,saved FROM anich_account WHERE id=1");
        using var r=q.ExecuteReader();
        if(!r.Read())return null;
        string user=r.GetString(1);
        long saved=r.GetInt64(2);
        if(saved is <0 or >253402300799L)throw new InvalidDataException("本机 AniCh 登录记录无效，请重新登录。");
        return (AniChToken.Open(r.GetString(0),user),user,DateTimeOffset.FromUnixTimeSeconds(saved));
    }
    public void SaveAniChAccount(string token,string user)=>Atomic(()=>{
        ShelfStopped();InitAniCh();
        string encrypted=AniChToken.Protect(token,user);
        Exec("INSERT OR REPLACE INTO anich_account VALUES(1,$0,$1,$2)",encrypted,user,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Event("ANICH_LOGIN","");
        return true;
    });
    public void ClearAniChAccount()=>Atomic(()=>{
        ShelfStopped();InitAniCh();
        Exec("DELETE FROM anich_account WHERE id=1");
        Event("ANICH_LOGOUT","");
        return true;
    });
}







