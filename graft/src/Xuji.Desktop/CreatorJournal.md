# src/Xuji.Desktop/CreatorJournal.cs

- CreatorWorkspace · class · L8-L129 — public sealed partial class CreatorWorkspace
- NeedsReview · method · L20-L21 — static bool NeedsReview(NativeReceiptView row)=>row.Online is "退回" or "锁定" or "仅自见" or "身份待核" or "状态待核" or "未确认受理"||
- Processing · method · L22-L22 — static bool Processing(NativeReceiptView row)=>row.Online is "等待回查" or "审核中" or "处理中" or "转码中";
- BuildJournal · method · L23-L70 — UIElement BuildJournal()
- BindJournal · method · L71-L79 — void BindJournal(long uid,NativeReceiptView[] rows,int localCount)
- ClearJournal · method · L80-L91 — void ClearJournal()
- ShowReceipts · method · L92-L98 — void ShowReceipts(int filterIndex)
- Contains · method · L99-L103 — static bool Contains(NativeReceiptView row,string word)
- FilterJournal · method · L104-L116 — void FilterJournal()
- CanLocate · method · L117-L120 — bool CanLocate(NativeReceiptView row)=>row.Aid>0&&row.Bvid.Length>0&&journalUid==displayUid&&
- JournalSelection · method · L121-L128 — void JournalSelection()
