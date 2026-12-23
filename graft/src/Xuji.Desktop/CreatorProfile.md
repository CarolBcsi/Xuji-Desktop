# src/Xuji.Desktop/CreatorProfile.cs

- CreatorProfile · class · L10-L67 — internal sealed class CreatorProfile:ICreatorProfile,IDisposable
- Folder · variable · L13-L15 — static string Folder=>RuntimePaths.TestDirectory is {} test?Path.Combine(test,"LoginTest"):
- FileName · variable · L16-L16 — static string FileName=>Path.Combine(Folder,"local.bin");
- PauseName · variable · L17-L17 — static string PauseName=>Path.Combine(Folder,"platform.pause");
- Exists · variable · L19-L19 — internal static bool Exists=>File.Exists(FileName);
- Paused · variable · L20-L20 — internal static bool Paused=>File.Exists(PauseName);
- Pause · method · L21-L24 — internal void Pause()
- ContinueManually · method · L25-L28 — internal void ContinueManually()
- Acquire · method · L29-L39 — internal void Acquire()
- OpenProtected · method · L40-L46 — public byte[] OpenProtected()
- ProtectAndSave · method · L47-L59 — public void ProtectAndSave(byte[] payload)
- Forget · method · L60-L65 — internal void Forget()
- Dispose · method · L66-L66 — public void Dispose(){lease?.Dispose();lease=null;}
