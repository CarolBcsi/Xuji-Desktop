# src/Xuji.Core/EpisodePack.cs

- EpisodeLine · class · L8-L8 — public sealed record EpisodeLine(string Name,int[] Episodes);
- EpisodePack · class · L11-L77 — public sealed record EpisodePack(string Source,string Work,string Title,int Season,EpisodeLine[] Lines)
- Parse · method · L22-L33 — public static EpisodePack Parse(string json)
- Label · method · L34-L35 — static bool Label(string? text,int length)=>!string.IsNullOrWhiteSpace(text)&&text.Length<=length&&
- IsWork · method · L37-L45 — static bool IsWork(string? work)
- Validate · method · L46-L62 — void Validate()
- Select · method · L63-L76 — public FeedReport Select(SourceCandidate hit,string line,int offset)
