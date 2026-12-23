using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

namespace Xuji.Core;

public static partial class TrackingCalendar {
    // Reuse the ordinary public client, global pacing and response limits.
    internal static Task<JsonDocument> ReadSeasonPage(HttpClient? client,HttpRequestMessage request,CancellationToken ct)=>
        ReadPage(client??Client,request,ct);
}

public static partial class JapanSeason {
    public static Task<JapanSeasonCandidate> VerifyAsync(int subject,CancellationToken ct=default)=>
        Verify(null,subject,ct);

    public static Task<JapanSeasonCandidate[]> DiscoverAsync(int year,int quarter,IProgress<string>? progress=null,
        CancellationToken ct=default)=>Discover(null,year,quarter,progress,ct);

    static HttpRequestMessage Request(HttpMethod method,string path){
        var request=new HttpRequestMessage(method,"https://api.bgm.tv/v0/"+path);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd($"XujiStudio/XujiDesktop ({typeof(TrackingCalendar).Assembly.GetName().Version}; Windows)");
        return request;
    }
    internal static async Task<JapanSeasonCandidate> Verify(HttpClient? client,int subject,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(subject<=0)throw new ArgumentOutOfRangeException(nameof(subject));
        using var request=Request(HttpMethod.Get,"subjects/"+subject.ToString(CultureInfo.InvariantCulture));
        try{
            using var body=await TrackingCalendar.ReadSeasonPage(client,request,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return Parse(body.RootElement,subject);
        }catch(Exception e)when(e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException){
            throw new InvalidDataException("Bangumi 条目资料异常，产地待核。",e);
        }
    }

    internal static async Task<JapanSeasonCandidate[]> Discover(HttpClient? client,int year,int quarter,
        IProgress<string>? progress,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(year is <1900 or >2100||quarter is <1 or >4)throw new ArgumentException("请核对年份和季度。");
        var start=new DateOnly(year,quarter*3-2,1);
        var end=start.AddMonths(3);
        static string Iso(DateOnly d)=>d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        var rows=new List<JapanSeasonCandidate>();
        var ids=new HashSet<int>();
        try{
            foreach(var type in new[]{2,6}){
                int total=-1,offset=0;
                var label=type==2?"动画":"三次元";
                do{
                    ct.ThrowIfCancellationRequested();
                    using var request=Request(HttpMethod.Post,FormattableString.Invariant($"search/subjects?limit={SubjectSearch.Size}&offset={offset}"));
                    request.Content=JsonContent.Create(new{keyword="",sort="heat",
                        filter=new{type=new[]{type},air_date=new[]{">="+Iso(start),"<"+Iso(end)}}});
                    using var body=await TrackingCalendar.ReadSeasonPage(client,request,ct).ConfigureAwait(false);
                    var root=body.RootElement;
                    int n=root.GetProperty("total").GetInt32();
                    var data=root.GetProperty("data");
                    if(n is <0 or >10000||total>=0&&n!=total||data.ValueKind!=JsonValueKind.Array||
                        data.GetArrayLength()!=Math.Min(SubjectSearch.Size,n-offset))
                        throw new InvalidDataException($"Bangumi {label}分页不完整或总数变化，未采用部分名单。");
                    total=n;
                    foreach(var item in data.EnumerateArray()){
                        ct.ThrowIfCancellationRequested();
                        // Search supplies the same per-ID structured infobox and meta_tags as details.
                        var row=Parse(item,expectedType:type);
                        if(!ids.Add(row.Id))throw new InvalidDataException($"Bangumi {label}分页存在重复条目，未采用部分名单。");
                        if(DateOnly.TryParseExact(row.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day)&&day>=start&&day<end)
                            rows.Add(row);
                    }
                    offset+=data.GetArrayLength();
                    progress?.Report($"Bangumi {year} 年第 {quarter} 季度 · {label} {offset}/{total} · 已核日本 {rows.Count(x=>x.IsJapan)} 部");
                }while(offset<total);
            }
        }catch(Exception e)when(e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException){
            throw new InvalidDataException("Bangumi 季度条目资料异常，未采用部分名单。",e);
        }
        ct.ThrowIfCancellationRequested();
        return rows.OrderBy(x=>x.Date,StringComparer.Ordinal).ThenBy(x=>x.Id).ToArray();
    }
}
