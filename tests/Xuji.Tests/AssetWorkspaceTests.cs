using Xuji.Core;

static class AssetWorkspaceTests {
    public static async Task Run(string temp,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"assets-"+Guid.NewGuid().ToString("N"))).FullName;
        var src=Directory.CreateDirectory(Path.Combine(home,"incoming")).FullName;
        var dbfile=Path.Combine(home,"test.db");
        const string first="南桥 第一话.mp4",second="西岸 第三話.mkv",original="蓝光 第01集 IQ.mp4",copy="蓝光 第一话 iq(1).mp4",
            untouched="旁白 第12话.mp4",alt="蓝光 第一话 cr.mp4";
        string[] names=[first,second,original,copy,alt];
        foreach(var name in names.Append(untouched))File.WriteAllText(Path.Combine(src,name),name==copy?original:name);
        var originals=Directory.GetFiles(src).ToDictionary(x=>x,x=>MediaEngine.Hash(x));
        using var db=new Store(dbfile);
        static async Task<bool> Deny(Func<Task> f){
            try{await f();return false;}catch(Exception ex)when(ex is IOException or InvalidOperationException or OperationCanceledException){return true;}
        }
        void Ok(bool result,string description)=>check(result,"03-20 "+description);
        Ok(await Deny(()=>db.PreviewAssets(src,[first],false)),"original folder is never writable");
        Ok(await Deny(()=>db.CopyAssets(src,[copy]))&&await Deny(()=>db.CopyAssets(src,[first,first])),"duplicate requires retained original and selections must be unique");
        Ok(await Deny(()=>db.CopyAssets(src,names,new CancellationToken(true)))&&db.AssetWorkspaces().Count==0,"cancelled copy has no published workspace");
        var folder=await db.CopyAssets(src,names);
        string Local(string name)=>Path.Combine(folder,name);
        Ok(db.AssetWorkspaces().Single()==folder&&!File.Exists(Local(untouched))&&names.All(n=>MediaEngine.Hash(Local(n))==originals[Path.Combine(src,n)]),"only selected copies with verified fingerprints");
        Ok(await Deny(()=>db.PreviewAssets(folder,[original],true))&&await Deny(()=>db.PreviewAssets(folder,[copy,alt],true)),"cannot isolate keeper or other version");
        var preview=await db.PreviewAssets(folder,[first,second],false);
        Ok(preview.Rows.Length==2&&preview.Rows.All(x=>x.Digest.Length==64)&&db.LastAssetBatch(folder)==null,"preview has full mappings and no move journal");
        var tampered=preview with{Rows=[preview.Rows[0] with{Target="../escape.mp4"}]};
        Ok(await Deny(()=>db.ApplyAssets(tampered))&&File.Exists(Local(first)),"forged move fails before writes");
        Ok(await Deny(()=>db.ApplyAssets(preview,new CancellationToken(true)))&&db.LastAssetBatch(folder)==null,"cancel before apply leaves preview only");
        var collision=Local(preview.Rows[0].Target);
        File.WriteAllText(collision,"existing");
        Ok(await Deny(()=>db.ApplyAssets(preview))&&File.ReadAllText(collision)=="existing"&&File.Exists(Local(first)),"target collision never overwrites");
        File.Delete(collision);
        db.Stop();
        Ok(await Deny(()=>db.ApplyAssets(preview))&&db.LastAssetBatch(folder)==null,"stop generation invalidates preview");
        preview=await db.PreviewAssets(folder,[first,second],false);
        using(var held=File.OpenRead(Local(preview.Rows[1].Name))){
            var broken=await db.ApplyAssets(preview);
            Ok(broken.State=="部分完成"&&broken.Rows[0].Status=="已完成"&&File.Exists(Local(broken.Rows[1].Name)),"sharing interruption records each file independently");
        }
        using(var restart=new Store(dbfile)){
            Ok(restart.LastAssetBatch(folder)?.Id==preview.Id&&await Deny(()=>restart.PreviewAssets(folder,[copy],true)),"partial batch durable and blocks another apply");
            Ok((await restart.UndoAssets(folder)).State=="已撤销"&&names.All(n=>File.Exists(Local(n))),"undo partial batch after restart");
        }
        var batch=await db.ApplyAssets(await db.PreviewAssets(folder,[first,second],false));
        Ok(batch.State=="已完成"&&batch.Rows.All(x=>!File.Exists(Local(x.Name))&&MediaEngine.Hash(Local(x.Target))==x.Digest),"batch rename preserves hashes");
        var hold=await db.PreviewAssets(folder,[copy],true);
        File.WriteAllText(Local(original),"wrong");
        Ok(await Deny(()=>db.ApplyAssets(hold))&&File.Exists(Local(copy)),"mutated keeper blocks isolation");
        File.WriteAllText(Local(original),original);
        var quarantine=await db.ApplyAssets(hold);
        var heldCopy=Local(quarantine.Rows.Single().Target);
        Ok(quarantine.State=="已完成"&&!File.Exists(Local(copy))&&File.Exists(heldCopy)&&File.Exists(Local(original))&&File.Exists(Local(alt)),"only duplicate moves into isolated subfolder");
        Ok(await Deny(()=>db.UndoAssets(folder,default,batch.Id)),"outdated undo cannot affect next batch");
        File.WriteAllText(Local(copy),"preserve");
        Ok((await db.UndoAssets(folder)).State=="待核实"&&File.ReadAllText(Local(copy))=="preserve"&&File.Exists(heldCopy),"undo refuses occupied original name");
        File.Delete(Local(copy));
        File.WriteAllText(heldCopy,"modified");
        Ok((await db.UndoAssets(folder)).State=="待核实"&&!File.Exists(Local(copy)),"undo refuses changed duplicate");
        File.WriteAllText(heldCopy,original);
        Ok((await db.UndoAssets(folder)).State=="已撤销"&&MediaEngine.Hash(Local(copy))==MediaEngine.Hash(Local(original)),"undo isolated file after verification");
        Ok((await db.UndoAssets(folder)).State=="已撤销"&&db.LastAssetBatch(folder)==null&&names.All(n=>MediaEngine.Hash(Local(n))==originals[Path.Combine(src,n)]),"LIFO undo restores initial names and hashes");
        Ok(await Deny(()=>db.ApplyAssets(hold)),"used plan cannot replay even after undo");
        var fresh=await db.PreviewAssets(folder,[first],false);
        db.UpsertLibraryShow("guardasset","南桥","南桥",[],"");
        Ok(await Deny(()=>db.ApplyAssets(fresh))&&File.Exists(Local(first)),"late library protection blocks stale preview");
        Ok(originals.All(kv=>MediaEngine.Hash(kv.Key)==kv.Value)&&db.Control().Intent=="stopped"&&db.Submissions().Count==0,"sources unchanged and no jobs launched");
    }
}