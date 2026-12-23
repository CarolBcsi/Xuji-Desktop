# src/Xuji.Core/NativeMembershipAudit.cs

- NativeMembershipItem · class · L4-L7 — internal sealed record NativeMembershipItem(long Uid,string ShowId,int Subject,long Collection,int Episode,
- Ready · variable · L6-L6 — internal bool Ready=>Uid>0&&Subject>0&&Collection>0&&Episode>0&&Blocked.Length==0&&Action is "补入并核序" or "核序";
- NativeMembershipAudit · class · L9-L83 — internal static class NativeMembershipAudit
- Plan · method · L10-L82 — internal static NativeMembershipItem[] Plan(Store db,long uid,CreatorDirectory data)
