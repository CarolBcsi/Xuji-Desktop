# src/Xuji.Core/EpisodeRule.cs

- EpisodeRule · class · L6-L73 — public sealed record EpisodeRule(string Mode,string Expression)
- Mode · variable · L10-L10 — public string Mode{get;}=Mode;
- Expression · variable · L11-L11 — public string Expression=>rule.Text;
- Label · variable · L12-L12 — public string Label=>Mode=="全季"?Mode:Mode+" "+Expression;
- Parse · method · L13-L13 — public static EpisodeRule Parse(string mode,string expression)=>new(mode,expression);
- Equals · method · L14-L14 — public bool Equals(EpisodeRule? other)=>other!=null&&Mode==other.Mode&&Expression==other.Expression;
- GetHashCode · method · L15-L15 — public override int GetHashCode()=>HashCode.Combine(Mode,Expression);
- Includes · method · L17-L29 — public bool Includes(int episode)
- Number · method · L31-L37 — static int Number(ReadOnlySpan<char> token)
- Normalize · method · L39-L72 — static (string Text,(int Start,int End)[] Intervals) Normalize(string mode,string expression)
