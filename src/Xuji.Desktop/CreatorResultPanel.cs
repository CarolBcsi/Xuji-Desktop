using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

// A user's notes, never platform evidence or a trigger for the background queue.
public sealed class CreatorResultPanel : UserControl {
    public event Action<string>? NavigateRequested;
    internal Func<long,IEnumerable<NativeReceiptView>>? CurrentReceipts {get;set;}
    static readonly string[] States=["待核","已受理","审核中","公开","退回","仅自见","锁定","未受理"];
    sealed record Note(string Uid,string Aid,string Bvid,int Episode,string State,DateTimeOffset Recorded){
        [JsonIgnore] public string Work {get;init;}="";
        [JsonIgnore] public string Label=>$"{(Work.Length>0?Work:"未匹配本机回执")}  ·  第 {Episode} 集  ·  {State}\n"+
            $"{Recorded.ToLocalTime():yyyy-MM-dd HH:mm}  ·  "+
            $"AV {Show(Aid)}  /  {Show(Bvid)}";
        static string Show(string id)=>id==""?"未取得":id;
    }
    readonly TextBox uid=Field(),aid=Field(),bvid=Field(),episode=Field();
    readonly ComboBox state=new(){ItemsSource=States,SelectedIndex=0,Padding=new Thickness(4)};
    readonly ListBox history=new(){DisplayMemberPath=nameof(Note.Label),MaxHeight=155,Visibility=Visibility.Collapsed,Margin=new Thickness(0,9,0,9)};
    readonly TextBlock status=Hint("输入公开 UID，点“查看历史”可接续本机记录。");
    static TextBox Field()=>new(){IsUndoEnabled=false,Padding=new Thickness(4)};
    static TextBlock Hint(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,6),
        Foreground=CreatorVisual.Muted,FontSize=13};

    public CreatorResultPanel(){
        var body=new StackPanel{Margin=new Thickness(15),MaxWidth=800,HorizontalAlignment=HorizontalAlignment.Left};
        Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        body.Children.Add(CreatorVisual.Heading("\uE70F","手工记录投稿结果"));
        body.Children.Add(Hint("仅作本机备忘，不影响自动排片。平台回查结果请看「回执与核序」。"));
        void Row(string title,Control input){
            var line=new DockPanel{Margin=new Thickness(0,2,0,3)};
            line.Children.Add(new TextBlock{Text=title,Width=70,VerticalAlignment=VerticalAlignment.Center});
            line.Children.Add(input);body.Children.Add(line);
        }
        void Buttons(params (string Label,Action Click)[] actions){
            var line=new WrapPanel();
            foreach(var (label,click) in actions){
                var b=new Button{Content=label,Margin=new Thickness(0,4,6,1),Padding=new Thickness(7,4,7,4)};
                if(label=="保存到本机")CreatorVisual.SetAction(b,true);
                b.Click+=(_,_)=>click();
                line.Children.Add(b);
            }
            body.Children.Add(line);
        }
        Row("公开 UID",uid);
        Buttons(("查看历史",()=>Access(false)),("稿件与合集",()=>NavigateRequested?.Invoke("")));
        body.Children.Add(history);
        history.SelectionChanged+=(_,_)=>{
            if(history.SelectedItem is not Note n||n.Uid!=uid.Text.Trim())return;
            aid.Text=n.Aid;bvid.Text=n.Bvid;episode.Text=n.Episode.ToString(CultureInfo.InvariantCulture);
            state.SelectedItem=n.State;
            status.Text="已载入手工记录。改选新状态后保存会保留历史。";
        };
        Row("集号",episode);Row("AID",aid);Row("BVID",bvid);Row("手工结果",state);
        body.Children.Add(Hint("已受理等结果须有双编号。待核、未受理可暂缺编号。只保存公开编号、集号、状态和记录时间。"));
        Buttons(("保存到本机",()=>Access(true)),("按编号定位",OpenWork),("清空输入",ClearInput));
        body.Children.Add(status);
        uid.TextChanged+=(_,_)=>{history.ItemsSource=null;history.Visibility=Visibility.Collapsed;ClearInput();};
    }

    long boundAccount;
    internal void BindAccount(long account){
        if(boundAccount==account)return;
        boundAccount=account;
        uid.IsReadOnly=account>0;
        uid.Text=account>0?account.ToString(CultureInfo.InvariantCulture):"";
        status.Text=account>0?"已使用当前账号 UID，可查看本机手工记录。":"输入公开 UID，点“查看历史”可接续本机记录。";
    }
    void ClearInput(){
        history.SelectedIndex=-1;episode.Clear();aid.Clear();bvid.Clear();state.SelectedIndex=0;
        status.Text="未修改历史。仅填写公开信息，不要粘贴登录资料。";
    }
    static bool Id(string? value)=>value is {Length:>0 and <=16}&&value[0]!='0'&&value.All(char.IsAsciiDigit)&&
        long.TryParse(value,out long n)&&n<=9007199254740991;
    static bool Bv(string? value)=>value is {Length:12}&&value.StartsWith("BV",StringComparison.Ordinal)&&value.All(char.IsAsciiLetterOrDigit);
    static bool Valid(Note n)=>Id(n.Uid)&&n.Episode is >=1 and <=99999&&States.Contains(n.State)&&
        (n.Aid==""||Id(n.Aid))&&(n.Bvid==""||Bv(n.Bvid))&&
        (n.State is "待核" or "未受理"||n.Aid!=""&&n.Bvid!="")&&n.Recorded>=DateTimeOffset.UnixEpoch;
    void OpenWork(){
        var bv=bvid.Text.Trim();var av=aid.Text.Trim();
        if(bv==""?!Id(av):!Bv(bv)){status.Text="请提供完整的 BV 号或纯数字 AID。";return;}
        NavigateRequested?.Invoke(bv==""?"av"+av:bv);
    }
    void Access(bool save){
        var account=uid.Text.Trim();
        if(!Id(account)){status.Text="请填写有效的公开数字 UID。";return;}
        if(save&&(!int.TryParse(episode.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var ep)||
            ep is <1 or >99999)){status.Text="请填写 1–99999 的集号。";return;}
        var next=save?new Note(account,aid.Text.Trim(),bvid.Text.Trim(),int.Parse(episode.Text.Trim(),CultureInfo.InvariantCulture),
            state.SelectedItem as string??"",DateTimeOffset.UtcNow):null;
        if(next!=null&&!Valid(next)){status.Text="请核对纯数字 AID 和 12 位 BV 号。未知结果请先选待核。";return;}
        try{
            var folder=ShelfFiles.Folder(RuntimePaths.TestDirectory??Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            foreach(var part in new[]{"Xuji","CreatorReceipts"}){
                var child=Path.Combine(folder,part);
                if(!save&&!Directory.Exists(child)){ShowNotes([],"暂无本机手工记录。");return;}
                folder=ShelfFiles.Folder(Directory.CreateDirectory(child).FullName);
            }
            // Hold the writer lock across read, duplicate check and atomic publication.
            using var gate=save?new FileStream(Path.Combine(folder,"write.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None):null;
            var path=Path.Combine(folder,account+".json");
            List<Note> rows=[];
            if(File.Exists(path)){
                var file=new FileInfo(path);
                if((file.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0||file.Length>4*1024*1024)
                    throw new InvalidDataException();
                using var input=File.OpenRead(path);
                rows=JsonSerializer.Deserialize<List<Note>>(input)??throw new InvalidDataException();
                if(rows.Any(n=>n==null||n.Uid!=account||!Valid(n)))throw new InvalidDataException();
            }
            if(next==null){ShowNotes(rows,$"本机手工记录 {rows.Count} 条，最新在上。");return;}
            if(rows.Any(n=>(next.Aid!=""&&n.Aid==next.Aid||next.Bvid!=""&&n.Bvid==next.Bvid)&&
                (n.Episode!=next.Episode||next.Aid!=""&&n.Aid!=""&&n.Aid!=next.Aid||
                 next.Bvid!=""&&n.Bvid!=""&&n.Bvid!=next.Bvid))){
                status.Text="同一公开编号已对应其他编号或集号，未保存。请先到稿件管理核对。";return;
            }
            if(rows.LastOrDefault(n=>n.Episode==next.Episode&&n.Aid==next.Aid&&n.Bvid==next.Bvid)?.State==next.State){
                ShowNotes(rows,"已有相同手工结果，未重复保存。");return;
            }
            rows.Add(next);
            var bytes=JsonSerializer.SerializeToUtf8Bytes(rows);
            if(bytes.Length>4*1024*1024){status.Text="本机记录已达容量上限，历史未修改。";return;}
            var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                output.Write(bytes);output.Flush(true);
            }
            File.Move(temp,path,true);
            ShowNotes(rows,"手工记录已保存到本机。平台状态请以稿件管理为准。");
        }catch(Exception ex)when(ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
            status.Text="本机记录不可读、被占用或不能写入，请稍后重试。未操作平台。";
        }
    }
    void ShowNotes(List<Note> rows,string message){
        // Never associate on an episode number alone, or on an unverified
        // manually entered UID. A display label must not enter the note file.
        var matches=(boundAccount>0?CurrentReceipts?.Invoke(boundAccount):null)??[];
        var titles=matches.Where(r=>r.Aid>0&&r.Bvid.Length>0&&r.Episode>0&&r.Online!="身份待核")
            .GroupBy(r=>(r.Aid.ToString(CultureInfo.InvariantCulture),r.Bvid,r.Episode)).Where(g=>g.Count()==1)
            .ToDictionary(g=>g.Key,g=>g.First().Title);
        history.Visibility=rows.Count>0?Visibility.Visible:Visibility.Collapsed;
        history.ItemsSource=rows.AsEnumerable().Reverse().Select(n=>n with{
            Work=titles.GetValueOrDefault((n.Aid,n.Bvid,n.Episode),"")}).ToArray();status.Text=message;
    }
}
