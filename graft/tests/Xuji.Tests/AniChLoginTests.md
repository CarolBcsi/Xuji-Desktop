# tests/Xuji.Tests/AniChLoginTests.cs

- AniChLoginTests · class · L4-L34 — public static class AniChLoginTests
- Var · method · L5-L5 — static List<byte> Var(int n){var o=new List<byte>();uint v=(uint)n;while(v>=0x80){o.Add((byte)(v|0x80));v>>=7;}o.Add((byte)v);return o;}
- Len · method · L6-L6 — static List<byte> Len(List<byte> b){var o=Var(b.Count);o.AddRange(b);return o;}
- Str · method · L7-L7 — static List<byte> Str(int field,string value){var bytes=Encoding.UTF8.GetBytes(value);var o=Var(bytes.Length);o.Insert(0,(byte)(field<<3|2));o.AddRange(bytes);return o;}
- Run · method · L8-L33 — public static void Run(Action<bool,string> check)
