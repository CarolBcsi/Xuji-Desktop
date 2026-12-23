namespace Xuji.Core;
public sealed record ProofLine(string Stage,string State,string Detail);
public sealed record ProofProgress(int Done,int Total,int Episode,string Stage);
public sealed record ProofRow(int Episode,string Origin,string State,string Next,bool Review,bool Completed,bool Confirmed,long Bytes,string Digest,long Aid,string Bvid,string Day,ProofLine[] Lines);
public sealed record ProofSheet(string Show,int Season,string Title,string Intent,long Generation,bool Verified,DateTimeOffset Captured,ProofRow[] Rows,string Stamp);
