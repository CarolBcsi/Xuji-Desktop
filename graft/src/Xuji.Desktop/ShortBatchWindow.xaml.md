# src/Xuji.Desktop/ShortBatchWindow.xaml.cs

- ShortBatchWindow · class · L8-L114 — public partial class ShortBatchWindow : Window
- ShortBatchWindow · method · L14-L37 — public ShortBatchWindow()
- Current · variable · L38-L38 — TimelineRecipe Current=>(TimelineRecipe)Timeline.SelectedIndex;
- Confirmed · variable · L39-L39 — bool Confirmed=>Rights.IsChecked==true&&(Current==TimelineRecipe.Short||ConfirmTimeline.IsChecked==true);
- UpdateConfirmation · method · L40-L40 — void UpdateConfirmation()=>QueueButton.IsEnabled=pending==null&&plan!=null&&Confirmed;
- Reset · method · L41-L45 — void Reset()
- PrefixChanged · method · L46-L46 — void PrefixChanged(object sender,TextChangedEventArgs e){if(IsInitialized)Reset();}
- Pick · method · L47-L49 — static OpenFileDialog Pick(bool many)=>new(){Multiselect=many,Filter="本机授权样片|*.mp4",AddToRecent=false,
- PickInputs · method · L50-L55 — void PickInputs(object sender,RoutedEventArgs e)
- SetBatchFiles · method · L56-L61 — public void SetBatchFiles(string[] inputs,string ending,string destination)
- ChooseInputs · method · L62-L66 — void ChooseInputs(string[] inputs)
- PickTail · method · L67-L70 — void PickTail(object sender,RoutedEventArgs e)
- PickFolder · method · L71-L74 — void PickFolder(object sender,RoutedEventArgs e)
- PreviewClick · method · L75-L75 — async void PreviewClick(object sender,RoutedEventArgs e)=>await Execute(false);
- QueueClick · method · L76-L76 — async void QueueClick(object sender,RoutedEventArgs e)=>await Execute(true);
- CancelClick · method · L77-L77 — void CancelClick(object sender,RoutedEventArgs e)=>pending?.Cancel();
- Dismiss · method · L78-L78 — void Dismiss(object sender,RoutedEventArgs e)=>Close();
- Execute · method · L79-L113 — async Task Execute(bool enqueue)
