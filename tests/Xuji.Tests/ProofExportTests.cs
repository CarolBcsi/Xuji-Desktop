using System.Text.Json;
using Xuji.Core;

public static class ProofExportTests {
    // Run callbacks inline so that cancellation happens during the export, not after it.
    sealed class Inline(Action<ProofProgress> action):IProgress<ProofProgress> {
        public void Report(ProofProgress update)=>action(update);
    }

    public static async Task Run(ProofSandbox box,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"交付导出 · "+label);
        static bool Keys(JsonElement row,params string[] keys)=>
            row.EnumerateObject().Select(x=>x.Name).Order(StringComparer.Ordinal)
                .SequenceEqual(keys.Order(StringComparer.Ordinal));
        static bool NoReceipt(JsonElement row)=>row.GetProperty("Aid").GetInt64()==0&&
            row.GetProperty("Bvid").GetString()==""&&row.GetProperty("Day").GetString()=="";
        var db=box.Db;
        var root=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(box.Database)!,
            "proof-export-"+Guid.NewGuid().ToString("N"))).FullName;
        string FileAt(string name)=>Path.Combine(root,name);
        async Task<bool> Refused(string name,ProofSheet sheet){
            var path=FileAt(name);
            try{await db.ExportDeliveryProof(path,sheet);return false;}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){
                return !File.Exists(path);
            }
        }
        var events=db.Events();
        var initial=db.ReadDeliveryProof("WeekA40",1,[4,2,3]);
        Test(await Refused("preview.json",initial),"只有账本摘要时不生成报告");
        var sheet=await db.VerifyDeliveryProof(initial);
        var destination=FileAt("星港 核对.json");
        var updates=new List<ProofProgress>();
        await db.ExportDeliveryProof(destination,sheet,new Inline(updates.Add));
        Test(updates.All(x=>x.Total==3)&&updates.Select(x=>x.Episode).Distinct().SequenceEqual([2,3,4])&&
            updates[^1].Done==3&&updates.Any(x=>x.Episode==3&&x.Stage=="独立模拟回查"),
            "导出前逐集重验全部选择并再次读取第三集独立模拟回执");

        var bytes=File.ReadAllBytes(destination);
        using var document=JsonDocument.Parse(bytes);
        var report=document.RootElement;
        var rows=report.GetProperty("Rows").EnumerateArray().ToArray();
        Test(Keys(report,"Scope","Season","Captured","Rows")&&report.GetProperty("Season").GetInt32()==1&&
            report.GetProperty("Captured").GetDateTimeOffset()!=default&&
            report.GetProperty("Scope").GetString()=="离线模拟不代表公开"&&
            rows.All(r=>Keys(r,"Episode","State","Bytes","Digest","Aid","Bvid","Day")),
            "整份 JSON 只含四个摘要字段和七个分集字段，标明离线范围");
        Test(rows.Select(x=>x.GetProperty("Episode").GetInt32()).SequenceEqual([2,3,4])&&
            rows.Where(r=>r.GetProperty("Episode").GetInt32()!=3).All(r=>NoReceipt(r)&&
                r.GetProperty("State").GetString()=="未出片"&&r.GetProperty("Bytes").GetInt64()==0&&
                r.GetProperty("Digest").GetString()==""),
            "未出片分集保留在原批次，不借用相邻成片摘要和模拟编号");
        var star=rows[1];
        var receipt=box.Submission;
        Test(star.GetProperty("State").GetString()=="模拟回查一致"&&
            star.GetProperty("Bytes").GetInt64()==new FileInfo(box.Output).Length&&
            star.GetProperty("Digest").GetString()==MediaEngine.Hash(box.Output)&&
            star.GetProperty("Aid").GetInt64()==receipt.Aid&&star.GetProperty("Bvid").GetString()==receipt.Bvid&&
            star.GetProperty("Day").GetString()==receipt.AcceptedDay,
            "模拟受理行字节和摘要对应实际成片，双编号和上海日期对应同一笔账");
        Test(new[]{sheet.Show,sheet.Title,sheet.Stamp,receipt.Attempt,receipt.Account,root,
            Path.GetFileName(box.Database),Path.GetFileName(box.Output)}.All(value=>
                !report.GetRawText().Contains(value,StringComparison.OrdinalIgnoreCase)),
            "报告不含番名、番库标识、确认戳、尝试号、账号、目录和本机文件名");

        var b=await db.VerifyDeliveryProof(db.ReadDeliveryProof("WeekB40",1,[3]));
        var other=FileAt("云帆.JSON");
        await db.ExportDeliveryProof(other,b);
        using var second=JsonDocument.Parse(File.ReadAllBytes(other));
        var cloud=second.RootElement.GetProperty("Rows").EnumerateArray().Single();
        Test(NoReceipt(cloud)&&cloud.GetProperty("State").GetString()=="仅成片"&&
            cloud.GetProperty("Digest").GetString()==b.Rows.Single().Digest&&cloud.GetProperty("Bytes").GetInt64()>0,
            "仅准备的另一番同号集可导出成片摘要，不误报模拟受理");
        bool collision=false;
        try{await db.ExportDeliveryProof(destination,b);}
        catch(IOException){collision=true;}
        Test(collision&&File.ReadAllBytes(destination).SequenceEqual(bytes)&&Directory.GetFiles(root).Length==2,
            "既有同名文件逐字节保留，冲突后不留下临时副本");
        Test(await Refused("empty.json",sheet with{Rows=[]})&&
            await Refused("partial.json",sheet with{Rows=[sheet.Rows[1]]})&&
            await Refused("changed.json",sheet with{Rows=sheet.Rows.Select(x=>x with{Aid=0}).ToArray()}),
            "拒绝空批次、截取单行和篡改受理编号的旧核验结果");
        Test(await Refused("bad.csv",sheet)&&await Refused("name~1.json",sheet)&&
            await Refused("报告\u202E.json",sheet)&&await Refused(" .json",sheet),
            "拒绝非 JSON、短名别名、方向控制符及空白文件名");
        using var cancel=new CancellationTokenSource();
        bool interrupted=false;
        try{
            await db.ExportDeliveryProof(FileAt("cancel.json"),sheet,
                new Inline(p=>{if(p.Done==1)cancel.Cancel();}),cancel.Token);
        }catch(OperationCanceledException){interrupted=cancel.IsCancellationRequested;}
        Test(interrupted&&Directory.GetFileSystemEntries(root).Order().SequenceEqual(new[]{destination,other}.Order())&&
            db.Events().SequenceEqual(events)&&db.Submissions().Single()==receipt,
            "首集重验后取消不生成部分报告或临时文件，不补写事件或重投");
    }
}
