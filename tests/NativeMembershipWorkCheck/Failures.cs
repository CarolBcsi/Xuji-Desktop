using Xuji.Core;

static partial class Program {
    static async Task RejectMembershipDrift(NativeCreator client,Platform fake,string database,
        NativeMembershipItem item,NativeAutoSlot grant){
        foreach(var (mode,field,phase) in new[]{("chapter","section.title","核序前"),
            ("owner","archive.mid","核序前"),("rename","archive.title","核序前"),
            ("sibling","season.cid","核序前"),("drift","member.cid","排序前复查")}){
            fake.Mode=mode;fake.Views=0;
            try{await client.ReconcileMembership(database,item,grant,default);throw new Exception("accepted "+mode);}
            catch(ArchiveRefreshRequiredException error){
                var detail=new CreatorFlowIssue("账号入集查漏").Details(error);
                Assert(detail.Contains(field)&&detail.Contains(phase)&&!detail.Contains(Name)&&
                    !detail.Contains("888")&&!detail.Contains("预告")&&NativeCreator.RetryMembershipItem(error),
                    "safe scoped diagnostic: "+mode+" "+detail);
            }
            Assert(fake.AddWrites==0&&fake.Writes==0&&!File.Exists(NativeMembershipWork.PathFor(database,99,72)),
                "mismatch cannot reserve or write");
        }
        fake.Mode="";
        Console.WriteLine("PASS owner, section, archive title, sibling CID and final CID guard before writes");
    }

    static async Task ChangedDuringReadback(NativeCreator client,Platform fake,string database,Store db,NativeAutoSlot grant){
        var pending=NativeMembershipWork.PathFor(database,99,72);
        var journal=File.ReadAllBytes(pending);
        var original=NativeMembershipWork.Read(pending)!;
        Assert(original.TargetCid==22&&original.MembersProof?.Length==64,"journal binds target and all members");
        foreach(var mode in new[]{"replaced","sibling","legacy"}){
            fake.Mode=mode;
            if(mode=="legacy")(original with{TargetCid=null,MembersProof=null}).Save(pending,false);
            var data=await client.Sync(null,default);
            var item=NativeMembershipAudit.Plan(db,99,data).Single(x=>x.Video.Aid==2);
            var current=File.ReadAllBytes(pending);
            try{await client.ReconcileMembership(database,item,grant,default);throw new Exception("cleared "+mode);}
            catch(ArchiveRefreshRequiredException e){
                Assert(e.Explanation.Contains("排序待核")&&File.ReadAllBytes(pending).SequenceEqual(current)&&
                    fake.Writes==1&&fake.AddWrites==0,"CID drift or legacy evidence remains fenced");
            }
        }
        File.WriteAllBytes(pending,journal);
        fake.Mode="";
        Console.WriteLine("PASS same AID but changed target or sibling CID cannot consume an earlier sort receipt");
    }

    static async Task MissingReads(NativeCreator client,Platform fake,string database,NativeMembershipItem item,
        NativeAutoSlot grant,string phase){
        var pending=NativeMembershipWork.PathFor(database,item.Uid,item.Collection);
        var journal=File.Exists(pending)?File.ReadAllBytes(pending):null;
        var snapshot=client.Directory;
        var writes=fake.Writes;
        var adds=fake.AddWrites;
        try{
            foreach(var endpoint in new[]{"/x/web-interface/view","/x2/creative/web/season","/x2/creative/web/season/section"}){
                fake.MissingEndpoint=endpoint;
                try{
                    await client.ReconcileMembership(database,item,grant,default);
                    throw new Exception("expected missing response: "+endpoint);
                }catch(InvalidDataException error){
                    Assert(NativeCreator.ResponseCode(error)==-404,"preserve platform response code: "+endpoint);
                    Assert(NativeCreator.ResponseEndpoint(error)==endpoint,"identify exact safe endpoint: "+endpoint);
                    Assert(NativeCreator.RetryMembershipItem(error)&&!NativeCreator.RequiresPause(error)&&!NativeCreator.NeedsLogin(error),
                        "missing item is deferred without an account-wide pause: "+endpoint);
                    var detail=new CreatorFlowIssue("账号入集查漏",101,2).Details(error);
                    Assert(detail.Contains("API "+endpoint)&&!detail.Contains("id=72")&&!detail.Contains("aid=2"),
                        "event details identify API path without query values: "+endpoint);
                }
                Assert(fake.Writes==writes&&fake.AddWrites==adds,"missing read never adds or sorts: "+endpoint);
                Assert(ReferenceEquals(snapshot,client.Directory),"missing read preserves directory snapshot: "+endpoint);
                Assert(journal==null?!File.Exists(pending):File.Exists(pending)&&File.ReadAllBytes(pending).SequenceEqual(journal),
                    "missing read preserves the existing write fence: "+endpoint);
                Console.WriteLine($"PASS {phase}: -404 at {endpoint}; exact endpoint, redacted query, no write, fence preserved");
            }
        }finally{fake.MissingEndpoint="";}
    }

    static async Task UncertainSort(NativeCreator client,Platform fake,Store db,string database,NativeAutoSlot grant){
        fake.Episodes=[10,2,1];fake.Writes=0;fake.Mode="disconnect";
        var snapshot=await client.Sync(null,default);
        var item=NativeMembershipAudit.Plan(db,99,snapshot).Single(x=>x.Video.Aid==2);
        try{
            await client.ReconcileMembership(database,item,grant,default);
            throw new Exception("expected lost sort response");
        }catch(System.Net.Http.HttpRequestException){}
        Assert(fake.Writes==1&&NativeMembershipWork.Pending(database,99).Single().Stage=="排序待核",
            "lost sort response leaves a durable fence");
        var pending=NativeMembershipWork.PathFor(database,99,72);
        var journal=File.ReadAllBytes(pending);
        fake.Mode="";
        snapshot=await client.Sync(null,default);
        item=NativeMembershipAudit.Plan(db,99,snapshot).Single(x=>x.Video.Aid==2);
        var result=await client.ReconcileMembership(database,item,grant,default);
        Assert(result.Contains("排序结果待核")&&fake.Writes==1&&File.ReadAllBytes(pending).SequenceEqual(journal),
            "unchanged remote order cannot resend an uncertain sort");
        await MissingReads(client,fake,database,item,grant,"pending sort");
        // Model a delayed server-side success, then observe it through a fresh directory.
        fake.Episodes=[1,2,10];
        snapshot=await client.Sync(null,default);
        item=NativeMembershipAudit.Plan(db,99,snapshot).Single(x=>x.Video.Aid==2);
        result=await client.ReconcileMembership(database,item,grant,default);
        Assert(result.Contains("确认")&&fake.Writes==1&&NativeMembershipWork.Pending(database,99).Length==0&&
            NativeMembershipWork.Completed(database,item,snapshot),"late sort acknowledgement clears fence without resending");
        Console.WriteLine("PASS lost sort response remains fenced; unchanged order is not resent; delayed success is independently confirmed");
    }
}
