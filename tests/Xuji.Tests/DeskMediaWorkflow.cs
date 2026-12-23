using Xuji.Core;

public static class DeskMediaWorkflow {
    public static async Task Run(string temp,string fixture,string worker,string ffmpeg,Action<bool,string> check){
        const string show="Sweep38";
        void Test(bool ok,string name)=>check(ok,"按季实片 · "+name);
        var sandbox=Directory.CreateDirectory(Path.Combine(temp,"desk-"+Guid.NewGuid().ToString("N"))).FullName;
        // Reuse the real queue fixture, but don't count its assertions twice.
        await SweepMediaTests.Run(sandbox,fixture,worker,ffmpeg,(ok,name)=>{
            if(!ok)throw new InvalidDataException("前置夹具失败："+name);
        });
        var queue=Path.Combine(Directory.GetDirectories(sandbox,"sweep-media-*").Single(),"queue");
        using var db=new Store(Path.Combine(queue,"offline.db"));
        var control=db.Control();
        var receipts=db.Submissions().ToArray();
        var deliveries=db.Deliveries().ToArray();
        var intakes=db.Intakes().ToDictionary(x=>x.Episode);
        var report=db.ReadDesk(show,1);
        Test(control.Intent=="stopped"&&report.Rows.Select(x=>x.Episode).SequenceEqual(new[]{1,2,3,4,5})&&
             report.Rows.All(x=>!x.CanReceive)&&report.Rows.Where(x=>x.Episode is 1 or 2 or 4)
                 .All(x=>x.IntakeId==0&&x.RenderId==0&&!x.Received&&!x.Completed),
             "双次后台停机后读全季，站点库存不冒充受管副本，不能重复接收");
        Test(new[]{"本机副本","成片记录","模拟回读"}.All(name=>
                 report.Metrics.Single(x=>x.Name==name) is {Count:2,Highest:5}),
             "跨源补中间缺口与新增集，三类证据各两条而非五条");
        foreach(var (n,source) in new[]{(3,"FSDM"),(5,"AniCh")}){
            var item=intakes[n];
            var row=report.Rows.Single(x=>x.Episode==n);
            var receipt=receipts.Single(x=>x.Episode==n);
            var delivery=deliveries.Single(x=>x.RenderId==item.RenderId);
            Test(row.Received&&row.Completed&&row.IntakeId==item.Id&&row.RenderId==item.RenderId&&
                 row.Submission=="模拟回读一致"&&row.Archive=="未核实"&&
                 delivery.Attempt==receipt.Attempt&&receipt.Aid==delivery.Aid&&delivery.Aid>0,
                 $"第 {n} 集工作台与收件、成片和回读编号对应，不推断线上归档");
            var journal=db.DeskJournal(show,1,n);
            Test(journal.Single(x=>x.Stage=="来源交接").Detail.Contains(source)&&
                 journal.Single(x=>x.Stage=="渲染").State=="已完成"&&
                 journal.Single(x=>x.Stage=="模拟投递").State=="回读一致"&&
                 journal.Single(x=>x.Stage=="模拟回执").State=="已受理",
                 $"第 {n} 集历史独立关联 {source} 与一次受理链");
            using(var local=await db.VerifyDeskClip(show,1,n,item.Id,false))
            using(var output=await db.VerifyDeskClip(show,1,n,item.Id,true)){
                Test(local.File==item.Local&&local.File!=item.Source&&local.Sha256==item.Digest&&
                     local.Bytes==item.Size&&local.IntakeId==item.Id&&!local.Rendered&&
                     output.File==item.Output&&output.Sha256==receipt.Version&&output.Sha256!=local.Sha256&&
                     output.Bytes==new FileInfo(item.Output).Length&&output.IntakeId==item.Id&&output.Rendered,
                     $"第 {n} 集可预览的副本与拼接片分别匹配到件和模拟受理指纹");
                Test(WriteBlocked(local.File)&&WriteBlocked(output.File),
                     $"第 {n} 集播放凭据存续期间禁止改写副本与成片");
            }
            bool rejected=false;
            var other=intakes.Values.Single(x=>x.Episode!=n);
            try{using var wrong=await db.VerifyDeskClip(show,1,n,other.Id,true);}
            catch(InvalidOperationException){rejected=true;}
            Test(rejected,$"第 {n} 集拒绝同季另一集的有效接收号");

            // Change only the temporary managed copy for E3 and the rendered clip for E5.
            bool rendered=n==5;
            string file=rendered?item.Output:item.Local;
            if(!Path.GetFullPath(file).StartsWith(Path.Combine(queue,"offline-intake")+Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("测试文件不在临时受管目录");
            var bytes=File.ReadAllBytes(file);
            var changed=(byte[])bytes.Clone();
            changed[changed.Length/2]^=1;
            rejected=false;
            try{
                File.WriteAllBytes(file,changed);
                using var altered=await db.VerifyDeskClip(show,1,n,item.Id,rendered);
            }catch(InvalidDataException){rejected=true;}
            finally{File.WriteAllBytes(file,bytes);}
            using var restored=await db.VerifyDeskClip(show,1,n,item.Id,rendered);
            Test(rejected&&restored.Sha256==(rendered?receipt.Version:item.Digest),
                 $"第 {n} 集{(rendered?"成片":"副本")}同长度换字节被拦，恢复后可重新校验");
        }
        Test(db.Control()==control&&db.Submissions().SequenceEqual(receipts)&&db.Deliveries().SequenceEqual(deliveries)&&
             db.Intakes().Count==2&&db.RenderJobs().Count==2&&db.Inbox().Count==2&&
             intakes.Values.All(x=>MediaEngine.Hash(x.Source)==x.Digest&&MediaEngine.Hash(x.Tail)==x.TailHash),
             "查历史、预览校验与拒绝后不重放、不启动、不改投递原件和尾段");
    }

    static bool WriteBlocked(string file){
        try{using var probe=File.Open(file,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);return false;}
        catch(IOException e) when((e.HResult&0xffff)==32){return true;}
    }
}
