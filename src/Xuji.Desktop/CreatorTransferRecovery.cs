using System.Windows;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // Only the initial, explicitly authorized full-flow check may relabel
    // an interrupted transfer. Ordinary login and background reads cannot.
    void CheckInterruptedTransfers(NativeCreator active,NativeIdentity owner,NativeAutoSlot permit,CancellationToken ct){
        bool Exclusive()=>Application.Current is App {OwnsDesktop:true,LocalStart:false}&&
            !closed&&profile.OwnsLogin&&!CreatorProfile.Paused&&client==active&&slot==permit&&
            ReferenceEquals(active.Account,owner)&&flowOwner?.PreparingFlow==true&&
            rights.SelectedIndex==0&&follow.IsChecked==true&&parallelSeries==null&&parallelEdit==null&&
            !ParallelReviewRunning&&membershipWritesInFlight==0;
        if(!Exclusive())return;
        using var store=new Store(RuntimePaths.Database);
        if(store.MarkInterruptedTransfers(active,owner,permit,Exclusive,ct)>0)fullReadRequired=true;
    }
}
