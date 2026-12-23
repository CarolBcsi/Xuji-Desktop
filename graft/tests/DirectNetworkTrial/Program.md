# tests/DirectNetworkTrial/Program.cs

- DirectTrial · class · L12-L282 — static partial class DirectTrial
- Short · method · L29-L35 — static string Short(Exception e)=>e switch
- Log · method · L36-L43 — static void Log(string message)
- Render · method · L44-L51 — static void Render(string line)
- Network · class · L52-L55 — sealed record Network(bool Proxy,bool Tunnel,bool Internet)
- Ready · variable · L53-L53 — internal bool Ready=>!Proxy&&!Tunnel&&Internet;
- ToString · method · L54-L54 — public override string ToString()=>$"系统代理 {(Proxy?"开":"关")} · FlClash 虚拟网卡 {(Tunnel?"开":"关")} · 网络 {(Internet?"已连接":"未就绪")}";
- State · method · L56-L65 — static Network State()
- Stable · class · L66-L69 — sealed class Stable
- Observe · method · L68-L68 — public bool Observe(Network n){ticks=n.Ready?ticks+1:0;return ticks>=4;}
- AwaitAniCh · method · L70-L78 — static async Task<bool> AwaitAniCh(string folder,TimeSpan timeout,CancellationToken ct)
- TestPair · method · L79-L95 — static async Task<bool> TestPair(string folder)
- Main · method · L96-L128 — [STAThread] static int Main(string[] args)
- Show · method · L129-L150 — static void Show(Application app)
- WaitAndCheck · method · L151-L210 — static async Task WaitAndCheck()
- ProgressReport · class · L211-L213 — sealed class ProgressReport(Action<string> callback):IProgress<string>
- Report · method · L212-L212 — public void Report(string msg){if(!msg.Contains("://")&&msg.Length<190)callback(msg);}
- Primary · method · L214-L281 — static async Task<string> Primary(SourceProvider provider,SourceCandidate hit,string body,EpisodeLine[] lines,
