using System.Text.Json;
namespace Xuji.Core;
public sealed partial class Store {
    sealed record ReviewedBinding(string Show,string Site,int Subject,string Name,string Chinese,int Year,string Confidence);
    public int ImportReviewedBindings(string json){
        var rows=JsonSerializer.Deserialize<ReviewedBinding[]>(json,new JsonSerializerOptions(JsonSerializerDefaults.Web){AllowDuplicateProperties=false,RespectRequiredConstructorParameters=true,RespectNullableAnnotations=true})??[];
        if(rows.Length is 0 or >200||rows.DistinctBy(x=>x.Show).Count()!=rows.Length||rows.DistinctBy(x=>x.Subject).Count()!=rows.Length)
            throw new InvalidDataException("核对名单为空、重复或过大。");
        var items=BangumiCalendar.Unique(rows.Select(x=>new BangumiEntry(x.Subject,x.Name,x.Chinese,0,x.Year)));
        return Atomic(()=>{
            ShelfStopped();
            var shows=Shows();
            var prior=BangumiEntries().ToDictionary(x=>x.Id);
            int count=0;
            foreach(var row in rows){
                if(row.Confidence!="high"||!shows.Any(x=>x.Id==row.Show&&x.Site==row.Site&&x.Tracking)||IsReviewBlocked(row.Show))
                    throw new InvalidDataException($"名单已变化或待复核：{row.Show}");
                var item=items.Single(x=>x.Id==row.Subject);
                if(prior.TryGetValue(row.Subject,out var old)){
                    if((old with{Weekday=0})!=item)throw new InvalidDataException($"日历资料不符：{row.Subject}");
                }else Exec("INSERT INTO bangumi_calendar VALUES($0,$1,$2,0,$3)",item.Id,item.Name,item.Chinese,item.Year);
                if(BindBangumiCore(row.Show,row.Subject))count++;
            }
            return count;
        });
    }
}
