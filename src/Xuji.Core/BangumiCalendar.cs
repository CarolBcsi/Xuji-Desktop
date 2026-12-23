using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

// Calendar metadata is not a grant to track, download, submit or change an online collection.
public sealed record BangumiEntry(int Id,string Name,string Chinese,int Weekday,int Year);

public static class BangumiCalendar {
    const int Limit=10000;
    static InvalidDataException Invalid(string why)=>new("Bangumi 名单："+why);

    static void Check(BangumiEntry item){
        if(item==null||item.Id<=0)throw Invalid("缺少有效条目 ID。");
        if(item.Weekday is <0 or >7||item.Year!=0&&item.Year is <1800 or >9999)
            throw Invalid("星期或年份无效。");
        if(string.IsNullOrWhiteSpace(item.Name)&&string.IsNullOrWhiteSpace(item.Chinese))
            throw Invalid("缺少标题。");
        foreach(string title in new[]{item.Name,item.Chinese})
            if(title==null||title.Length>256||title.Any(char.IsControl))
                throw Invalid("标题过长或含控制字符。");
    }

    internal static BangumiEntry[] Unique(IEnumerable<BangumiEntry> items){
        var byId=new Dictionary<int,BangumiEntry>();
        foreach(var item in items){
            Check(item);
            if(!byId.TryAdd(item.Id,item)&&byId[item.Id]!=item)throw Invalid($"条目 {item.Id} 在同一批次中有冲突，请先核对。");
            if(byId.Count>Limit)throw Invalid("条目过多，请分批选择。");
        }
        if(byId.Count==0)throw Invalid("没有可导入的动画条目。");
        return byId.Values.ToArray();
    }

    static int Number(JsonElement value){
        if(value.ValueKind==JsonValueKind.Number&&value.TryGetInt32(out var n))return n;
        if(value.ValueKind==JsonValueKind.String&&int.TryParse(value.GetString(),NumberStyles.None,CultureInfo.InvariantCulture,out n))return n;
        throw Invalid("条目 ID、年份、星期或类型格式错误。");
    }
    static int Numeric(JsonElement item,string key){
        if(!item.TryGetProperty(key,out var value)||value.ValueKind==JsonValueKind.Null)return 0;
        if(key=="weekday"&&value.ValueKind==JsonValueKind.Object)value=value.GetProperty("id");
        return Number(value);
    }
    static string Text(JsonElement item,string key){
        if(!item.TryGetProperty(key,out var field)||field.ValueKind==JsonValueKind.Null)return "";
        var raw=field.GetString()!;
        if(raw.Any(char.IsControl))throw Invalid("名称或日期中含控制字符。");
        return raw.Trim().Normalize(NormalizationForm.FormC);
    }
    static int Year(JsonElement item){
        var year=Numeric(item,"year");
        foreach(string field in new[]{"air_date","date"}){
            var date=Text(item,field);
            if(date is "" or "0000-00-00")continue;
            if(!DateOnly.TryParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var parsed)
               ||year!=0&&year!=parsed.Year)throw Invalid("放送日期无效或与年份冲突。");
            year=parsed.Year;
        }
        return year;
    }
    static int Merged(int a,int b){
        if(a!=0&&b!=0&&a!=b)throw Invalid("条目 ID、年份或星期与其他字段不一致。");
        return a==0?b:a;
    }
    static string Title(JsonElement item,string key,string alt){
        var a=Text(item,key);
        var b=Text(item,alt);
        if(a!=""&&b!=""&&a!=b)throw Invalid("同一条目的标题字段不一致。");
        return a==""?b:a;
    }
    static IEnumerable<BangumiEntry> Read(JsonElement array){
        var count=0;
        foreach(var group in array.EnumerateArray()){
            var grouped=group.TryGetProperty("items",out var children);
            int day=grouped?Numeric(group,"weekday"):0;
            if(grouped&&day is <1 or >7)throw Invalid("日历分组缺少星期 1–7。");
            IEnumerable<JsonElement> entries=grouped?children.EnumerateArray():new[]{group};
            foreach(var entry in entries){
                if(++count>Limit)throw Invalid("条目过多，请分批选择。");
                // v0 collection.type describes collection state, not the media type.
                var wrapped=entry.TryGetProperty("subject",out var subject);
                if(entry.TryGetProperty("subject_type",out var kind)&&Number(kind)!=2)continue;
                var item=wrapped?subject:entry;
                if(item.TryGetProperty("type",out kind)&&Number(kind)!=2)continue;
                var id=Merged(Numeric(item,"id"),Numeric(item,"Id"));
                if(entry.TryGetProperty("subject_id",out var link)){
                    if(Number(link)<=0)throw Invalid("无效的收藏条目 ID。");
                    id=Merged(id,Number(link));
                }
                var name=Title(item,"name","Name");
                var chinese=Title(item,"name_cn","Chinese");
                var weekday=Merged(day,Merged(Numeric(item,"air_weekday"),Numeric(item,"weekday")));
                yield return new(id,name,chinese,Merged(weekday,Numeric(item,"Weekday")),Merged(Year(item),Numeric(item,"Year")));
            }
        }
    }

    // Input is supplied by the user. No HTTP client, token, URL extraction or persistence of raw JSON.
    public static BangumiEntry[] Parse(string json){
        if(string.IsNullOrWhiteSpace(json)||Encoding.UTF8.GetByteCount(json)>8*1024*1024)
            throw Invalid("请选择非空、8 MiB 以内的 JSON 文件。");
        try{
            using var doc=JsonDocument.Parse(json.TrimStart('\uFEFF'),new JsonDocumentOptions{MaxDepth=30,AllowDuplicateProperties=false});
            var root=doc.RootElement;
            if(root.ValueKind==JsonValueKind.Object)root=root.GetProperty("data");
            return Unique(Read(root));
        }catch(Exception e)when(e is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException){
            throw Invalid("文件格式不符，请使用日历数组、动画名单数组或带 data 的收藏导出。");
        }
    }
}

public sealed partial class Store {
    void InitBangumi()=>Exec("""
        CREATE TABLE IF NOT EXISTS bangumi_calendar(
            subject INTEGER PRIMARY KEY,name TEXT NOT NULL,cn TEXT NOT NULL,day INTEGER NOT NULL,year INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS bangumi_binding(
            show_id TEXT PRIMARY KEY,subject INTEGER NOT NULL UNIQUE);
        """);

    public BangumiEntry[] BangumiEntries(){
        InitBangumi();
        using var q=Cmd("SELECT subject,name,cn,day,year FROM bangumi_calendar ORDER BY day=0,day,subject");
        using var r=q.ExecuteReader();
        var result=new List<BangumiEntry>();
        while(r.Read())result.Add(new(r.GetInt32(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetInt32(4)));
        return result.ToArray();
    }
    public void SaveBangumiCalendar(BangumiEntry[] entries){
        ArgumentNullException.ThrowIfNull(entries);
        var batch=BangumiCalendar.Unique(entries);
        Atomic(()=>{
            var prior=BangumiEntries().ToDictionary(x=>x.Id);
            int changes=0,expired=0;
            bool hasPlans=MigrationTable("shelf_schedule");
            foreach(var item in batch){
                var next=item;
                if(prior.TryGetValue(item.Id,out var old)){
                    if(old.Year!=0&&item.Year!=0&&old.Year!=item.Year||
                       old.Name!=""&&item.Name!=""&&old.Name!=item.Name||
                       old.Chinese!=""&&item.Chinese!=""&&old.Chinese!=item.Chinese)
                        throw new InvalidOperationException($"Bangumi 条目 {item.Id} 标题或年份冲突，本批未写入，请先核对。");
                    next=new(item.Id,item.Name==""?old.Name:item.Name,item.Chinese==""?old.Chinese:item.Chinese,
                        item.Weekday==0?old.Weekday:item.Weekday,item.Year==0?old.Year:item.Year);
                    if(next==old)continue;
                    if(hasPlans&&old.Weekday!=next.Weekday){
                        using var cmd=Cmd("""
                            UPDATE shelf_schedule SET state='已失效',note='日历更新日已变，请按新星期重新确认。'
                            WHERE subject=$0 AND weekday<>0 AND weekday<>$1 AND state='等待'
                            AND generation=(SELECT generation FROM control WHERE intent='simulation')
                            """,next.Id,next.Weekday);
                        expired+=cmd.ExecuteNonQuery();
                    }
                }
                Exec("INSERT OR REPLACE INTO bangumi_calendar VALUES($0,$1,$2,$3,$4)",next.Id,next.Name,next.Chinese,next.Weekday,next.Year);
                changes++;
            }
            if(expired>0)Event("SHELF_DAY_CHANGED",$"更新日变化，{expired} 条本机观察计划失效");
            if(changes!=0)Event("BANGUMI_IMPORT",$"本地名单更新 {changes} 条");
            return changes;
        });
    }

    public int? BangumiFor(string show){
        InitBangumi();
        using var query=Cmd("SELECT subject FROM bangumi_binding WHERE show_id=$0",show);
        return query.ExecuteScalar() is long value?checked((int)value):null;
    }
    public void BindBangumi(string show,int subject)=>Atomic(()=>BindBangumiCore(show,subject));
    bool BindBangumiCore(string show,int subject){
        if(Control().Intent!="stopped")throw new InvalidOperationException("请先全部停止，再确认关联。");
        if(!Shows().Any(x=>x.Id==show)||IsShowRemoved(show))throw new InvalidOperationException("请选择活动追番名单中的条目。");
        var existing=BangumiFor(show);
        if(existing==subject)return false;
        using var known=Cmd("SELECT 1 FROM bangumi_calendar WHERE subject=$0",subject);
        if(known.ExecuteScalar()==null)throw new InvalidOperationException("请从已保存的 Bangumi 名单中选择条目。");
        using var owner=Cmd("SELECT 1 FROM bangumi_binding WHERE subject=$0",subject);
        if(existing!=null||owner.ExecuteScalar()!=null)throw new InvalidOperationException("已有其他关联，请先复核并解除原关联。");
        Exec("INSERT INTO bangumi_binding VALUES($0,$1)",show,subject);
        Event("BANGUMI_BOUND",show+" → "+subject);
        return true;
    }
    public void UnbindBangumi(string show)=>Atomic(()=>{
        if(Control().Intent!="stopped")throw new InvalidOperationException("请先全部停止，再解除关联。");
        var subject=BangumiFor(show);
        if(subject==null)return false;
        PreserveNativeSubject(show,subject.Value);
        Exec("DELETE FROM bangumi_binding WHERE show_id=$0",show);
        Event("BANGUMI_UNBOUND",show+" → "+subject);
        return true;
    });
}

