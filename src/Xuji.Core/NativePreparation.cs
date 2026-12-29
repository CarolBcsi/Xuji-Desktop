namespace Xuji.Core;

// A short-lived read scope, never attached to queue items or persisted.
// A paused upload is allowed to prepare only an already armed workflow's
// own shows and explicitly selected single episodes. It cannot start one.
internal sealed class NativePreparation {
    internal NativeAutoSlot Grant {get;}
    internal long Uid {get;}
    internal IReadOnlySet<(string Show,int Subject,string Collection)> Owners {get;}
    NativePreparation(Store db,long uid,NativeAutoSlot permit){
        Grant=permit;
        Uid=uid;
        var approved=permit.Approved;
        Owners=NativeAutoSlot.PreparationOwners(db,uid).Where(approved.Contains).ToHashSet();
    }
    internal static NativePreparation? For(Store db,long uid,NativeAutoSlot? permit)=>
        uid>0&&permit is {Continuous:true}&&permit.SameWorkflow(db,uid,DateTimeOffset.UtcNow)?
            new(db,uid,permit):null;
    internal static IReadOnlySet<(string Show,int Subject,string Collection)> WorkflowOwners(Store db,long uid,NativeAutoSlot grant)=>
        For(db,uid,grant)?.Owners??new HashSet<(string,int,string)>();
    internal bool Includes(CreatorFreshProof proof)=>
        proof.Local is {HeldSplit:{} single} local?Grant.TracksFresh(single)&&Grant.CoversFresh(local):
        Owners.Contains((proof.ShowId,proof.Subject,proof.Item.Collection));
}
