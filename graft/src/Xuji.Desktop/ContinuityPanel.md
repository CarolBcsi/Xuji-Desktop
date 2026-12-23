# src/Xuji.Desktop/ContinuityPanel.cs

- ContinuityPanel · class · L7-L79 — public sealed class ContinuityPanel : UserControl
- ContinuityPanel · method · L18-L38 — public ContinuityPanel()
- Line · method · L39-L41 — static TextBlock Line(string value)=>new()
- Fingerprint · method · L42-L43 — static string Fingerprint(string code)=>code==""?"无记录":Convert.ToHexString(
- Format · method · L44-L44 — static string Format(long? t)=>t is long ms?DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"):"暂无";
- Read · method · L45-L78 — void Read(bool move)
