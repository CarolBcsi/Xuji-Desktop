using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

public sealed record AssetMove(string Name,string Target,string Digest,long Size,string Status){
    public string Note{get;init;}="";
    public string Keeper{get;init;}="";
}
public sealed record AssetPlan(string Id,string Folder,string State,AssetMove[] Rows){
    public long Generation{get;init;}
}

public sealed partial class Store {
    void InitAssets()=>Exec("""
        CREATE TABLE IF NOT EXISTS asset_workspace(seq INTEGER PRIMARY KEY,folder TEXT UNIQUE NOT NULL,manifest TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS asset_origin(folder TEXT PRIMARY KEY,source TEXT NOT NULL,snapshot TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS asset_batch(seq INTEGER PRIMARY KEY,id TEXT UNIQUE NOT NULL,folder TEXT NOT NULL,state TEXT NOT NULL,plan TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS asset_recent ON asset_batch(folder,seq DESC);
        """);

    static void AssetRequire(bool ok,string message){
        if(!ok)throw new InvalidOperationException(message);
    }
    static void AssetLocal(string path){
        AssetRequire(Path.IsPathFullyQualified(path)&&!path.StartsWith('\\')&&!path.StartsWith('/')&&
            !path.AsSpan(2).Contains(':')&&new DriveInfo(Path.GetPathRoot(path)!).DriveType==DriveType.Fixed,
            "只接受本机固定磁盘上的素材目录。");
        MediaEngine.RejectLinks(path);
    }
    static string AssetPath(string folder,string name){
        AssetRequire(!string.IsNullOrWhiteSpace(name)&&name==Path.GetFileName(name)&&name.IndexOfAny(Path.GetInvalidFileNameChars())<0&&
            Path.GetExtension(name).ToLowerInvariant() is ".mp4" or ".mkv","文件名无效。");
        var path=Path.Combine(folder,name);
        AssetLocal(path);
        return path;
    }
    static string[] AssetSelection(string[] names){
        AssetRequire(names.Length is >0 and <=500&&names.Distinct(StringComparer.OrdinalIgnoreCase).Count()==names.Length,
            "请选择 1 至 500 个不同的素材文件。");
        return names.OrderBy(n=>n,StringComparer.Ordinal).ToArray();
    }
    public List<string> AssetWorkspaces(){
        InitAssets();
        using var cmd=Cmd("SELECT folder FROM asset_workspace ORDER BY seq DESC");
        using var reader=cmd.ExecuteReader();
        var folders=new List<string>();
        while(reader.Read())folders.Add(reader.GetString(0));
        return folders;
    }
    Dictionary<string,string> WorkspaceFiles(string folder){
        InitAssets();
        AssetLocal(folder);
        string token=Path.GetFileName(folder);
        AssetRequire(Directory.Exists(folder)&&Guid.TryParseExact(token,"N",out _)&&
            Path.GetDirectoryName(folder)==Path.Combine(SavedMediaWorkRoot("asset",token),"asset-copies"),
            "仅允许操作本软件建立的工作副本，盘点目录只读。");
        using var cmd=Cmd("SELECT manifest FROM asset_workspace WHERE folder=$0",folder);
        var json=cmd.ExecuteScalar() as string??throw new InvalidOperationException("未登记的工作目录。");
        return JsonSerializer.Deserialize<Dictionary<string,string>>(json)??throw new InvalidDataException("工作副本记录异常。");
    }
    static FileStream AssetLock(string folder)=>new(Path.Combine(folder,".batch.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
    static async Task<string> AssetHash(string path,CancellationToken token){
        AssetLocal(path);
        await using var stream=File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
    }
    void CheckAssetGeneration(long generation,CancellationToken token){
        token.ThrowIfCancellationRequested();
        AssetRequire(Control().Generation==generation,"运行状态已变，请核对实际结果后再处理。");
    }
    public async Task<string> CopyAssets(string folder,string[] names,CancellationToken token=default){
        var selected=AssetSelection(names);
        var generation=Control().Generation;
        var work=NewMediaWorkRoot;
        var assetRoot=Path.Combine(work,"asset-copies");
        AssetLocal(folder);AssetLocal(assetRoot);
        var root=Path.GetFullPath(folder).TrimEnd('\\')+"\\";
        AssetRequire(!root.StartsWith(assetRoot+"\\",StringComparison.OrdinalIgnoreCase)&&
            !AssetWorkspaces().Any(path=>root.StartsWith(path+"\\",StringComparison.OrdinalIgnoreCase)),"请直接打开已有工作副本。");
        RequireOutsideAssets(root,assetRoot);
        var scan=ProtectInventory(await Inventory.Scan(folder,token),token);
        var files=scan.Where(x=>selected.Contains(x.Name,StringComparer.Ordinal)).ToArray();
        AssetRequire(files.Length==selected.Length&&files.All(x=>x.Protection==""&&x.Target!=""&&
            x.Status is "名称一致" or "改名预览" or "重复副本" or "建议保留"),"选中项含冲突、受保护或无法识别的素材，请取消这些选择。");
        foreach(var row in files.Where(x=>x.Status=="重复副本"))
            AssetRequire(files.Any(p=>p.Status=="建议保留"&&p.Digest==row.Digest&&string.Equals(p.Target,row.Target,StringComparison.OrdinalIgnoreCase)),
                "复制重复组时，请同时选中对应的建议保留项。");
        InitAssets();
        var id=Guid.NewGuid().ToString("N");
        var folderNew=Path.Combine(assetRoot,id);
        var stage=folderNew+".partial";
        Directory.CreateDirectory(stage);
        var manifest=new Dictionary<string,string>();
        var owned=new List<string>();
        try{
            foreach(var row in files){
                CheckAssetGeneration(generation,token);
                var dest=AssetPath(stage,row.Name);
                await using var input=File.OpenRead(AssetPath(folder,row.Name));
                AssetRequire(input.Length==row.Size,"源文件大小已改变。");
                await using(var output=new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true)){
                    owned.Add(dest);
                    await input.CopyToAsync(output,token);
                    output.Flush(true);
                }
                input.Position=0;
                var digest=Convert.ToHexString(await SHA256.HashDataAsync(input,token));
                AssetRequire((row.Digest==""||row.Digest==digest)&&digest==await AssetHash(dest,token),"复制前后内容不一致。");
                manifest.Add(row.Name,digest);
            }
            var marker=Path.Combine(stage,".batch.lock");
            using(File.Create(marker))owned.Add(marker);
            CheckAssetGeneration(generation,token);
            Directory.Move(stage,folderNew);
            Atomic(()=>{
                CheckAssetGeneration(generation,token);
                SaveMediaWorkRoot("asset",id,work);
                Exec("INSERT INTO asset_workspace(folder,manifest) VALUES($0,$1)",folderNew,JsonSerializer.Serialize(manifest));
                var snapshot=new AssetOrigin(selected,scan.Select(x=>x with{Digest=manifest.GetValueOrDefault(x.Name,x.Digest)}).ToArray());
                Exec("INSERT INTO asset_origin(folder,source,snapshot) VALUES($0,$1,$2)",folderNew,root,JsonSerializer.Serialize(snapshot));
                Event("ASSET_COPY",$"已核验 {manifest.Count} 个工作副本，原件未变。");
                return true;
            });
            return folderNew;
        }catch{
            // Only remove files created by this call in its private unfinished directory.
            if(Directory.Exists(stage)){
                MediaEngine.RejectLinks(stage);
                foreach(var path in owned)File.Delete(path);
                if(!Directory.EnumerateFileSystemEntries(stage).Any())Directory.Delete(stage);
            }
            throw;
        }
    }
    public AssetPlan? LastAssetBatch(string folder){
        WorkspaceFiles(folder);
        using var cmd=Cmd("SELECT id,state,plan FROM asset_batch WHERE folder=$0 AND state<>'已撤销' ORDER BY seq DESC LIMIT 1",folder);
        using var r=cmd.ExecuteReader();
        if(!r.Read())return null;
        var plan=JsonSerializer.Deserialize<AssetPlan>(r.GetString(2))??throw new InvalidDataException("批次记录异常。");
        AssetRequire(plan.Id==r.GetString(0)&&plan.State==r.GetString(1)&&plan.Folder==folder&&Guid.TryParseExact(plan.Id,"N",out _),"批次身份异常。");
        return plan;
    }
    static string AssetDestination(string folder,string id,AssetMove row){
        if(row.Keeper=="")return AssetPath(folder,row.Target);
        var sub=Path.Combine(".quarantine",id);
        AssetRequire(row.Target==Path.Combine(sub,row.Name),"隔离映射异常。");
        return AssetPath(Path.Combine(folder,sub),row.Name);
    }
    public Task<AssetPlan> PreviewAssets(string folder,string[] names,bool quarantine,CancellationToken token=default)=>
        PlanMoves(folder,AssetSelection(names),quarantine,Guid.NewGuid().ToString("N"),token);
    async Task<AssetPlan> PlanMoves(string folder,string[] names,bool quarantine,string id,CancellationToken token){
        long generation=Control().Generation;
        var manifest=WorkspaceFiles(folder);
        AssetRequire(LastAssetBatch(folder) is null or {State:"已完成"},"上批未完成，请先核对并撤销。");
        var files=ProtectInventory(await Inventory.Scan(folder,token),token);
        var rows=new List<AssetMove>();
        foreach(var name in names){
            CheckAssetGeneration(generation,token);
            var row=files.SingleOrDefault(x=>x.Name==name)??throw new InvalidOperationException("素材已变化，请重新盘点。");
            AssetRequire(row.Protection==""&&row.Target!=""&&row.Status==(quarantine?"重复副本":"改名预览"),
                quarantine?"只可选中有保留项且哈希一致的重复副本。":"只可选中无冲突且未受保护的改名预览项。");
            var digest=await AssetHash(AssetPath(folder,name),token);
            AssetRequire(manifest.GetValueOrDefault(name)==digest,"非登记副本或内容已变，请保留核实。");
            string keeper="";
            if(quarantine){
                var saved=files.SingleOrDefault(x=>x.Status=="建议保留"&&x.Protection==""&&x.Size==row.Size&&
                    x.Digest==digest&&string.Equals(x.Target,row.Target,StringComparison.OrdinalIgnoreCase));
                AssetRequire(saved!=null&&manifest.GetValueOrDefault(saved.Name)==digest&&row.Digest==digest,"保留项已改变或未登记。");
                keeper=saved!.Name;
            }
            var move=new AssetMove(name,quarantine?Path.Combine(".quarantine",id,name):row.Target,digest,row.Size,"待确认"){Keeper=keeper};
            var target=AssetDestination(folder,id,move);
            AssetRequire(!File.Exists(target)&&!Directory.Exists(target),"目标已存在，不覆盖。");
            rows.Add(move);
        }
        AssetRequire(rows.DistinctBy(x=>x.Target,StringComparer.OrdinalIgnoreCase).Count()==rows.Count,"目标名称冲突。");
        return new(id,folder,"预览",rows.ToArray()){Generation=generation};
    }

    void SaveAssetBatch(AssetPlan plan,Dictionary<string,string> manifest){
        Atomic(()=>{
            Exec("UPDATE asset_batch SET plan=$0,state=$1 WHERE id=$2 AND folder=$3",JsonSerializer.Serialize(plan),plan.State,plan.Id,plan.Folder);
            Exec("UPDATE asset_workspace SET manifest=$0 WHERE folder=$1",JsonSerializer.Serialize(manifest),plan.Folder);
            return true;
        });
    }
    static string AssetFailure(Exception error)=>error switch{
        OperationCanceledException=>"操作已取消，请核实已处理项后撤销。",
        UnauthorizedAccessException=>"权限不足，请检查工作副本访问权限。",
        IOException=>"文件被占用、位置冲突或读写失败，请核对两端文件。",
        _=>error.Message
    };
    async Task<AssetPlan> RecheckAssetPlan(AssetPlan plan,CancellationToken token){
        var folder=plan.Folder;
        using(var existing=Cmd("SELECT 1 FROM asset_batch WHERE id=$0",plan.Id))
            AssetRequire(existing.ExecuteScalar()==null,"该预览已执行，请重新盘点。");
        AssetRequire(plan.State=="预览"&&Guid.TryParseExact(plan.Id,"N",out _)&&plan.Rows.Length>0,"请重新预览。");
        var expected=JsonSerializer.Serialize(plan);
        var fresh=await PlanMoves(folder,AssetSelection(plan.Rows.Select(x=>x.Name).ToArray()),plan.Rows[0].Keeper!="",plan.Id,token);
        AssetRequire(JsonSerializer.Serialize(fresh)==expected,"预览已变化，未执行，请重新核对。");
        CheckAssetGeneration(fresh.Generation,token);
        return fresh;
    }
    public async Task<AssetPlan> ApplyAssets(AssetPlan plan,CancellationToken token=default){
        var folder=plan.Folder;
        WorkspaceFiles(folder);
        using var lease=AssetLock(folder);
        var manifest=WorkspaceFiles(folder);
        var fresh=await RecheckAssetPlan(plan,token);
        var batch=fresh with{State="部分完成",Rows=fresh.Rows.Select(r=>r with{Status="未执行"}).ToArray()};
        Exec("INSERT INTO asset_batch(id,folder,state,plan) VALUES($0,$1,$2,$3)",batch.Id,folder,batch.State,JsonSerializer.Serialize(batch));
        for(int i=0;i<batch.Rows.Length;i++){
            var row=batch.Rows[i];
            try{
                CheckAssetGeneration(batch.Generation,token);
                var src=AssetPath(folder,row.Name);
                var dst=AssetDestination(folder,batch.Id,row);
                if(row.Keeper!=""){
                    if(!Directory.Exists(Path.GetDirectoryName(dst)))Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    AssetLocal(dst);
                }
                await using var keep=row.Keeper==""?null:File.OpenRead(AssetPath(folder,row.Keeper));
                if(keep!=null)AssetRequire(keep.Length==row.Size&&Convert.ToHexString(await SHA256.HashDataAsync(keep,token))==row.Digest,
                    "保留项发生变化。");
                await using var input=new FileStream(src,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                AssetRequire(input.Length==row.Size&&Convert.ToHexString(await SHA256.HashDataAsync(input,token))==row.Digest,"副本内容已改变。");
                CheckAssetGeneration(batch.Generation,token);
                AssetRequire(ProtectInventory([new(row.Name,row.Size,row.Target,"")],token).Single().Protection=="","副本保护状态变化。");
                batch.Rows[i]=row with{Status="移动中"};
                SaveAssetBatch(batch,manifest);
                AssetLocal(dst);
                CheckAssetGeneration(batch.Generation,token);
                File.Move(src,dst,false);
                AssetRequire(await AssetHash(dst,token)==row.Digest,"移动后指纹不一致。");
                batch.Rows[i]=row with{Status="已完成"};
                manifest.Remove(row.Name);manifest[row.Target]=row.Digest;
                SaveAssetBatch(batch,manifest);
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException){
                batch.Rows[i]=row with{Status=batch.Rows[i].Status=="移动中"?"待核实":"未执行",Note=AssetFailure(e)};
                SaveAssetBatch(batch,manifest);
                return batch;
            }
        }
        batch=batch with{State="已完成"};
        SaveAssetBatch(batch,manifest);
        return batch;
    }

    public async Task<AssetPlan> UndoAssets(string folder,CancellationToken token=default,string? expectedId=null,AssetPlan? reviewed=null){
        var generation=Control().Generation;
        WorkspaceFiles(folder);
        using var lease=AssetLock(folder);
        var manifest=WorkspaceFiles(folder);
        var batch=LastAssetBatch(folder)??throw new InvalidOperationException("没有可撤销的批次。");
        AssetRequire(expectedId==null||expectedId==batch.Id,"批次已改变，请重新确认。");
        AssetRequire(reviewed==null||JsonSerializer.Serialize(batch)==JsonSerializer.Serialize(reviewed),"批次明细已改变，请重新确认。");
        batch=batch with{State="待核实"};
        for(int i=batch.Rows.Length-1;i>=0;i--){
            var row=batch.Rows[i];
            if(row.Status is "未执行" or "已撤销")continue;
            var before=AssetPath(folder,row.Name);
            var after=AssetDestination(folder,batch.Id,row);
            AssetRequire(manifest.GetValueOrDefault(row.Name)==row.Digest||manifest.GetValueOrDefault(row.Target)==row.Digest,
                "回退映射与工作副本不一致。");
            try{
                CheckAssetGeneration(generation,token);
                if(File.Exists(before)){
                    // If interrupted before a move (or after a rollback), settle only a verified original.
                    AssetRequire(row.Status!="已完成"&&await AssetHash(before,token)==row.Digest&&
                        !File.Exists(after)&&!Directory.Exists(after),"原名已占用，不覆盖。");
                }else{
                    await using var input=new FileStream(after,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                    AssetRequire(input.Length==row.Size&&Convert.ToHexString(await SHA256.HashDataAsync(input,token))==row.Digest,
                        "回退文件已变化，请保留核实。");
                    batch.Rows[i]=row with{Status="撤销中"};
                    SaveAssetBatch(batch,manifest);
                    CheckAssetGeneration(generation,token);
                    File.Move(after,before,false);
                    AssetRequire(await AssetHash(before,token)==row.Digest,"恢复后指纹不一致。");
                }
                manifest.Remove(row.Target);manifest[row.Name]=row.Digest;
                batch.Rows[i]=row with{Status="已撤销"};
                SaveAssetBatch(batch,manifest);
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException){
                batch.Rows[i]=row with{Status=batch.Rows[i].Status=="已完成"?"已完成":"待核实",Note=AssetFailure(e)};
                SaveAssetBatch(batch,manifest);
                return batch;
            }
        }
        batch=batch with{State="已撤销"};
        SaveAssetBatch(batch,manifest);
        return batch;
    }
}
