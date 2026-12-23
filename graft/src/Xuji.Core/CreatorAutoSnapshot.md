# src/Xuji.Core/CreatorAutoSnapshot.cs

- CreatorAutoSnapshot · class · L9-L134 — public sealed partial record CreatorAutoSnapshot(DateTimeOffset Captured, CreatorQueueIndex Queue, CreatorTitleCatalog Titles)
- Input · method · L11-L20 — static FileStream Input(string path)
- Get · method · L21-L21 — static JsonElement Get(JsonElement row,string key)=>row.TryGetProperty(key,out var v)?v:default;
- S · method · L22-L22 — static string S(JsonElement row,string key)=>Get(row,key).ToString().Trim();
- Key · method · L23-L23 — static string Key(string value)=>Regex.Replace(value.Normalize(NormalizationForm.FormKC),@"\s+","").ToLowerInvariant();
- Present · method · L24-L32 — static bool Present(JsonElement row,string key)
- Names · method · L33-L37 — static IEnumerable<string> Names(JsonElement row)
- Import · method · L38-L85 — public static CreatorAutoSnapshot Import(string pipeline,string monitor,string mediaFolder)
- Pick · method · L86-L86 — public CreatorPick Pick(bool gapFirst=false)=>CreatorSelection.Pick(Queue,Titles.Plans,Titles.History,DateTimeOffset.Now,gapFirst);
- ApplyLibrary · method · L89-L107 — public CreatorAutoSnapshot ApplyLibrary(Store db)
- Load · method · L108-L115 — public static CreatorAutoSnapshot Load(string directory)
- ForWorkspace · method · L118-L123 — internal static CreatorAutoSnapshot ForWorkspace(string directory)
- Export · method · L124-L133 — public void Export(string destination)
