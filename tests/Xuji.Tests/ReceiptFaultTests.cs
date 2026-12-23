using Xuji.Core;

public static class ReceiptFaultTests {
    sealed class Adapter : IOfflinePlatform {
        public int Submitted,Lookups;
        public Func<OfflineReceipt,OfflineReceipt> Send=x=>x;
        public Func<OfflineReceipt,OfflineReceipt[]> Lookup=x=>[x];
        public long Aid=701;
        OfflineReceipt Reply(string account,string attempt)=>new(account,attempt,0,Aid,"BV"+Aid.ToString("D10"),DateTimeOffset.UtcNow);
        public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken cancellation){
            Submitted++;return Task.FromResult(Send(Reply(account,attempt)));
        }
        public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken cancellation){
            Lookups++;return Task.FromResult(Lookup(Reply(account,attempt)));
        }
    }

    public static async Task Run(string temp,Action<bool,string> check){
        var file=Path.Combine(temp,"faults-"+Guid.NewGuid()+".db");
        using var s=new Store(file);
        const string show="intent",account="fixture-a";
        s.UpsertLibraryShow(show,"离线回查测试","",[],"");
        foreach(var key in new[]{"tracking","download","upload"})s.SetPermission(show,key,true);
        s.StartDrill();var g=s.Control().Generation;
        var fixture=new Adapter();
        var flow=new OfflineSubmissionFlow(s,fixture);
        Task<SubmissionRow> Execute(int episode,CancellationToken cancellation=default)=>flow.Execute(account,show,1,episode,"v1",g,cancellation);
        var accepted=await Execute(1);
        check(accepted.State=="accepted"&&accepted.Aid==701&&fixture.Submitted==1,"06-35 exact direct receipt");
        var baseline=fixture.Submitted;
        check(await Execute(1)==accepted&&fixture.Submitted==baseline&&fixture.Lookups==0,"06-35 accepted attempt idempotent");

        var episode=1;
        async Task Unknown(string label,Func<OfflineReceipt,OfflineReceipt> send){
            fixture.Aid++;fixture.Send=send;fixture.Lookup=_=>[];
            var before=fixture.Submitted;
            var row=await Execute(++episode);var next=await Execute(episode);
            check(row.State=="unknown"&&row.Aid==0&&row.Bvid==""&&next==row&&fixture.Submitted==before+1&&
                s.QuotaFor(account)==null,"06-35 ambiguous direct -> lookup only: "+label);
        }
        await Unknown("wrong account",x=>x with{Account="fixture-b"});
        await Unknown("wrong attempt",x=>x with{Attempt="another"});
        await Unknown("missing completion",x=>x with{Completed=default});
        await Unknown("completion predates saved intent",x=>x with{Completed=DateTimeOffset.UtcNow.AddMinutes(-2)});
        await Unknown("future completion",x=>x with{Completed=DateTimeOffset.UtcNow.AddMinutes(2)});
        await Unknown("out-of-range aid",x=>x with{Aid=9007199254740992});
        await Unknown("empty aid",x=>x with{Aid=0});
        await Unknown("bad bvid",x=>x with{Bvid=x.Bvid+"\n"});
        await Unknown("null return",_=>null!);
        await Unknown("account refusal mismatch",x=>x with{Account="other",Code=-702,Aid=0,Bvid=""});
        await Unknown("success IDs on refusal",x=>x with{Code=-702});
        await Unknown("duplicate aid",x=>x with{Aid=accepted.Aid});
        await Unknown("duplicate bvid",x=>x with{Bvid=accepted.Bvid});
        await Unknown("malformed data",_=>throw new InvalidDataException());
        await Unknown("format",_=>throw new FormatException());
        await Unknown("I/O",_=>throw new IOException());
        await Unknown("adapter timeout",_=>throw new TaskCanceledException());
        await Unknown("SQLite failure",_=>throw new Microsoft.Data.Sqlite.SqliteException("fixture",19));
        check(s.Submissions().Single(x=>x.State=="accepted")==accepted,"06-35 conflicts preserve original receipt");

        baseline=fixture.Submitted;
        var attempt=s.Submissions().Single(x=>x.Episode==episode).Attempt;
        async Task Pending(string label,Func<OfflineReceipt,OfflineReceipt[]> lookup){
            fixture.Lookup=lookup;
            var found=await Execute(episode);
            check(found.Attempt==attempt&&found.State=="unknown"&&fixture.Submitted==baseline,"06-35 lookup remains unknown: "+label);
        }
        await Pending("mixed accounts",x=>[x,x with{Account="other"}]);
        await Pending("mixed attempts",x=>[x,x with{Attempt="stale"}]);
        await Pending("duplicate identical",x=>[x,x]);
        await Pending("conflicting code",x=>[x,x with{Code=-702}]);
        await Pending("rejection not acceptance",x=>[x with{Code=-702,Aid=0,Bvid=""}]);
        await Pending("bad completion",x=>[x with{Completed=default}]);
        await Pending("bad aid",x=>[x with{Aid=0}]);
        await Pending("duplicate aid conflict",x=>[x with{Aid=accepted.Aid}]);
        await Pending("duplicate bvid conflict",x=>[x with{Bvid=accepted.Bvid}]);
        await Pending("null array",_=>null!);
        await Pending("null row",_=>[null!]);
        await Pending("I/O",_=>throw new IOException());
        await Pending("malformed JSON",_=>throw new System.Text.Json.JsonException());
        await Pending("timeout",_=>throw new TimeoutException());
        fixture.Lookup=x=>[x];
        using(var reopen=new Store(file)){
            var recovered=await new OfflineSubmissionFlow(reopen,fixture).Execute(account,show,1,episode,"v1",g);
            check(recovered.State=="accepted"&&recovered.Attempt==attempt&&fixture.Submitted==baseline,"06-35 unique exact recovery after restart without resubmit");
        }
        fixture.Aid++;
        using var stop=new CancellationTokenSource();
        fixture.Send=_=>{stop.Cancel();throw new OperationCanceledException(stop.Token);};
        bool cancelled=false;
        try{await Execute(++episode,stop.Token);}catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&s.Submissions().Single(x=>x.Episode==episode).State=="unknown","06-35 explicit cancellation remains recoverable");
        fixture.Send=x=>x with{Code=137022,Aid=0,Bvid=""};
        var held=await Execute(++episode);
        check(held.State=="throttled"&&s.QuotaFor(account)?.Code==137022,"06-35 exact explicit refusal still gates");
        check(s.CheckQuota(account,s.QuotaFor(account)!.Due,()=>0),"06-35 confirmed quota recovery");
        fixture.Send=x=>x;
        var resumed=await Execute(episode);
        check(resumed.State=="accepted"&&resumed.Attempt!=held.Attempt&&s.SubmissionIntentAt(resumed.Attempt)!=null,"06-35 fresh retry after confirmed refusal");
    }
}
