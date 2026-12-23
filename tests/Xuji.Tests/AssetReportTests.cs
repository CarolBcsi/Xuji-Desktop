using Xuji.Core;

static class AssetReportTests {
    public static async Task Run(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"asset-report-"+Guid.NewGuid().ToString("N"))).FullName;
        var src=Directory.CreateDirectory(Path.Combine(root,"来源")).FullName;
        string[] names=["南桥 第一话.mp4","蓝光 第01集 IQ.mp4","蓝光 第一话 iq(1).mp4"];
        string[] extra=["=加法,素材.mp4"," +待核.mp4","＠未选.mkv","-旁白.mp4","冲突 第一话.mp4","冲突 第1集.mp4"];
        foreach(var name in names.Concat(extra))File.WriteAllText(Path.Combine(src,name),name==names[2]?names[1]:name);
        var originals=Directory.GetFiles(src).ToDictionary(x=>x,x=>MediaEngine.Hash(x));
        var dbfile=Path.Combine(root,"assets.db");
        using var db=new Store(dbfile);
        void Ok(bool result,string msg)=>check(result,"03-20.03 "+msg);
        static async Task<bool> Deny(Func<Task> action){
            try{await action();return false;}catch(Exception e)when(e is InvalidOperationException or IOException or OperationCanceledException){return true;}
        }
        var first=await db.ExportAssetReport(src,names);
        var folder=Path.GetDirectoryName(first)!;
        var csv=File.ReadAllText(first);
        Ok(folder==Path.Combine(root,"reports","assets")&&File.ReadAllBytes(first).Take(3).SequenceEqual(new byte[]{239,187,191}),"independent UTF-8 BOM CSV, never next to media");
        Ok(extra.Take(4).All(x=>csv.Contains("\"'"+x+"\""))&&csv.Contains("内容冲突")&&csv.Contains("未选保留"),"CSV quotes comma and shields formula prefixes, hidden conflicts included");
        Ok(await Deny(()=>db.ExportAssetReport(root,[]))&&await Deny(()=>db.CopyAssets(root,names)),"ancestor of app outputs refused");
        Ok(await Deny(()=>db.ExportAssetReport(src,[],token:new CancellationToken(true)))&&
            await Deny(()=>db.ExportAssetReport(src,["missing.mp4"]))&&Directory.GetFiles(folder).Length==1,"cancel and stale selection publish no file");
        var work=await db.CopyAssets(src,names);
        var plan=await db.PreviewAssets(work,[names[0]],false);
        string Here(string name)=>Path.Combine(work,name);
        var move=plan.Rows[0];
        var preview=File.ReadAllText(await db.ExportAssetReport(work,[],true,plan));
        Ok(preview.Contains("操作预览")&&preview.Contains(plan.Id)&&preview.Contains(move.Digest)&&preview.Contains(extra[0])&&
            File.Exists(Here(move.Name))&&!File.Exists(Here(move.Target)),"verified preview plus unselected origin entries; no movement");
        var forged=plan with{Rows=[move with{Target="escaped.mp4"}]};
        Ok(await Deny(()=>db.ExportAssetReport(work,[],true,forged))&&await Deny(()=>db.ExportAssetReport(src,[],false,plan)),"forged and cross-folder mappings blocked");
        using(var locked=File.OpenRead(Here(move.Name))){
            var broken=await db.ApplyAssets(plan);
            Ok(broken.State=="部分完成"&&broken.Rows.Single().Note!="","interruption explains why processing stopped");
        }
        using var reopened=new Store(dbfile);
        var history=File.ReadAllText(await reopened.ExportAssetReport(work,[],true));
        Ok(history.Contains("部分完成")&&history.Contains("占用")&&history.Contains(extra[2]),"restart preserves cause and original selection snapshot");
        var oldState=db.LastAssetBatch(work)!;
        File.Copy(Here(move.Name),Here(move.Target));
        Ok((await reopened.UndoAssets(work)).State=="待核实"&&File.Exists(Here(move.Target))&&File.Exists(Here(move.Name)),"both paths occupied with same bytes never silently settled");
        File.Delete(Here(move.Target));
        Ok(await Deny(()=>db.UndoAssets(work,default,oldState.Id,oldState))&&db.LastAssetBatch(work)?.State=="待核实","same ID with changed recovery status requires fresh review");
        Ok((await db.UndoAssets(work)).State=="已撤销","verified recovery after clearing conflict");
        var hold=await db.ApplyAssets(await db.PreviewAssets(work,[names[2]],true));
        var held=hold.Rows.Single();
        var report=await db.ExportAssetReport(work,[],true,hold,true);
        var undo=File.ReadAllLines(report);
        Ok(undo.Any(x=>x.Contains("操作预览")&&x.Contains($"\"撤销\",\"{held.Target}\",\"{held.Name}\""))&&
            undo.Any(x=>x.Contains("批次记录")&&x.Contains("已完成")&&x.Contains(held.Keeper)&&x.Contains(held.Digest)),"quarantine evidence, keeper, result and inverse recovery mapping");
        await db.UndoAssets(work);
        var end=await db.ExportAssetReport(work,[],true);
        Ok(await Deny(()=>db.ExportAssetReport(work,[],true,hold,true))&&File.ReadAllText(end).Contains("已撤销")&&
            report!=end&&File.ReadAllLines(report).SequenceEqual(undo),"undone batches remain visible without overwriting previous exports");
        Ok(originals.Count==Directory.GetFiles(src).Length&&originals.All(kv=>MediaEngine.Hash(kv.Key)==kv.Value)&&
            !Directory.GetFiles(folder,"*.partial").Any()&&db.Control().Intent=="stopped","source hashes intact, no staged export or business start");
    }
}
