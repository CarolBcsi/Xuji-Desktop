using System.Text.Json;

namespace Xuji.Core;

// Independent file transfers may overlap. Only one submission can be in
// the final account recheck and receipt-writing section at any time.
internal sealed class PostingBatchGate(long uid) : IDisposable {
    readonly SemaphoreSlim serial=new(1,1);
    readonly List<NativePost> accepted=[];
    bool blocked;
    internal Turn CreateTurn(CreatorQueueItem item)=>new(this,item);
    internal sealed class Turn(PostingBatchGate owner,CreatorQueueItem item):IDisposable{
        bool entered,completed;
        internal async Task EnterAsync(CancellationToken token){
            if(entered)throw new InvalidOperationException("本稿已核对过一次。");
            await owner.serial.WaitAsync(token).ConfigureAwait(false);
            entered=true;
            if(owner.blocked)throw new InvalidDataException("上一条稿件未收到明确回执，已停止本批提交。");
            token.ThrowIfCancellationRequested();
        }
        internal void Accepted(NativePost receipt){
            if(!entered||completed||receipt.Uid!=owner.Uid||receipt.Collection.ToString()!=item.Collection||
               receipt.Title!=item.Title||receipt.Episode!=item.Episode||receipt.Stage!="已受理"||
               receipt.Aid<=0||receipt.Bvid.Length!=12||receipt.Sha256!=(item.Parts?[0].Sha256??item.FreshSha256)||
               owner.accepted.Any(p=>p.Aid==receipt.Aid||p.Bvid==receipt.Bvid))
                throw new InvalidDataException("批次回执不一致，保留记录待核。");
            owner.accepted.Add(receipt);completed=true;
        }
        public void Dispose(){
            if(!entered)return;
            entered=false;
            if(!completed)owner.blocked=true;
            owner.serial.Release();
        }
    }
    long Uid=>uid;
    internal async Task RecheckAsync(CreatorDirectory directory,Func<int,Task<string>> fetch,Action guard){
        if(accepted.Count==0){await NativeCreator.RecheckArchives(directory,fetch,guard);return;}
        // Account pages can acquire exactly the newly accepted AIDs. Remove only
        // verified identities from this batch, then recheck the entire old snapshot.
        var remaining=accepted.ToDictionary(x=>x.Aid);
        var original=directory.Videos.Select(x=>x.Aid).ToHashSet();
        var rows=new List<JsonElement>();
        int total=-1,pages=1;
        InvalidDataException Changed()=>new("批内复核发现其他目录变更，已停止提交。");
        for(int page=1;page<=pages;page++){
            guard();
            using var doc=JsonDocument.Parse(await fetch(page).ConfigureAwait(false));
            var body=doc.RootElement;
            if(body.GetProperty("code").GetInt32()!=0)throw Changed();
            int reported=body.GetProperty("total").GetInt32();
            if(page==1){
                if(reported<original.Count||reported>original.Count+accepted.Count||reported>10000)throw Changed();
                total=reported;pages=Math.Max(1,(total+49)/50);
            }
            var items=body.GetProperty("rows");
            if(reported!=total||items.GetArrayLength()!=Math.Min(50,total-(page-1)*50))throw Changed();
            foreach(var row in items.EnumerateArray()){
                var aid=row.GetProperty("aid").GetInt64();
                if(original.Contains(aid)){rows.Add(row.Clone());continue;}
                if(!remaining.Remove(aid,out var receipt)||receipt.Uid!=uid||
                    row.GetProperty("bvid").GetString()!=receipt.Bvid||row.GetProperty("title").GetString()!=receipt.Title||
                    !row.GetProperty("state").TryGetInt32(out _))throw Changed();
            }
        }
        if(rows.Count!=directory.Videos.Length)throw Changed();
        await NativeCreator.RecheckArchives(directory,i=>Task.FromResult(JsonSerializer.Serialize(new{
            code=0,total=rows.Count,rows=rows.Skip((i-1)*50).Take(50)})),guard).ConfigureAwait(false);
    }
    public void Dispose()=>serial.Dispose();
}
