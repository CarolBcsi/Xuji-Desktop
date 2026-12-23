# src/Xuji.Core/WatchOutcome.cs

- WatchOutcome · class · L5-L70 — internal sealed class WatchOutcome
- FailedHosts · variable · L9-L9 — internal IEnumerable<string> FailedHosts=>interrupted.Keys;
- Interrupted · method · L10-L10 — internal void Interrupted(string host,string reason)=>interrupted[host]=reason;
- Provider · method · L12-L20 — static string Provider(string name)=>name switch
- Transport · method · L21-L28 — internal static string Transport(Exception error)=>error switch
- Classify · method · L31-L46 — internal static string Classify(string status,bool reading=false)
- Note · method · L47-L47 — internal void Note(string name,string status,bool reading=false)=>problems[Provider(name)]=Classify(status,reading);
- Note · method · L48-L49 — internal void Note(string name,Exception error,bool reading=false)=>problems[Provider(name)]=
- Summary · method · L51-L60 — internal string Summary(string result,IEnumerable<string> retryHosts,Func<string,string> hostName)
- Present · method · L62-L69 — internal static string Present(string status)
