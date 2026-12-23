# src/Xuji.Desktop/SeasonCreationWindow.cs

- SeasonCreationWindow · class · L10-L146 — internal sealed class SeasonCreationWindow:Window
- TestSeasonCover · variable · L11-L11 — internal static Func<int,CancellationToken,Task<byte[]>>? TestSeasonCover {get;set;}
- EnsureFirstSeasonAsync · method · L12-L19 — internal static Task<(string Show,long Collection)?> EnsureFirstSeasonAsync(NativeCreator client,string database,
- CreatedCollectionId · variable · L33-L33 — internal long? CreatedCollectionId{get;private set;}
- Failure · variable · L34-L34 — internal Exception? Failure{get;private set;}
- SeasonCreationWindow · method · L35-L74 — public SeasonCreationWindow(NativeCreator client,string database,string? selectedShowId=null,Action? guard=null)
- Execute · method · L76-L119 — async Task Execute(bool write)
- Prepare · method · L121-L145 — internal static (BitmapSource Preview,byte[] Bytes) Prepare(byte[] raw)
