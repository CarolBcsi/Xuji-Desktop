using System.Reflection;
using System.Text.Json;
using Xuji.Core;

internal static class MosaicApprovalChecks {
    internal static async Task Run(Store db,long uid,PostingHold item,CreatorDirectory directory,
        NativeAutoSlot gate,AnimeMosaicResult current,CancellationToken ct,Action<bool,string> check){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException("仅限隔离库");
        var indexOf=typeof(AnimeMosaic).GetMethod("IndexPath",BindingFlags.NonPublic|BindingFlags.Static)!
            .CreateDelegate<Func<PostingHold,string>>();
        var index=indexOf(item);
        Directory.CreateDirectory(Path.GetDirectoryName(index)!);
        static void Save(string path,AnimeMosaicResult copy){
            using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(stream,copy);
        }
        async Task Reject(Func<Task> action,string reason){
            try{await action();}
            catch(InvalidDataException){
                check(MediaEngine.Hash(current.Source)==current.SourceHash&&db.PostingHolds(uid).Contains(item),reason);
                return;
            }
            throw new Exception("不应换片或恢复 "+reason);
        }
        Task Resume(AnimeMosaicResult copy)=>db.ResumeMosaicInFlow(uid,item,directory,gate,copy,
            _=>throw new Exception("旧副本不能换片"),ct.ThrowIfCancellationRequested,ct);
        await Reject(()=>Resume(current),"没有当前审阅索引不能换片恢复");

        // The previous and current copies deliberately have identical bytes.
        // Only the receipt's committed index can distinguish these revisions.
        string oldFolder=Path.Combine(MediaLibraryPaths.MediaWorkRoot,"单集打码",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(oldFolder);
        var previous=current with{File=Path.Combine(oldFolder,"打码预览.mp4")};
        File.Copy(current.File,previous.File);
        Save(index+".previous",previous);
        Save(index,current);
        check(AnimeMosaic.SavedPreview(item)==current&&AnimeMosaic.SavedPreview(item,true)==previous,
            "模拟同源同摘要的现有和上次副本");
        await Reject(()=>Resume(previous),"全流程拒绝已被重做取代的副本");
        await Reject(()=>AnimeMosaic.ApplyCurrentAsync(item,previous,ct,()=>throw new Exception("不应进入最终换片")),
            "手动换片也必须核对当前副本");

        var pending=index+".candidate";
        Save(pending,previous);
        bool reached=false,locked=false;
        await Reject(()=>AnimeMosaic.ApplyCurrentAsync(item,current,ct,()=>{
            reached=true;
            try{File.Replace(pending,index,null);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){locked=true;}
            if(locked)throw new InvalidDataException("模拟用户撤回确认");
        }),"最后检查阶段同一回执发生写入竞争仍保留原片与停投");
        check(reached&&locked&&AnimeMosaic.SavedPreview(item)==current,
            "换片前固定本集索引，拒绝并发重做覆盖");
        File.Delete(pending);
        // The caller continues through the successful, authorized path.
    }
}
