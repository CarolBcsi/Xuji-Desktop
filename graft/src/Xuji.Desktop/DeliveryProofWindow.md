# src/Xuji.Desktop/DeliveryProofWindow.cs

- DeliveryProofWindow · class · L10-L200 — public sealed class DeliveryProofWindow:Window
- Note · method · L31-L32 — static TextBlock Note(string key)=>new(){Name="Proof46"+key,TextWrapping=TextWrapping.Wrap,
- Btn · method · L33-L34 — static Button Btn(string key,string caption)=>new(){Name="Proof46"+key,Content=caption,
- Table · method · L35-L52 — static DataGrid Table(string key,params (string Header,string Field,int Width)[] cols)
- DeliveryProofWindow · method · L53-L102 — public DeliveryProofWindow(string show,int season,int[] episodes)
- Buttons · method · L103-L111 — void Buttons()
- Cancel · method · L112-L115 — void Cancel()
- Clear · method · L116-L119 — void Clear()
- Run · method · L120-L132 — async void Run(Func<CancellationToken,Task> operation)
- Present · method · L133-L141 — void Present(ProofSheet data)
- Filter · method · L142-L149 — void Filter()
- Explain · method · L150-L154 — void Explain()
- Read · method · L155-L164 — async Task Read(CancellationToken token)
- Track · method · L165-L173 — IProgress<ProofProgress> Track(string label,CancellationToken token)
- Verify · method · L174-L184 — async Task Verify(ProofSheet current,CancellationToken token)
- Export · method · L185-L199 — async Task Export(ProofSheet current,CancellationToken token)
