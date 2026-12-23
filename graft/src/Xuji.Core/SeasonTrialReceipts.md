# src/Xuji.Core/SeasonTrialReceipts.cs

- SeasonTrialReceipts · class · L10-L86 — internal static class SeasonTrialReceipts
- GetFileInformationByHandle · method · L11-L12 — [DllImport("kernel32.dll",ExactSpelling=true)]
- Read · method · L14-L35 — internal static NativeReceiptView[] Read(long uid,CreatorDirectory? directory)
- Unreadable · method · L36-L38 — static bool Unreadable(Exception e)=>e is IOException or UnauthorizedAccessException or InvalidDataException
- ReadClosed · method · L40-L85 — static List<NativeReceiptView> ReadClosed(string path,string label,long uid,CreatorDirectory? directory)
