using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Xuji.Core;

// Schedule evidence only. Neither an airdate nor a sort value proves media availability.
public sealed record CalendarEpisode(int Sort,int Episode,string Airdate);

public static partial class TrackingCalendar {
    const int PageSize=100,MaxPages=50,ByteLimit=4*1024*1024;
    static readonly HttpClient Client=new(new SocketsHttpHandler{
        AllowAutoRedirect=false,UseCookies=false,Credentials=null,
        ConnectTimeout=TimeSpan.FromSeconds(8),PooledConnectionLifetime=TimeSpan.FromMinutes(5),
        AutomaticDecompression=DecompressionMethods.All,MaxResponseHeadersLength=32
    }){Timeout=Timeout.InfiniteTimeSpan};
    static readonly SemaphoreSlim Gate=new(1,1);
    static long due;

    public static Task<CalendarEpisode[]> FetchAsync(int subject,CancellationToken token=default)
        =>ReadSchedule(Client,subject,token);

    // Movie records can have one blank airdate, or no episode list. Do not
    // synthesize regular TV episodes from a subject's premiere or episode count.
    internal static Task<CalendarEpisode[]> ReadSchedule(HttpClient client,int subject,CancellationToken token)=>
        ReadTracked(subject,token,null,null,client);

    internal static async Task<CalendarEpisode[]> ReadTracked(int subject,CancellationToken token,
        Action<int?>? declared,Action<Exception>? metadataFailed,HttpClient? transport=null){
        var client=transport??Client;
        var episodes=await Read(client,subject,token).ConfigureAwait(false);
        bool movieCandidate=episodes is [] or [{Episode:1,Sort:1,Airdate:""}];
        if(!movieCandidate&&declared==null)return episodes;
        try{
            return await ReadSubject(client,subject,episodes,movieCandidate,declared,token).ConfigureAwait(false);
        }catch(Exception ex)when(metadataFailed!=null&&
            ex is InvalidDataException or IOException or TimeoutException or HttpRequestException or JsonException){
            // Optional subject metadata must not discard a verified episode schedule.
            metadataFailed(ex);
            return episodes;
        }
    }

    static async Task<CalendarEpisode[]> ReadSubject(HttpClient client,int subject,CalendarEpisode[] episodes,
        bool movieCandidate,Action<int?>? declared,CancellationToken token){
        using var request=new HttpRequestMessage(HttpMethod.Get,FormattableString.Invariant($"https://api.bgm.tv/v0/subjects/{subject}"));
        request.Headers.UserAgent.ParseAdd($"XujiStudio/XujiDesktop ({typeof(TrackingCalendar).Assembly.GetName().Version}; Windows)");
        request.Headers.Accept.ParseAdd("application/json");
        using var response=await ReadPage(client,request,token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var row=response.RootElement;
        int Integer(string key)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(key,out var n)&&
            n.ValueKind==JsonValueKind.Number&&n.TryGetInt32(out var value)?value:0;
        string Text(string key)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(key,out var v)&&
            v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
        if(Integer("id")!=subject||Integer("type") is not (2 or 6))
            throw new InvalidDataException("Bangumi 条目资料编号或类型不匹配。");
        int count=Integer("eps"),total=Integer("total_episodes");
        // Bangumi total_episodes counts chapter records. Only eps is the
        // declared episode count, independent of the episode endpoint's total.
        declared?.Invoke(count is >0 and <=99999?count:null);
        if(!movieCandidate)return episodes;
        string date=Text("date");
        if(Text("platform") is not ("电影" or "劇場版" or "剧场版" or "Movie" or "映畫" or "映画")||
           count is <0 or >1||total is <0 or >1||count+total==0||
           !DateOnly.TryParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day)||day.Year<1800)return episodes;
        return [new(1,1,date)];
    }

    internal static async Task<CalendarEpisode[]> Read(HttpClient client,int subject,CancellationToken token,Action<int,JsonElement>? observe=null){
        token.ThrowIfCancellationRequested();
        if(subject<1)throw new ArgumentOutOfRangeException(nameof(subject));
        var byEpisode=new Dictionary<int,CalendarEpisode>();
        var bySort=new Dictionary<int,int>();
        int offset=0,total=-1;
        try{
            for(int page=0;page<MaxPages;page++){
                token.ThrowIfCancellationRequested();
                string address=FormattableString.Invariant($"https://api.bgm.tv/v0/episodes?subject_id={subject}&type=0&limit={PageSize}");
                if(offset>0)address+="&offset="+offset.ToString(CultureInfo.InvariantCulture);
                using var request=new HttpRequestMessage(HttpMethod.Get,address);
                request.Headers.Accept.ParseAdd("application/json");
                request.Headers.UserAgent.ParseAdd($"XujiStudio/XujiDesktop ({typeof(TrackingCalendar).Assembly.GetName().Version}; Windows)");
                using var body=await ReadPage(client,request,token).ConfigureAwait(false);
                var root=body.RootElement;
                var count=root.GetProperty("total").GetInt32();
                var data=root.GetProperty("data");
                if(count<0||count>MaxPages*PageSize||total>=0&&count!=total||
                   root.GetProperty("offset").GetInt32()!=offset||data.ValueKind!=JsonValueKind.Array||
                   data.GetArrayLength()>PageSize||data.GetArrayLength()+offset>count||
                   data.GetArrayLength()==0&&offset<count)
                    throw new InvalidDataException("Bangumi 分页不完整或条目数变化，未采用本次排期。");
                total=count;
                foreach(var item in data.EnumerateArray()){
                    token.ThrowIfCancellationRequested();
                    if(item.GetProperty("subject_id").GetInt32()!=subject||item.GetProperty("type").GetInt32()!=0)
                        throw new InvalidDataException("Bangumi 返回非本作普通集，未合并。");
                    int ep=Number(item.GetProperty("ep")),sort=Number(item.GetProperty("sort"));
                    string date=item.TryGetProperty("airdate",out var air)?air.GetString()??"":"";
                    if(date=="0000-00-00"||date.Length==4&&date.All(char.IsAsciiDigit))date="";
                    if(date!=""&&!DateOnly.TryParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))
                        throw new InvalidDataException("Bangumi 分集播期格式异常。");
                    var row=new CalendarEpisode(sort,ep,date);
                    if(byEpisode.TryGetValue(ep,out var old)&&old!=row||
                       bySort.TryGetValue(sort,out var other)&&other!=ep)
                        throw new InvalidDataException("Bangumi 季内集号、排序号或播期冲突。");
                    byEpisode[ep]=row;
                    bySort[sort]=ep;
                    observe?.Invoke(ep,item);
                }
                offset+=data.GetArrayLength();
                if(offset!=total)continue;
                var result=byEpisode.Values.OrderBy(x=>x.Episode).ToArray();
                for(int n=1;n<result.Length;n++)
                    if(result[n].Sort<=result[n-1].Sort)throw new InvalidDataException("Bangumi 排序与集号顺序冲突。");
                token.ThrowIfCancellationRequested();
                return result;
            }
            throw new InvalidDataException("Bangumi 分页数超限，未采用部分结果。");
        }catch(Exception ex)when(ex is JsonException or FormatException or KeyNotFoundException or InvalidOperationException){
            throw new InvalidDataException("Bangumi 普通集数据结构异常。",ex);
        }
    }

    static int Number(JsonElement n){
        if(n.ValueKind!=JsonValueKind.Number||!n.TryGetDecimal(out var value)||value is <1 or >99999||decimal.Truncate(value)!=value)
            throw new InvalidDataException("Bangumi 未返回明确的正整数季内集号和排序号。");
        return (int)value;
    }

    static async Task<JsonDocument> ReadPage(HttpClient client,HttpRequestMessage request,CancellationToken token){
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try{
            long delay=due-Environment.TickCount64;
            if(delay>0)await Task.Delay(TimeSpan.FromMilliseconds(delay),token).ConfigureAwait(false);
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromSeconds(18));
            var ct=budget.Token;
            due=Environment.TickCount64+1500;
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK)
                throw new InvalidDataException($"Bangumi 返回 HTTP {(int)response.StatusCode}，停止读取分集，未自动重试。",
                    new HttpRequestException(null,null,response.StatusCode));
            var content=response.Content;
            if(response.RequestMessage?.RequestUri is {} actual&&actual!=request.RequestUri||
               !string.Equals(content.Headers.ContentType?.MediaType,"application/json",StringComparison.OrdinalIgnoreCase)||
               content.Headers.ContentLength is 0 or >ByteLimit)
                throw new InvalidDataException("Bangumi 响应地址、类型或长度异常。");
            await content.LoadIntoBufferAsync(ByteLimit,ct).ConfigureAwait(false);
            var bytes=await content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=24});
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){
            throw new TimeoutException("Bangumi 分集读取超时。");
        }catch(HttpRequestException ex)when(ex.StatusCode is {} code){
            throw new InvalidDataException($"Bangumi 返回 HTTP {(int)code}，未自动重试。",ex);
        }catch(HttpRequestException ex){
            throw new IOException("无法连接 Bangumi 分集服务。",ex);
        }finally{Gate.Release();}
    }
}

