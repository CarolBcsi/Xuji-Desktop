# src/Xuji.Desktop/LiveEpisodesPanel.cs

- LiveEpisodesPanel · class · L11-L238 — public sealed class LiveEpisodesPanel:UserControl
- Series · class · L36-L39 — sealed record Series(LiveEpisodeShow Show,int Gaps,int Reviews,int Joined)
- Label · variable · L37-L37 — public string Label=>Show.Label+(Gaps>0?$"   ·   缺 {Gaps} 集":"")+(Reviews>0?$"   ·   待核 {Reviews} 集":"");
- Issue · variable · L38-L38 — public bool Issue=>Gaps>0||Reviews>0;
- Line · method · L42-L42 — static TextBlock Line()=>new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,3),VerticalAlignment=VerticalAlignment.Center};
- LiveEpisodesPanel · method · L44-L121 — public LiveEpisodesPanel()
- SetAccount · method · L123-L132 — internal void SetAccount(long uid,CreatorDirectory? value)
- Clear · method · L134-L143 — void Clear()
- Refresh · method · L145-L176 — internal async void Refresh()
- SelectShows · method · L178-L194 — void SelectShows()
- NavigateIssue · method · L196-L203 — void NavigateIssue(int step)
- GapList · method · L204-L211 — internal string GapList()
- Display · method · L213-L237 — void Display()
