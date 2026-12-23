# src/Xuji.Core/EpisodeSplit.cs

- EpisodeSplit · class · L5-L52 — public sealed record EpisodeSplit(int Minutes,AutoTailKind Tail)
- Seconds · variable · L7-L8 — [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
- JitterSeconds · variable · L9-L10 — [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
- NoTail · variable · L11-L12 — [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
- TailFile · variable · L13-L14 — [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
- TargetSeconds · variable · L15-L15 — [JsonIgnore] public int TargetSeconds=>Minutes*60+Seconds;
- Validate · method · L16-L27 — public void Validate()
- Boundaries · method · L29-L51 — internal int[] Boundaries(double duration)
- EpisodePart · class · L55-L55 — public sealed record EpisodePart(int Number,string Title,string File,string Sha256,double Start,double Duration);
