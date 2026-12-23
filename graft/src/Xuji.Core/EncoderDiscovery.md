# src/Xuji.Core/EncoderDiscovery.cs

- EncoderCandidate · class · L6-L9 — public sealed record EncoderCandidate(string Folder,long EncodeSize,long ProbeSize,long EncodeTime,long ProbeTime)
- Encoder · variable · L7-L7 — public string Encoder=>Path.Combine(Folder,"ffmpeg.exe");
- Probe · variable · L8-L8 — public string Probe=>Path.Combine(Folder,"ffprobe.exe");
- Store · class · L11-L61 — public sealed partial class Store
- CandidateAt · method · L12-L25 — static EncoderCandidate? CandidateAt(string path)
- DetectEncoderPairs · method · L26-L33 — public static EncoderCandidate[] DetectEncoderPairs(string? saved=null)
- DetectPairs · method · L34-L36 — internal static EncoderCandidate[] DetectPairs(IEnumerable<string> folders)=>folders
- AdoptEncoderPair · method · L38-L60 — public async Task<ToolPair> AdoptEncoderPair(EncoderCandidate candidate,string? expected,bool confirmed,CancellationToken token)
