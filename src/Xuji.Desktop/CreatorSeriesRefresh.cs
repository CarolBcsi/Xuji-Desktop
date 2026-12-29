using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

// One active split run can overlap several foreground directory reads. Keep the last outcome
// on that run, including failures that occurred while its cover was being prepared.
internal sealed class SeriesRefreshGate {
    internal sealed class Read : IDisposable {
        readonly TaskCompletionSource<CreatorDirectory?> result=new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly CancellationTokenRegistration cancellation;
        readonly NativeCreator client;
        readonly NativeIdentity account;
        readonly NativeAutoSlot? grant;
        readonly NativeCategory? selected;
        internal Read(NativeCreator active,NativeIdentity user,NativeAutoSlot? slot,NativeCategory? category,CancellationToken token){
            client=active;account=user;grant=slot;selected=category;
            cancellation=token.Register(()=>result.TrySetResult(null));
        }
        internal bool Matches(NativeCreator active,NativeIdentity user,NativeAutoSlot slot,NativeCategory category)=>
            ReferenceEquals(active,client)&&ReferenceEquals(user,account)&&ReferenceEquals(slot,grant)&&
            category==selected&&category==slot.SelectedCategory;
        internal Task<CreatorDirectory?> Ready=>result.Task;
        internal void Complete(CreatorDirectory data)=>result.TrySetResult(data);
        public void Dispose(){
            result.TrySetResult(null);
            cancellation.Dispose();
        }
    }

    // Begin and WaitAsync run on the desktop dispatcher. Cancellation only signals the task.
    Read? current;
    internal Read Begin(NativeCreator active,NativeIdentity user,NativeAutoSlot? slot,NativeCategory? selected,CancellationToken ct){
        current?.Dispose();
        return current=new(active,user,slot,selected,ct);
    }

    internal async Task<bool> WaitAsync(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
        NativeCategory category,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        while(current is {} read){
            if(!read.Matches(active,user,grant,category))
                throw new InvalidDataException("同步前分 P 账号、授权或分区已变化。");
            var data=await read.Ready.WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            if(!ReferenceEquals(current,read))continue;
            if(data==null)return false;
            if(!ReferenceEquals(active.Account,user)||!ReferenceEquals(active.Directory,data)||active.RefreshingDirectory||
               !grant.ValidAt(DateTimeOffset.UtcNow)||grant.SelectedCategory!=category||
               !NativeRepairPlan.Complete(data)||EditCommitTurn.RequiresRefresh(DateTimeOffset.UtcNow-data.Captured)||
               ExactCategory(active.Categories,category)==null)
                throw new InvalidDataException("同步后分 P 账号、授权、目录或原分区未能重新确认。");
            current=null;
        }
        return true;
    }

    internal static NativeCategory? ExactCategory(NativeCategory[] choices,NativeCategory expected)=>
        choices.Where(c=>c.Tid==expected.Tid).Take(2).ToArray() is [var current]&&current==expected?current:null;
}

public sealed partial class CreatorWorkspace {
    internal void RestoreRefreshedCategory(NativeCreator active){
        assigning=true;
        try{
            tid.ItemsSource=active.Categories;
            tid.SelectedItem=slot?.SelectedCategory is {} chosen?
                SeriesRefreshGate.ExactCategory(active.Categories,chosen):NativeCreator.Preferred(active.Categories,[]);
            categoryHint.Text=active.CategoryStatus;
        }finally{assigning=false;}
    }
}
