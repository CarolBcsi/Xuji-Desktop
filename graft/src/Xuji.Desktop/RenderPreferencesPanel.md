# src/Xuji.Desktop/RenderPreferencesPanel.cs

- RenderPreferencesPanel · class · L8-L168 — public sealed class RenderPreferencesPanel : UserControl
- RenderPreferencesPanel · method · L31-L84 — public RenderPreferencesPanel()
- Message · method · L85-L88 — void Message(string text,bool failed=false)
- ValidFactor · method · L89-L89 — bool ValidFactor(out int n)=>int.TryParse(factor.Text,NumberStyles.None,CultureInfo.InvariantCulture,out n)&&n is >=1 and <=51;
- Selection · method · L90-L94 — RenderPreferences Selection(int n)
- ShowDraft · method · L95-L101 — void ShowDraft()
- SyncPreset · method · L102-L107 — void SyncPreset()
- ShowQuality · method · L108-L124 — void ShowQuality()
- Fill · method · L125-L132 — void Fill(RenderPreferences prefs)
- Header · method · L133-L139 — void Header(RenderPreferences prefs)
- ShowCurrent · method · L140-L145 — void ShowCurrent(RenderPreferences prefs)
- LoadSettings · method · L146-L156 — void LoadSettings()
- SaveSettings · method · L157-L167 — void SaveSettings()
