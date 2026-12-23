# src/Xuji.Desktop/CreatorMembershipAudit.cs

- CreatorWorkspace · class · L9-L119 — public sealed partial class CreatorWorkspace
- MembershipAuditDisplay · class · L19-L19 — sealed record MembershipAuditDisplay(string Title,int Episode,long Collection,string State,string Reason,string Bvid);
- BuildMembershipAudit · method · L21-L29 — UIElement BuildMembershipAudit()
- MembershipOrderStates · method · L30-L36 — static Dictionary<long,bool> MembershipOrderStates(CreatorDirectory data)
- MembershipHasPending · method · L37-L38 — static bool MembershipHasPending(NativeMembershipItem item)=>
- UpdateMembershipAudit · method · L40-L48 — void UpdateMembershipAudit()
- LoadMembershipAudit · method · L49-L72 — async Task LoadMembershipAudit(CreatorDirectory data,long uid)
- ReconcileAccountMembership · method · L74-L118 — async Task<bool> ReconcileAccountMembership(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
