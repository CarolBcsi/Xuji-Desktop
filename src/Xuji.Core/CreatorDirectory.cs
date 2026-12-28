using System.Text.Json;

namespace Xuji.Core;

public sealed record DirectoryVideo(long Aid,string Bvid,string Title,int State,string Reason);
public sealed record DirectorySeason(long Id,string Title,int? State,int? Count,long[] Members,bool Complete);

// A directory contains observations, not approval to publish. "Pages" counts logical
// archive pages once, excluding the consistency pass and the per-season reads.
public sealed record CreatorDirectory(DateTimeOffset Captured,DirectoryVideo[] Videos,DirectorySeason[] Seasons,int Pages){
    static readonly object changedDuringRead=new();
    internal static bool Refreshable(Exception e)=>e.Data.Contains(changedDuringRead);
    static InvalidDataException ReadChanged(string message,Exception? inner=null)=>new(message,inner){Data={[changedDuringRead]=true}};
    static long Id(JsonElement value){
        long number=value.GetInt64();
        return number is >0 and <=9007199254740991?number:throw new InvalidDataException("无效编号。");
    }
    static string Title(JsonElement row){
        var text=row.GetProperty("title").GetString();
        if(string.IsNullOrWhiteSpace(text)||text.Length>1024||text.Any(char.IsControl))
            throw new InvalidDataException("标题缺失或异常。");
        return text;
    }
    static int? Optional(JsonElement row,string key)=>
        row.TryGetProperty(key,out var value)&&value.ValueKind!=JsonValueKind.Null?value.GetInt32():null;
    static int? Count(JsonElement row){
        var count=Optional(row,"count");
        return count is <0 or >ArchiveCapture.MaxRows?throw new InvalidDataException("成员数异常。"):count;
    }
    static JsonElement Parse(string json){
        if(string.IsNullOrWhiteSpace(json)||json.Length>8*1024*1024)
            throw new InvalidDataException("响应为空或过大。");
        using var document=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=12,AllowDuplicateProperties=false});
        var root=document.RootElement;
        var code=root.GetProperty("code").GetInt32();
        if(code!=0){
            string problem=code switch {
                -702 or -412 or -509 or -352 or 429=>"访问受限，请暂停同步并稍后再试",
                -101 or 401=>"登录已失效，请在创作中心重新登录",
                _=>"平台未返回有效数据"
            };
            throw new InvalidDataException($"{problem}（{code}）。");
        }
        return root.Clone();
    }

    // The caller owns the account, request pacing, cancellation and UI affinity.
    // No retries or partial success on failed pages. Compare IDs and fields, not
    // list order: uploads of equal timestamp can be reordered between pages.
    public static async Task<CreatorDirectory> ReadAsync(Func<string,int,long,CancellationToken,Task<string>> fetch,
        IProgress<string>? progress=null,CancellationToken token=default){
        ArgumentNullException.ThrowIfNull(fetch);
        var start=DateTimeOffset.UtcNow;
        string location="准备同步";
        int pages=0;
        async Task<JsonElement> Request(string label,string kind,int page,long id=0){
            location=label;
            token.ThrowIfCancellationRequested();
            progress?.Report(label);
            string json=await fetch(kind,page,id,token);
            token.ThrowIfCancellationRequested();
            return Parse(json);
        }
        async Task Scan(bool verify,bool archive,int expected,Action<JsonElement,int> accept){
            string kind=archive?"videos":"seasons";
            string name=archive?"稿件":"合集";
            int size=archive?50:100,total=-1,seen=0;
            for(int page=1;page==1||seen<total;page++){
                string label=$"{(verify?"复核":"读取")}{name}第 {page} 页";
                var data=await Request(label,kind,page);
                int n=data.GetProperty("total").GetInt32();
                if(n<0||n>(archive?10000:2000))throw new InvalidDataException("总数异常或超出分页上限，已停止。");
                // A just-accepted post can move the first row of the next page.
                // Discard the whole observation; never infer a missing post here.
                if(total>=0&&total!=n||verify&&n!=expected)throw ReadChanged($"{name}总数在同步期间发生变化。");
                total=n;
                var rows=data.GetProperty("rows");
                if(archive&&rows.GetArrayLength()<Math.Min(size,total-seen))
                    throw ReadChanged("稿件分页缺行，丢弃整批目录后重新核对。");
                if(rows.GetArrayLength()!=Math.Min(size,total-seen))
                    throw new InvalidDataException("分页条数与总数不符，不能据此判定缺失。");
                foreach(var row in rows.EnumerateArray())accept(row,page);
                seen+=rows.GetArrayLength();
                if(!verify&&archive)pages=page;
                progress?.Report($"{label} · {seen}/{total}");
            }
        }
        var videos=new Dictionary<long,DirectoryVideo>();
        var seasons=new Dictionary<long,DirectorySeason>();
        async Task Lists(bool verify){
            var originalBvs=verify?videos.Values.Select(v=>v.Bvid).ToHashSet(StringComparer.Ordinal):null;
            var aids=new Dictionary<long,int>();
            var bvids=new HashSet<string>(StringComparer.Ordinal);
            var ids=new HashSet<long>();
            await Scan(verify,true,videos.Count,(row,page)=>{
                var aid=Id(row.GetProperty("aid"));
                string? bv=row.GetProperty("bvid").GetString();
                if(bv is not {Length:12}||!bv.StartsWith("BV",StringComparison.Ordinal)||!bv.All(char.IsAsciiLetterOrDigit))
                    throw new InvalidDataException("稿件缺少有效 BVID。");
                string reason=row.TryGetProperty("reason",out var field)?field.GetString()??"":"";
                if(reason.Length>4096)throw new InvalidDataException("稿件状态说明异常。");
                var entry=new DirectoryVideo(aid,bv,Title(row),row.GetProperty("state").GetInt32(),reason);
                if(!aids.TryAdd(aid,page)){
                    if(aids[aid]==page-1&&videos.GetValueOrDefault(aid)==entry)
                        throw ReadChanged($"稿件 {aid} 在相邻两页重叠，需重新读取完整目录。");
                    throw new InvalidDataException("稿件 AID 重复或身份冲突。");
                }
                if(!bvids.Add(bv))throw new InvalidDataException("稿件 BVID 重复。");
                if(!verify)videos.Add(aid,entry);
                else if(videos.GetValueOrDefault(aid)!=entry){
                    if(videos.GetValueOrDefault(aid) is {} original&&original.Bvid==entry.Bvid&&original.Title==entry.Title)
                        throw ReadChanged($"稿件 {aid} 在同步期间变更了审核状态。");
                    if(!videos.ContainsKey(aid)&&!originalBvs!.Contains(entry.Bvid))
                        throw ReadChanged("核对期间稿件列表发生替换，需重新读取完整目录。");
                    throw new InvalidDataException($"稿件 {aid} 的身份、标题或状态发生变化。");
                }
            });
            if(aids.Count!=videos.Count)throw new InvalidDataException("两次稿件总数不一致。");
            await Scan(verify,false,seasons.Count,(row,_)=>{
                var id=Id(row.GetProperty("id"));
                if(!ids.Add(id))throw new InvalidDataException("合集 ID 重复。");
                string title=Title(row);
                int? state=Optional(row,"state"),count=Count(row);
                if(!verify)seasons.Add(id,new(id,title,state,count,[],false));
                else if(!seasons.TryGetValue(id,out var old)||old.Title!=title||old.State!=state)
                    throw new InvalidDataException($"合集 {id} 的身份、标题或状态发生变化。");
                else if(old.Count!=count){
                    if(old.Count!=null&&count!=null)throw ReadChanged($"合集 {id} 的成员数在同步期间变化。");
                    throw new InvalidDataException($"合集 {id} 的计数无法核实。");
                }
            });
            if(ids.Count!=seasons.Count)throw new InvalidDataException("两次合集总数不一致。");
        }
        try{
            await Lists(false);
            var details=new List<DirectorySeason>(seasons.Count);
            var owners=new Dictionary<long,long>();
            var conflicts=new HashSet<long>();
            int sum=0;
            foreach(var season in seasons.Values){
                var data=await Request($"合集 {season.Id} 成员 · {details.Count+1}/{seasons.Count}","members",1,season.Id);
                if(Id(data.GetProperty("id"))!=season.Id||Title(data)!=season.Title)
                    throw new InvalidDataException("合集详情与目录身份不符。");
                int? count=Count(data)??season.Count;
                bool present=data.TryGetProperty("members",out var memberList)&&memberList.ValueKind==JsonValueKind.Array;
                int length=present?memberList.GetArrayLength():0;
                if((sum+=length)>ArchiveCapture.MaxRows)throw new InvalidDataException("全量合集成员超过处理上限。");
                long[] members=present?memberList.EnumerateArray().Select(Id).ToArray():[];
                bool complete=present&&count==length&&(season.Count==null||season.Count==length);
                foreach(long aid in members){
                    if(!videos.ContainsKey(aid))complete=false;
                    if(!owners.TryAdd(aid,season.Id)){
                        conflicts.Add(owners[aid]);
                        conflicts.Add(season.Id);
                    }
                }
                details.Add(season with{Count=count,Members=members,Complete=complete});
            }
            await Lists(true);
            token.ThrowIfCancellationRequested();
            if(DateTimeOffset.UtcNow-start>TimeSpan.FromMinutes(20))
                throw new InvalidDataException("整批采集跨度超过 20 分钟，请重新同步。");
            var result=details.Select(s=>conflicts.Contains(s.Id)?s with{Complete=false}:s).ToArray();
            progress?.Report($"已复核 {videos.Count} 份稿件、{result.Length} 个合集；成员待核 {result.Count(s=>!s.Complete)} 个。");
            return new(start,videos.Values.ToArray(),result,pages);
        }catch(OperationCanceledException)when(token.IsCancellationRequested){throw;}
        catch(InvalidDataException e)when(NativeCreator.NeedsLogin(e)||NativeCreator.RequiresPause(e)){throw;}
        catch(Exception e)when(e is not OutOfMemoryException){
            var reason=e is InvalidDataException?e.Message:
                e is OperationCanceledException or TimeoutException?"读取超时。":
                e is JsonException or KeyNotFoundException or FormatException or InvalidOperationException?"缺少业务字段、格式异常或采集条件已改变。":
                "读取失败，请核实连接及登录状态。";
            string failure=$"{location}：{reason}";
            progress?.Report(failure);
            if(Refreshable(e)||e is HttpRequestException or TimeoutException or OperationCanceledException)
                throw ReadChanged(failure,e);
            // Keep the typed platform reason for the caller's limited read
            // recovery (e.g. one unavailable collection). Never retain URLs.
            throw new InvalidDataException(failure,NativeCreator.ResponseCode(e)!=null?e:null);
        }
    }
}
