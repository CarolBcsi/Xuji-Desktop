using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public enum JapanOrigin { Unknown, Japan, Other }

public sealed partial class Store {
    // Only a deliberate choice in the manual picker or its MCP equivalent
    // can add a work without a verified country or quarter.
    public string TrackManualSubject(JapanSeasonCandidate row,ShowRow? associate=null){
        ArgumentNullException.ThrowIfNull(row);
        if(row.Type is not (2 or 6))throw new InvalidOperationException("请选择 Bangumi 的动画或三次元条目。");
        BangumiCalendar.Unique([row.Entry]);
        var known=BangumiEntries().SingleOrDefault(e=>e.Id==row.Id);
        if(BangumiOwners().TryGetValue(row.Id,out var owner)){
            var current=Shows().SingleOrDefault(s=>s.Id==owner);
            if(known==null||current==null||IsShowRemoved(owner)||associate!=null&&associate!=current||
               known.Year!=0&&row.Entry.Year!=0&&known.Year!=row.Entry.Year||
               known.Name!=""&&row.Entry.Name!=""&&known.Name!=row.Entry.Name||
               known.Chinese!=""&&row.Entry.Chinese!=""&&known.Chinese!=row.Entry.Chinese)
                throw new InvalidOperationException("条目已关联，现有番剧或资料不符，未改动名单。");
            return owner;
        }
        // Keep a saved calendar's weekday. A new entry may have an explicit
        // broadcast weekday in its infobox, independent of the premiere date.
        return SaveSearchedSubject(known==null?row.Entry:row.Entry with{Weekday=0},associate);
    }

    public string TrackJapanSeason(JapanSeasonCandidate row,int year,int quarter){
        ShelfStopped();
        if(!row.IsJapan||row.Type is not (2 or 6)||!DateOnly.TryParseExact(row.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,
            DateTimeStyles.None,out var date)||date.Year!=year||row.Entry.Year!=year||(date.Month-1)/3+1!=quarter)
            throw new InvalidOperationException("该作品不在本季度日本作品范围内，请用「备选追踪」手动添加。");
        if(BangumiOwners().ContainsKey(row.Id))throw new InvalidOperationException("条目已关联，保留原有开关。");
        var existing=BangumiEntries().SingleOrDefault(x=>x.Id==row.Id);
        if(existing!=null){
            if(existing.Year!=0&&existing.Year!=year||
               existing.Name!=""&&row.Entry.Name!=""&&existing.Name!=row.Entry.Name||
               existing.Chinese!=""&&row.Entry.Chinese!=""&&existing.Chinese!=row.Entry.Chinese)
                throw new InvalidOperationException("同编号的本机标题或年份有变化，请先核对。");
            return TrackBangumi(existing);
        }
        SaveBangumiCalendar([row.Entry]);
        return TrackBangumi(row.Entry);
    }
}

public sealed record JapanSeasonCandidate(BangumiEntry Entry,int Type,string Date,string Format,
    string Country,string Evidence,JapanOrigin Origin){
    public int Id=>Entry.Id;
    public string Title=>Entry.Chinese==""?Entry.Name:Entry.Chinese;
    public bool IsJapan=>Origin==JapanOrigin.Japan;
    public string Status=>Origin switch{JapanOrigin.Japan=>"日本",JapanOrigin.Other=>"非日本",_=>"产地待核"};
    public string Url=>$"https://bgm.tv/subject/{Id}";
}

// Read-only discovery. No implicit tracking, permission changes, imports or removal.
public static partial class JapanSeason {
    // Parse an identifier only. Requests always go to the fixed API host.
    public static bool TrySubjectId(string? text,out int subject){
        subject=0;
        if(text==null||text.Length>2048||text.Any(char.IsControl))return false;
        var match=Regex.Match(text.Trim(),
            @"\A(?:#?([0-9]{1,10})|https?://(?:bgm\.tv|bangumi\.tv|chii\.in)/subject/([0-9]{1,10})/?(?:[?#][^\s]*)?)\z",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
        return match.Success&&int.TryParse(match.Groups[1].Success?match.Groups[1].Value:match.Groups[2].Value,
            NumberStyles.None,CultureInfo.InvariantCulture,out subject)&&subject>0;
    }

    public static (int Year,int Quarter) Quarter(DateTimeOffset now){
        var date=now.ToOffset(TimeSpan.FromHours(8));
        return (date.Year,(date.Month-1)/3+1);
    }

    static readonly HashSet<string> PlaceFields=new(StringComparer.Ordinal){
        "国家/地区","國家/地區","制片国家/地区","製片國家/地區","出品国家/地区","制作国家/地区",
        "製作国","制作国","国家","國家","产地","產地","出品国家","出品地区","出品地","制作地区","制作国家","制片国","製作國"
    };
    // Only exact curated region labels. Never use a language, kana, director, publisher, domain,
    // distributor, platform, free-form tag or the presence of an animation studio as country proof.
    static readonly HashSet<string> Places=new(("日本 中国 中国大陆 中国香港 中国台湾 中国澳门 香港 台湾 澳门 韩国 朝鲜 美国 英国 法国 德国 "+
        "俄罗斯 苏联 加拿大 澳大利亚 新西兰 新加坡 泰国 印度 越南 马来西亚 菲律宾 印度尼西亚 巴基斯坦 伊朗 以色列 "+
        "土耳其 巴西 墨西哥 阿根廷 智利 秘鲁 哥伦比亚 意大利 爱尔兰 西班牙 葡萄牙 比利时 荷兰 瑞士 卢森堡 "+
        "瑞典 丹麦 挪威 芬兰 冰岛 奥地利 波兰 匈牙利 捷克 捷克斯洛伐克 罗马尼亚 保加利亚 乌克兰 希腊 "+
        "塞尔维亚 克罗地亚 斯洛伐克 爱沙尼亚 拉脱维亚 立陶宛 白俄罗斯 南非 埃及 沙特阿拉伯 阿联酋").Split(' '));
    static string NormalizePlace(string text)=>text.Trim() switch{
        "日本国" or "日本國" or "Japan" or "JAPAN" or "JP"=>"日本",
        "中華人民共和國" or "中华人民共和国" or "中國" or "China" or "CN"=>"中国",
        "中国内地" or "中國大陸" or "大陆"=>"中国大陆","中國香港"=>"中国香港","中國臺灣" or "中國台灣"=>"中国台湾",
        "臺灣" or "台灣"=>"台湾","美國" or "USA" or "US" or "United States"=>"美国","韓國" or "대한민국"=>"韩国",
        "英國"=>"英国","德國"=>"德国","法國"=>"法国",var other=>other
    };
    static string Text(JsonElement obj,string key)=>obj.ValueKind==JsonValueKind.Object&&
        obj.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!.Trim().Normalize(NormalizationForm.FormC):"";
    static IEnumerable<string> Values(JsonElement value){
        if(value.ValueKind==JsonValueKind.Array){
            foreach(var row in value.EnumerateArray())
                yield return row.ValueKind==JsonValueKind.String?row.GetString()!:Text(row,"v");
        }else if(value.ValueKind==JsonValueKind.String)yield return value.GetString()!;
        else if(value.ValueKind==JsonValueKind.Object)yield return Text(value,"v");
    }
    static int Weekday(string name){
        var s=name.Trim();
        foreach(var prefix in new[]{"星期","礼拜","周","週"})if(s.StartsWith(prefix,StringComparison.Ordinal))s=s[prefix.Length..];
        if(s.EndsWith("曜日",StringComparison.Ordinal))s=s[..^2];
        return s switch{"一" or "月"=>1,"二" or "火"=>2,"三" or "水"=>3,"四" or "木"=>4,"五" or "金"=>5,
            "六" or "土"=>6,"日" or "天"=>7,_=>0};
    }
    internal static JapanSeasonCandidate Parse(JsonElement obj,int expectedId=0,int expectedType=0){
        int id=obj.GetProperty("id").GetInt32(),type=obj.GetProperty("type").GetInt32();
        if(id<1||expectedId!=0&&id!=expectedId||type is not (2 or 6)||expectedType!=0&&type!=expectedType)
            throw new InvalidDataException("Bangumi 编号或媒体类型不符。");
        var date=Text(obj,"date");
        if(!DateOnly.TryParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var air)||air.Year<1800)
            date="";
        var countries=new HashSet<string>();
        var tags=new HashSet<string>();
        var weekdays=new HashSet<int>();
        if(obj.TryGetProperty("meta_tags",out var meta)&&meta.ValueKind==JsonValueKind.Array){
            foreach(var m in meta.EnumerateArray())if(m.ValueKind==JsonValueKind.String)tags.Add(m.GetString()!.Trim());
        }
        var structured=tags.Select(NormalizePlace).Where(Places.Contains).ToHashSet();
        bool unresolved=false;
        if(obj.TryGetProperty("infobox",out var box)&&box.ValueKind==JsonValueKind.Array){
            foreach(var field in box.EnumerateArray()){
                var key=Text(field,"key").Normalize(NormalizationForm.FormKC).TrimEnd(':','：').Replace(" ","");
                if(!field.TryGetProperty("value",out var value))continue;
                if(key=="放送星期"){
                    foreach(var s in Values(value))if(Weekday(s)>0)weekdays.Add(Weekday(s));
                }
                if(!PlaceFields.Contains(key))continue;
                foreach(var s in Values(value)){
                    foreach(var part in s.Split(['、','，',',','/','／',';','；','|','&','＋','+','·','・'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)){
                        var place=NormalizePlace(part);
                        if(Places.Contains(place))countries.Add(place);
                        else unresolved=true;
                    }
                }
            }
        }
        var all=countries.Union(structured).ToArray();
        bool japan=all.Contains("日本");
        bool conflict=countries.Count>0&&structured.Count>0&&countries.Contains("日本")!=structured.Contains("日本")||
            japan&&all.Length>1&&!countries.Contains("日本")||japan&&structured.Any(c=>c!="日本"&&!countries.Contains(c));
        var origin=all.Length==0||unresolved||conflict?JapanOrigin.Unknown:japan?JapanOrigin.Japan:JapanOrigin.Other;
        var evidence=new List<string>();
        if(countries.Count>0)evidence.Add("infobox 国家/地区="+string.Join("、",countries));
        if(structured.Count>0)evidence.Add("meta_tags="+string.Join("、",structured));
        if(conflict)evidence.Add("产地证据冲突");
        if(unresolved)evidence.Add("含未识别地区值");
        if(evidence.Count==0)evidence.Add("缺少国家/地区与结构化产地标记");
        var entry=new BangumiEntry(id,Text(obj,"name"),Text(obj,"name_cn"),weekdays.Count==1?weekdays.Single():0,date==""?0:air.Year);
        BangumiCalendar.Unique([entry]);
        var platform=Text(obj,"platform");
        var format=type==2?"动画":tags.Contains("特摄")||tags.Contains("特攝")?"特摄":"三次元";
        if(platform!=""&&platform!=format&&!platform.Any(char.IsControl)&&platform.Length<=80)format+=" · "+platform;
        return new(entry,type,date,format,all.Length==0?"未知":string.Join("、",all),
            $"Bangumi #{id} · "+string.Join(" · ",evidence),origin);
    }
}
