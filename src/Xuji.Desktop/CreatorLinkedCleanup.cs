using System.IO;
using System.Net.Http;
using System.Windows;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // User approval is bound to the live flow instance. Restoring a login or an
    // unrelated single upload does not grant permission to remove any archive.
    NativeAutoSlot? cleanupGrant;
    readonly Dictionary<(long Owner,long Aid),DateTimeOffset> cleanupRetry=new();
    async Task<bool> CleanupOne(NativeCreator active,NativeIdentity user,CreatorDirectory data,NativeAutoSlot permit,CancellationToken ct){
        if(permit!=cleanupGrant||!permit.Continuous||!permit.AllowCleanup||active.Directory!=data)return false;
        using var db=new Store(RuntimePaths.Database);
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(closed||slot!=permit||cleanupGrant!=permit||!permit.AllowCleanup||active!=client||active.Account!=user||
                CreatorProfile.Paused||follow.IsChecked!=true||rights.SelectedIndex!=0||flowOwner?.PreparingFlow!=true||
                !permit.ValidAt(DateTimeOffset.UtcNow)||!permit.SameScope(db,user.Uid,DateTimeOffset.UtcNow))
                throw new InvalidDataException("清理已停止，账号、队列或本次授权发生变化。");
        }
        Guard();
        var now=DateTimeOffset.UtcNow;
        var items=NativeReplacementCleanup.Preview(db,user.Uid,data)
            .Where(i=>permit.Approved.Contains((i.ShowId,i.Subject,i.Collection.ToString()))&&
                (i.NeedsReadback||cleanupRetry.GetValueOrDefault((user.Uid,i.Original.Aid))<=now)).ToArray();
        var plan=items.FirstOrDefault(x=>x.NeedsReadback)??items.FirstOrDefault(x=>x.Ready);
        if(plan==null)return false;
        var owner=Window.GetWindow(this);
        if(owner==null||!owner.IsLoaded)return false;
        async Task<CreatorDirectory> RefreshOnly(CancellationToken token){
            Guard();
            await RefreshDirectory(token,false);
            Guard();
            return active.Directory??throw new InvalidDataException("完整目录尚未返回，保留回执。");
        }
        async Task<bool> VerifyNew(NativeCleanupItem item,CancellationToken token){
            Guard();
            var read=await active.ReadOwnArchiveAsync(item.Replacement,token);
            Guard();
            return item==plan&&NativeReplacementCleanup.ConfirmReplacement(item,read);
        }
        async Task Remove(ArchiveRemoval target,CancellationToken token){
            Guard();
            if(plan.Target!=target||!ArchiveRemoval.MatchesBatch([target],user.Uid,active.Directory))
                throw new InvalidDataException("清理目标有变，未操作。");
            void BeforeWrite(){
                Guard();
                if(active.Directory is not {} snapshot||!ArchiveRemoval.MatchesBatch([target],user.Uid,snapshot)||
                   !db.CleanupStillAllowed(plan,snapshot))
                    throw new InvalidDataException("清理回执、账号或稿件已变化。");
            }
            await active.DeleteOwnAsync(target,active.Directory??throw new InvalidDataException("账号目录已变化。"),BeforeWrite,token,plan);
        }
        status.Text=$"复核 · {plan.Original.Title} · 原稿 {plan.Original.Bvid} · 新稿 {plan.Replacement.Bvid}";
        string? message;
        try{
            message=await NativeReplacementCleanup.RunOneAsync(db,user.Uid,data,RefreshOnly,Remove,Guard,ct,plan,VerifyNew);
        }catch(Exception e)when(!ct.IsCancellationRequested&&!NativeCreator.RequiresPause(e)&&!NativeCreator.NeedsLogin(e)&&
            e is InvalidDataException or IOException or HttpRequestException or TimeoutException or InvalidOperationException){
            Guard();
            bool requested=db.CleanupAttempts(user.Uid).ContainsKey(plan.Original.Aid);
            message=$"{plan.Original.Title} · 原稿 {plan.Original.Bvid} · "+(requested?"移除待核，不重复操作。":"清理前复核未完成。")+
                (e is InvalidDataException?e.Message:"请在稿件管理中核对。");
        }
        if(message==null)return false;
        Guard();
        if(!db.CleanupAttempts(user.Uid).ContainsKey(plan.Original.Aid))
            cleanupRetry[(user.Uid,plan.Original.Aid)]=DateTimeOffset.UtcNow.AddMinutes(5);
        result.Text=reviewNote.Text=message;
        Handoff(message);
        return true;
    }
}
