# src/Xuji.Core/DraftStore.cs

- Store · class · L7-L182 — public sealed partial class Store
- InitDrafts · method · L13-L48 — void InitDrafts()
- DraftId · method · L53-L54 — static bool DraftId(string? value,int limit)=>value==""||value is {Length:>0}&&value.Length<=limit&&
- CheckDraftKey · method · L55-L58 — static void CheckDraftKey(long id,string account)
- IsSafeDraft · method · L59-L64 — public static bool IsSafeDraft(PostDraft draft)
- ValidateDraft · method · L65-L81 — static void ValidateDraft(PostDraft draft)
- HasDraftTable · method · L83-L86 — bool HasDraftTable(string table)
- CheckDraftBinding · method · L87-L102 — void CheckDraftBinding(PostDraft d,RenderJob job,string digest)
- WithDraftProof · method · L103-L127 — T WithDraftProof<T>(long renderId,bool write,Func<RenderJob,string,string,T> action)
- SaveDraft · method · L128-L146 — public void SaveDraft(PostDraft d)
- DraftExists · method · L147-L151 — bool DraftExists(long id,string account)
- LoadDraft · method · L152-L171 — public PostDraft? LoadDraft(long renderId,string account="")
- DeleteDraft · method · L172-L181 — public void DeleteDraft(long renderId,string account="")
