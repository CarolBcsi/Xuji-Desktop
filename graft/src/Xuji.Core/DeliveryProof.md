# src/Xuji.Core/DeliveryProof.cs

- ProofLine · class · L2-L2 — public sealed record ProofLine(string Stage,string State,string Detail);
- ProofProgress · class · L3-L3 — public sealed record ProofProgress(int Done,int Total,int Episode,string Stage);
- ProofRow · class · L4-L4 — public sealed record ProofRow(int Episode,string Origin,string State,string Next,bool Review,bool Completed,bool Confirmed,long Bytes,string Digest,long Aid,string Bvid,string Day,ProofLine[] Lines);
- ProofSheet · class · L5-L5 — public sealed record ProofSheet(string Show,int Season,string Title,string Intent,long Generation,bool Verified,DateTimeOffset Captured,ProofRow[] Rows,string Stamp);
