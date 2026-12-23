# src/Xuji.Core/HlsTimestampRepair.cs

- HlsTimestampRepair · class · L8-L185 — internal static class HlsTimestampRepair
- Packet · class · L9-L9 — internal readonly record struct Packet(long Pts,long Dts,int Duration,int Size,bool Key);
- Timeline · class · L10-L11 — internal sealed record Timeline(string Codec,int VideoScale,double VideoStep,int SampleRate,
- ReadAsync · method · L13-L42 — static async Task<Timeline?> ReadAsync(string tool,string path,CancellationToken ct)
- ParsePackets · method · L44-L62 — static bool ParsePackets(string csv,Timeline data,CancellationToken ct)
- Boundary · class · L64-L64 — readonly record struct Boundary(double Time,double Accumulated);
- Offset · method · L65-L65 — static int Offset(Packet p,double step)=>(int)Math.Round((p.Pts-p.Dts)/step);
- Scan · method · L67-L103 — static bool Scan(Packet[] packets,int scale,double step,bool video,Boundary[] cuts,CancellationToken ct)
- Applicable · method · L105-L125 — internal static bool Applicable(Timeline x,double advertisedSeconds,int segments,CancellationToken ct)
- Preserved · method · L127-L137 — static bool Preserved(Packet[] original,Packet[] result,double step,CancellationToken ct)
- NormalizeAsync · method · L139-L184 — internal static async Task<bool> NormalizeAsync(string encoder,string source,string destination,
