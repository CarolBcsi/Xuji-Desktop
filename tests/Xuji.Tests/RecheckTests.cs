using Xuji.Core;
static class RecheckTests {
    sealed class Interrupted:IOfflinePlatform {
        public int Posts,Reads;
        public OfflineReceipt? Last;
        public string Mode="io";
        public Action? After;
        public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken ct){
            Posts++;
            Last=new(account,attempt,0,2001,"BV0000002001",DateTimeOffset.UtcNow);
            return Task.FromResult(Last);
        }
        public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken ct){
            Reads++;After?.Invoke();
            var r=Last!;
            return Task.FromResult<OfflineReceipt[]>(Mode switch{
                "empty"=>[],"duplicate"=>[r,r],"time"=>[r with{Completed=r.Completed.AddTicks(1)}],
                "io"=>throw new IOException("fixture"),"wrong"=>[r with{Aid=2002}],_=>[r]
            });
        }
    }
    public static async Task Run(string temp,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"verify-readback")).FullName;
        var db=Path.Combine(home,"main.db");
        var inputs=Directory.CreateDirectory(Path.Combine(home,"input")).FullName;
        var source=Path.Combine(inputs,"a.mp4");var tail=Path.Combine(inputs,"b.mp4");var output=Path.Combine(home,"final.mp4");
        File.WriteAllText(source,"a");File.WriteAllText(tail,"b");
        var api=new Interrupted();
        using(var s=new Store(db)){
            var id=s.EnsureMediaFixture();s.SetPermission(id,"upload",true);s.StartDrill();
            var job=s.EnqueueRender(id,source,tail,output,source,tail);
            var claimed=s.ClaimRender()!;
            File.WriteAllText(output,"synthetic video");
            s.FinishRender(claimed,new RenderEvidence(output,claimed.SourceHash,claimed.TailHash,MediaEngine.Hash(output),new MediaInfo(1,2,2,true,"synthetic")),"");
            s.BindDelivery(job,1,1);
            await s.ProcessDelivery(api,default);
            check(s.PendingReceipts().Single() is {Accepted:true,Failures:1,Reason:"READ_IO"}&&
                s.Deliveries().Single().State=="回读退避"&&s.SeasonAudits().Count==0,"recheck accepted survives I/O without claiming verification");
            File.Move(output,output+".archived");
            await s.ProcessDelivery(api,default);
            check(api.Reads==1&&api.Posts==1,"recheck honors first backoff without transmission");
        }
        using var store=new Store(db);
        var generation=store.Control().Generation;
        var previous=store.PendingReceipts().Single();
        store.Stop();
        check(!store.RequestReceiptCheck(previous,generation),"recheck stop rejects late click");
        store.StartDrill();
        check(!store.RequestReceiptCheck(previous,generation),"recheck restart invalidates old generation");
        generation=store.Control().Generation;
        foreach(var (mode,reason) in new[]{("empty","EMPTY"),("duplicate","DUPLICATE"),("wrong","MISMATCH"),("time","MISMATCH")}){
            api.Mode=mode;
            var selected=store.PendingReceipts().Single();
            check(store.RequestReceiptCheck(selected,generation)&&!store.RequestReceiptCheck(selected,generation),"recheck single-use manual request "+mode);
            await store.ProcessDelivery(api,default);
            var row=store.PendingReceipts().Single();
            check(row.Reason==reason&&row.Failures==selected.Failures+1&&row.NextCheck>DateTimeOffset.UtcNow&&api.Posts==1&&
                store.SeasonAudits().Count==0,"recheck withheld "+mode);
        }
        api.Mode="exact";api.After=()=>store.Stop();
        var item=store.PendingReceipts().Single();
        store.RequestReceiptCheck(item,generation);await store.ProcessDelivery(api,default);
        check(store.SeasonAudits().Count==0&&store.PendingReceipts().Count==1,"recheck stop during lookup fenced");
        api.After=null;store.StartDrill();
        await store.ProcessDelivery(api,default);
        check(store.SeasonAudits().Count==1&&store.PendingReceipts().Count==0&&store.Deliveries().Single().State=="回读一致"&&api.Posts==1&&
            store.Transfers().Count==1,"recheck exact receipt without media or retransmission schedules audit");
        var a=store.BeginOfflineSubmission("Demo",item.Show,1,3,"v1",store.Control().Generation);
        store.MarkSubmissionUnknown(a.Attempt);
        bool held=false;
        try{store.BeginOfflineSubmission("Demo",item.Show,1,3,"v2",store.Control().Generation);}catch(InvalidOperationException){held=true;}
        check(held&&store.PendingReceipts().Single().Attempt==a.Attempt,"recheck unknown cannot be bypassed with a new render");
        store.DeferRecovery(a.Attempt,DateTimeOffset.UtcNow,"NO_EXACT_RECEIPT");
        check(store.RequestReceiptCheck(store.PendingReceipts().Single(),store.Control().Generation)&&
            store.RecoveryCandidates(DateTimeOffset.UtcNow).Single().Attempt==a.Attempt,"recheck manual unknown lookup creates no additional intent");
    }
}
