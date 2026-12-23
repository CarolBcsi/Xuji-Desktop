using System.Globalization;
using System.Security.Cryptography;
using Xuji.Core;

public static class ProofFlowTests {
    // The worker has already stopped. No task, transfer or receipt is seeded here.
    public static async Task Run(ProofSandbox box,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40";
        void Test(bool ok,string label)=>check(ok,"交付实核 · "+label);
        static bool NoReceipt(ProofRow r)=>!r.Confirmed&&r.Aid==0&&r.Bvid==""&&r.Day=="";
        static string FileDigest(string path){
            if(!File.Exists(path))return "absent";
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            return Convert.ToHexString(SHA256.HashData(file));
        }
        // Include durable WAL frames, not SQLite's transient shared-memory locks.
        string[] Snap()=>new[]{box.Database,box.Platform}
            .SelectMany(path=>new[]{path,path+"-wal",path+"-journal"}).Select(FileDigest).ToArray();
        var db=box.Db;
        var control=db.Control();
        var events=db.Events();
        var initial=Snap();
        var submission=box.Submission;
        var before=db.ReadDeliveryProof(a,1,[2,3,4]);
        Test(!before.Verified&&before.Intent=="stopped"&&before.Generation==control.Generation&&
            before.Show==a&&before.Season==1&&before.Rows.Select(x=>x.Episode).SequenceEqual([2,3,4])&&
            before.Rows.Single(r=>r.Completed) is {Episode:3,State:"待核验"}&&before.Rows.All(NoReceipt),
            "初读仅列所选三集，账本中已有受理也不提前显示已确认或双编号");
        Test(before.Rows.Where(r=>r.Episode!=3).All(r=>!r.Completed&&r.State=="未出片")&&
            db.Control()==control&&db.Events().SequenceEqual(events)&&Snap().SequenceEqual(initial),
            "其余两集仅有库存线索，不当成出片；初读不写主库和模拟平台");

        var verified=await db.VerifyDeliveryProof(before);
        var star=verified.Rows.Single(x=>x.Episode==3);
        Test(verified.Verified&&verified.Show==a&&verified.Season==1&&verified.Rows.Length==3&&
            verified.Rows.Count(x=>x.Confirmed)==1&&star is {State:"模拟回查一致",Completed:true,Confirmed:true,Review:false}&&
            verified.Rows.Where(r=>r.Episode!=3).All(r=>r.State=="未出片"&&!r.Completed&&NoReceipt(r)),
            "同批混合未出片集时，仅星港第三集核得模拟受理");
        var digest=MediaEngine.Hash(box.Output);
        var size=new FileInfo(box.Output).Length;
        Test(star.Bytes==size&&star.Digest==digest&&digest==submission.Version&&
            star.Origin==before.Rows.Single(x=>x.Episode==3).Origin&&star.Origin is "FSDM" or "原站 FSDM",
            "实际成片字节和完整指纹对应原站交接来源与该次受理版本");
        var blocks=ProofPlatform.Blocks(box.Database,digest);
        using(var file=File.OpenRead(box.Output)){
            var data=new byte[4*1024*1024];
            int index=0;
            while(file.Position<file.Length){
                long offset=file.Position;
                int count=(int)Math.Min(data.Length,file.Length-offset);
                await file.ReadExactlyAsync(data.AsMemory(0,count));
                string hash=Convert.ToHexString(SHA256.HashData(data.AsSpan(0,count)));
                if(index>=blocks.Length||blocks[index++]!=new ProofBlock(offset,count,hash))
                    throw new InvalidDataException("独立平台分块与实际成片不符。");
            }
            Test(index>0&&index==blocks.Length&&blocks.Sum(x=>x.Length)==star.Bytes,
                "逐块重算独立平台偏移、长度和摘要，连续覆盖整片无多余分块");
        }
        var receipt=ProofPlatform.Read(box.Database,submission.Account,submission.Attempt).Single();
        Test(receipt.Code==0&&receipt.Account==submission.Account&&receipt.Attempt==submission.Attempt&&
            receipt.Aid==star.Aid&&receipt.Bvid==star.Bvid&&star.Aid==submission.Aid&&star.Bvid==submission.Bvid&&
            star.Day==submission.AcceptedDay&&star.Day==receipt.Completed.ToOffset(TimeSpan.FromHours(8))
                .ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
            "按账号和原尝试回查唯一成功记录，双编号与上海受理日逐项吻合");
        var other=db.ReadDeliveryProof(b,1,[3]);
        var cloud=(await db.VerifyDeliveryProof(other)).Rows.Single();
        string cloudOutput="";
        db.ReadHome(()=>cloudOutput=db.RenderJobs().Single(r=>r.Show==b).Output);
        Test(cloud is {State:"仅成片",Completed:true,Episode:3}&&NoReceipt(cloud)&&
            cloud.Digest==MediaEngine.Hash(cloudOutput)&&cloud.Digest!=digest&&
            cloud.Bytes==new FileInfo(cloudOutput).Length&&cloud.Origin=="xfdmnext",
            "云帆同号第三集核得独立成片，不借用星港的来源、摘要或模拟回执");
        var repeat=(await db.VerifyDeliveryProof(verified)).Rows.Single(x=>x.Episode==3);
        var fresh=db.ReadDeliveryProof(a,1,[3]);
        Test(repeat.Confirmed&&repeat.Digest==star.Digest&&repeat.Aid==star.Aid&&repeat.Bvid==star.Bvid&&
            !fresh.Verified&&fresh.Rows.Single().State=="待核验"&&NoReceipt(fresh.Rows.Single()),
            "重新实核得到同一笔回执，普通刷新不继承上次核验结论");
        Test(db.Control()==control&&db.Events().SequenceEqual(events)&&Snap().SequenceEqual(initial),
            "反复核验和刷新保持停机，无新增事件，主库与独立平台持久文件逐字节不变");
    }
}
