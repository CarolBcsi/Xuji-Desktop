using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed record SubjectHit(BangumiEntry Entry,string Date){
    public string Format{get;init;}="";
}
public sealed record SubjectPage(SubjectHit[] Items,int Total,int Page);

// Read-only public search. A search result never itself grants tracking permission.
public static class SubjectSearch {
    public const int Size=20;
    const int Limit=8*1024*1024;
    static readonly HttpClient Client=new(new SocketsHttpHandler {
        AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.All,
        ConnectTimeout=TimeSpan.FromSeconds(8),PooledConnectionLifetime=TimeSpan.FromMinutes(5)
    });
    public static Task<SubjectPage> FindAsync(string name,int year,int quarter,int page,CancellationToken token=default)
        =>Read(Client,name,year,quarter,page,token);

    internal static async Task<SubjectPage> Read(HttpClient client,string name,int year,int quarter,int page,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var keyword=name.Trim();
        // Extract only the identifier. Never request the user-supplied URL.
        var subject=System.Text.RegularExpressions.Regex.Match(keyword,
            @"\Ahttps?://(?:bgm\.tv|bangumi\.tv|chii\.in)/subject/([0-9]{1,10})/?(?:[?#][^\s]*)?\z",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if(subject.Success)keyword="#"+subject.Groups[1].Value;
        if(keyword.Length>128||keyword.Any(char.IsControl)||keyword.Contains("://")||keyword.Contains('\\')||
           page is <0 or >=50||quarter is <0 or >4||quarter!=0&&year is <1900 or >2100)
            throw new ArgumentException("请核对番名、年份、季度及页码。");
        bool byId=keyword.StartsWith('#');
        int expected=0;
        if(byId&&(!int.TryParse(keyword.AsSpan(1),NumberStyles.None,CultureInfo.InvariantCulture,out expected)||expected<1||page!=0))
            throw new ArgumentException("按编号查找请使用 # 加 Bangumi 数字编号。");
        if(keyword==""&&quarter==0)throw new ArgumentException("输入番名或选择首播季度。");
        DateOnly? start=!byId&&quarter>0?new DateOnly(year,quarter*3-2,1):null;
        using var request=byId?
            new HttpRequestMessage(HttpMethod.Get,$"https://api.bgm.tv/v0/subjects/{expected}"):
            new HttpRequestMessage(HttpMethod.Post,$"https://api.bgm.tv/v0/search/subjects?limit={Size}&offset={Size*page}");
        if(!byId){
            var filter=new Dictionary<string,object>{{"type",new[]{2,6}}};
            if(start is {} date)filter["air_date"]=new[]{">="+date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                "<"+date.AddMonths(3).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)};
            var body=JsonSerializer.Serialize(new{keyword,sort=keyword==""?"heat":"match",filter});
            request.Content=new StringContent(body,Encoding.UTF8,"application/json");
        }
        request.Headers.UserAgent.ParseAdd($"XujiStudio/XujiDesktop ({typeof(BangumiOnline).Assembly.GetName().Version}; Windows)");
        request.Headers.Accept.ParseAdd("application/json");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        var ct=timeout.Token;
        try{
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK)throw new InvalidDataException($"Bangumi 返回 HTTP {(int)response.StatusCode}，请稍后再查。");
            var content=response.Content;
            if(!string.Equals(content.Headers.ContentType?.MediaType,"application/json",StringComparison.OrdinalIgnoreCase)||
               content.Headers.ContentLength is 0 or >Limit)throw new InvalidDataException("搜索结果不是有效 JSON 或超过 8 MiB。");
            await content.LoadIntoBufferAsync(Limit,ct).ConfigureAwait(false);
            using var doc=JsonDocument.Parse(await content.ReadAsByteArrayAsync(ct).ConfigureAwait(false),
                new JsonDocumentOptions{MaxDepth=36,AllowDuplicateProperties=false});
            var root=doc.RootElement;
            var total=byId?1:root.GetProperty("total").GetInt32();
            var data=byId?[root]:root.GetProperty("data").EnumerateArray().ToArray();
            if(data.Length>Size||total<0)throw new InvalidDataException("搜索分页信息异常。");
            var hits=new List<SubjectHit>();
            foreach(var item in data){
                ct.ThrowIfCancellationRequested();
                if(item.GetProperty("type").GetInt32() is not (2 or 6))continue;
                var candidate=JapanSeason.Parse(item,byId?expected:0);
                var entry=candidate.Type==2?BangumiCalendar.Parse("["+item.GetRawText()+"]").Single():candidate.Entry;
                if(byId&&entry.Id!=expected||hits.Any(x=>x.Entry.Id==entry.Id))throw new InvalidDataException("条目编号不符或重复。");
                var text=item.TryGetProperty("date",out var d)?d.GetString()??"":"";
                if(start is {} from&&(!DateOnly.TryParseExact(text,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var at)
                    ||at<from||at>=from.AddMonths(3)))continue;
                // Premiere dates are not weekly broadcast weekdays.
                hits.Add(new(entry with{Weekday=0},text is "" or "0000-00-00"?"未定":text){Format=candidate.Format});
            }
            return new(hits.ToArray(),total,page);
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){throw new TimeoutException("Bangumi 搜索超时。");}
        catch(HttpRequestException e){throw new IOException("Bangumi 搜索连接失败。",e);}
        catch(Exception e)when(e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException){
            throw new InvalidDataException("Bangumi 搜索结果格式异常。",e);
        }
    }
}

public sealed partial class Store {
    public void CheckSubjectSearch(){
        if(OnlineWatchHolds().Contains("api.bgm.tv",StringComparer.OrdinalIgnoreCase)||
           FeedPauses().Any(x=>x.Host.Equals("api.bgm.tv",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Bangumi 已暂停，请在名单中核对暂停状态。");
    }

    // Import only the selected subject. Existing calendar metadata survives, including
    // weekly schedules. Existing authoritative operations independently recheck permissions.
    public string AcceptSubjectSearch(BangumiEntry entry,ShowRow? associate){
        ShelfStopped();
        if(BangumiOwners().ContainsKey(entry.Id))throw new InvalidOperationException("此编号已有关联，未更改。");
        if(associate!=null){
            if(Shows().SingleOrDefault(x=>x.Id==associate.Id)!=associate||BangumiFor(associate.Id)!=null||
               IsShowRemoved(associate.Id)||IsReviewBlocked(associate.Id))
                throw new InvalidOperationException("原条目已变化、已有归属或待复核，请重新打开搜索。");
            var names=WatchNames([entry.Name,entry.Chinese],entry.Year);
            var old=WatchNames([associate.Site,associate.Local]);
            if(names.Conflict||old.Conflict||old.Year!=0&&names.Year!=0&&names.Year!=old.Year||
               old.Season!=0&&names.Season!=0&&old.Season!=names.Season)
                throw new InvalidOperationException("季号或年份冲突，不关联到此条目。");
        }
        SaveBangumiCalendar([entry with{Weekday=0}]);
        var saved=BangumiEntries().Single(x=>x.Id==entry.Id);
        try{
            if(associate==null)return TrackBangumi(saved);
            return Atomic(()=>{
                if(Shows().SingleOrDefault(x=>x.Id==associate.Id)!=associate||IsReviewBlocked(associate.Id)||
                   BangumiFor(associate.Id)!=null||!BangumiEntries().Contains(saved))
                    throw new InvalidOperationException("原名单或日历已变化，请重新打开。");
                BindBangumiCore(associate.Id,saved.Id);
                return associate.Id;
            });
        }catch(InvalidOperationException e){throw new InvalidOperationException("条目已保留在本机日历，未更改追踪或关联。"+e.Message,e);}
    }
}
