using System.Text.Json;

namespace Xuji.Core;

// Input is the "data" of a successful account-scoped season/section response.
// null members means unknown; only [] with a verified count can mean empty.
public sealed record NativeMembers(long Id,string Title,int? Count,long[]? Members,long? OnlySection){
    public string Project()=>JsonSerializer.Serialize(new{code=0,id=Id,title=Title,count=Count,members=Members});
    static JsonElement Field(JsonElement row,string name)=>
        row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(name,out var value)?value:default;
    static bool Missing(JsonElement v)=>v.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null;
    static JsonElement List(JsonElement row,string key){
        var v=Field(row,key);
        return v.ValueKind==JsonValueKind.Object?Field(v,key):v;
    }
    static long Number(JsonElement v)=>v.ValueKind==JsonValueKind.Number&&v.TryGetInt64(out long n)&&
        n is >0 and <=9007199254740991?n:throw new InvalidDataException("合集、分节或稿件编号异常。");
    static int? Size(JsonElement row){
        int? result=null;
        foreach(string k in new[]{"epCount","ep_count","episode_count"}){
            var value=Field(row,k);
            if(Missing(value))continue;
            if(value.ValueKind!=JsonValueKind.Number||!value.TryGetInt32(out int number)||
               number is <0 or >ArchiveCapture.MaxRows||result!=null&&result!=number)
                throw new InvalidDataException("合集成员计数异常。");
            result=number;
        }
        return result;
    }
    static bool Available(JsonElement item){
        var state=Field(item,"state");
        return Missing(state)||state.ValueKind==JsonValueKind.Number&&state.TryGetInt32(out var v)&&v>=0;
    }
    public static async Task<NativeMembers> ReadAsync(long id,long uid,JsonElement data,
        Func<long,CancellationToken,Task<JsonElement>> section,CancellationToken token){
        token.ThrowIfCancellationRequested();
        void Match(JsonElement row,string key,long target){
            var v=Field(row,key);
            if(!Missing(v)&&Number(v)!=target)throw new InvalidDataException("采集期间账号或合集归属发生变化。");
        }
        void Verify(JsonElement row,long expected){
            if(Number(Field(row,"id"))!=expected)throw new InvalidDataException("合集或分节编号不匹配。");
            Match(row,"mid",uid);
            Match(row,"seasonId",id);
            Match(row,"season_id",id);
        }
        var season=Field(data,"season");
        if(uid<=0)throw new InvalidDataException("没有当前账号标识。");
        Match(data,"mid",uid);
        Verify(season,id);
        var name=Field(season,"title");
        string? title=name.ValueKind==JsonValueKind.String?name.GetString():null;
        if(string.IsNullOrWhiteSpace(title)||title.Length>1024||title.Any(char.IsControl))
            throw new InvalidDataException("合集标题异常。");
        int? total=Size(season);
        NativeMembers Unknown()=>new(id,title,total,null,null);
        var groups=List(data,"sections");
        if(groups.ValueKind!=JsonValueKind.Array||groups.GetArrayLength()>2000)return Unknown();
        if(groups.GetArrayLength()==0)return total==0?new(id,title,0,[],null):Unknown();
        var seen=new HashSet<long>();
        var aids=new HashSet<long>();
        var ordered=new List<long>();
        var observedCids=new Dictionary<long,long>();
        var labels=new Dictionary<long,NativeMemberTitles.Label>();
        bool counts=true;
        long? only=null;
        foreach(var g in groups.EnumerateArray()){
            token.ThrowIfCancellationRequested();
            var group=Field(g,"section");
            if(Missing(group))group=g;
            if(Missing(Field(group,"id")))return Unknown();
            long sid=Number(Field(group,"id"));
            if(!seen.Add(sid))return Unknown();
            Verify(group,sid);
            int? count=Size(group);
            if(groups.GetArrayLength()==1)count??=total;
            var items=List(g,"episodes");
            var info=group;
            if((groups.GetArrayLength()==1&&Missing(Field(group,"seasonId"))&&Missing(Field(group,"season_id")))||
               (items.ValueKind!=JsonValueKind.Array&&count!=0)||
               (items.ValueKind==JsonValueKind.Array&&count!=null&&items.GetArrayLength()<count)){
                var detail=await section(sid,token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                Match(detail,"mid",uid);
                info=Field(detail,"section");
                Verify(info,sid);
                var actual=Size(info);
                if(actual!=null&&count!=null&&actual!=count)return Unknown();
                count??=actual;
                items=List(detail,"episodes");
            }
            if(count==null)counts=false;
            if(groups.GetArrayLength()==1&&Available(season)&&Available(group)&&Available(info)&&
               (!Missing(Field(group,"seasonId"))||!Missing(Field(group,"season_id"))||
                !Missing(Field(info,"seasonId"))||!Missing(Field(info,"season_id"))))
                only=sid;
            if(Missing(items)&&count==0)continue;
            if(items.ValueKind!=JsonValueKind.Array||count!=null&&items.GetArrayLength()!=count||
               items.GetArrayLength()>ArchiveCapture.MaxRows-ordered.Count)return Unknown();
            foreach(var entry in items.EnumerateArray()){
                token.ThrowIfCancellationRequested();
                Match(entry,"sectionId",sid);
                Match(entry,"section_id",sid);
                var direct=Field(entry,"aid");
                var archive=Field(entry,"archive");
                var nested=Field(archive,"aid");
                if(Missing(direct)&&Missing(nested))return Unknown();
                long aid=Number(Missing(direct)?nested:direct);
                Match(archive,"aid",aid);
                if(!aids.Add(aid))return Unknown();
                ordered.Add(aid);
                // The entry title is independent of archive.title. The latter
                // is only a cross-check, never a fallback for a missing label.
                bool Owner(JsonElement row)=>Missing(Field(row,"mid"))||
                    Field(row,"mid") is {ValueKind:JsonValueKind.Number} owner&&owner.TryGetInt64(out var user)&&user==uid;
                if(Owner(entry)&&Owner(archive)&&Field(entry,"title") is {ValueKind:JsonValueKind.String} value&&
                   value.GetString() is {Length:>0 and <=1024} display&&!string.IsNullOrWhiteSpace(display)&&!display.Any(char.IsControl)){
                    string? Optional(JsonElement field)=>Missing(field)?null:field.ValueKind==JsonValueKind.String?field.GetString():"";
                    long IdOrZero(string field)=>Field(entry,field) is {ValueKind:JsonValueKind.Number} n&&n.TryGetInt64(out var key)&&
                        key is >0 and <=9007199254740991?key:0;
                    labels.Add(aid,new(display,Optional(Field(archive,"title")),Optional(Field(archive,"bvid")),Optional(Field(entry,"bvid")),
                        sid,IdOrZero("id"),IdOrZero("cid")));
                }
                if(Field(entry,"cid") is {ValueKind:JsonValueKind.Number} cid&&cid.TryGetInt64(out var rawCid)&&
                    rawCid is >0 and <=9007199254740991&&
                    (Missing(Field(entry,"mid"))||Field(entry,"mid") is {ValueKind:JsonValueKind.Number} mid&&mid.TryGetInt64(out var m)&&m==uid))
                    observedCids[aid]=rawCid;
            }
        }
        if(counts)total??=ordered.Count;
        if(total!=null&&total!=ordered.Count)return Unknown();
        var result=new NativeMembers(id,title,total,ordered.ToArray(),total==ordered.Count?only:null);
        if(total==ordered.Count&&observedCids.Count>0)ExistingPartOutline.RememberMembers(result,uid,observedCids);
        if(total==ordered.Count&&labels.Count>0)NativeMemberTitles.Remember(result,uid,labels);
        return result;
    }
}
