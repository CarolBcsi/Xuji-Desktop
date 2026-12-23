using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

// Read-only local inspection. Publishing requires an independently verified queue item.
public sealed class CreatorMediaPanel : UserControl {
    public event Action<CreatorCandidate?>? CandidateChanged;
    readonly Button inventory=ActionButton("Inventory","浏览成片目录…");
    readonly Button choose=ActionButton("Choose","选择 MP4…"),check=ActionButton("Check","重新核验"),
        copy=ActionButton("Copy","复制文件路径"),folder=ActionButton("Folder","打开文件夹"),
        clear=ActionButton("Clear","取消选择"),cut=ActionButton("Cut","剪辑与拼接…");
    readonly TextBlock details=Note(),status=Note();
    readonly ProgressBar checking=new(){Height=3,Foreground=MediaSurface.Primary,Visibility=Visibility.Collapsed};
    readonly CheckBox consent=new(){Name="CreatorMediaRights",Margin=new Thickness(0,6,0,5),
        Content=new TextBlock{Text="我确认有权向本次选定的账号投稿这份成片",TextWrapping=TextWrapping.Wrap}};
    readonly TextBox digest=new(){IsReadOnly=true,IsUndoEnabled=false,TextWrapping=TextWrapping.Wrap,
        Margin=new Thickness(0,3,0,4),Visibility=Visibility.Collapsed};
    FileStream? pin;
    CancellationTokenSource? work;
    string? selected;
    static Button ActionButton(string id,string text)=>new(){Name="CreatorMedia"+id,Content=text,
        Margin=new Thickness(0,3,6,3),Padding=new Thickness(8,4,8,4)};
    static TextBlock Note()=>new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,3)};

    public CreatorMediaPanel(){
        status.Foreground=MediaSurface.Muted;status.FontSize=13;
        digest.FontSize=12;digest.FontFamily=new System.Windows.Media.FontFamily("Consolas");
        System.Windows.Automation.AutomationProperties.SetName(digest,"已核验成片 SHA-256");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(status,System.Windows.Automation.AutomationLiveSetting.Polite);
        MediaSurface.Highlight(choose);
        var actions=new WrapPanel{Children={choose,inventory,check,clear,cut}};
        inventory.Click+=async (_,_)=>{
            var browser=new CreatorInventoryWindow(Path.GetDirectoryName(selected)??""){Owner=Window.GetWindow(this),ReturnToPicker=true};
            browser.ShowDialog();
            if(browser.ChosenItem is {} item&&item.CanChoose){
                await Inspect(item.Path);
                if(pin!=null&&selected==item.Path)CandidateChanged?.Invoke(item);
            }
        };
        cut.Click+=async (_,_)=>{
            var editor=new CreatorCutWindow(selected??""){Owner=Window.GetWindow(this),ReturnToPicker=true};
            editor.ShowDialog();
            if(editor.FinishedFile is {} file)await Inspect(file);
        };
        Content=new StackPanel{Children={
            MediaSurface.Heading("本机成片","\uE8B2"),actions,checking,details,digest,consent,
            new WrapPanel{Children={copy,folder}},status}};
        choose.Click+=async (_,_)=>{
            var picker=new OpenFileDialog{Filter="MP4 视频|*.mp4",AddToRecent=false,DereferenceLinks=false,
                Title="选择自己有权投稿的本机 MP4",Multiselect=false,CheckFileExists=true,
                InitialDirectory=MediaToolDefaults.Folder(true)};
            if(picker.ShowDialog(Window.GetWindow(this))==true)await Inspect(picker.FileName);
        };
        check.Click+=async (_,_)=>{if(selected is {} file)await Inspect(file);};
        clear.Click+=(_,_)=>Reset();
        consent.Checked+=(_,_)=>Controls();
        consent.Unchecked+=(_,_)=>Controls();
        copy.Click+=(_,_)=>Use(true);
        folder.Click+=(_,_)=>Use(false);

        Reset();
    }
    void Controls(){
        choose.IsEnabled=inventory.IsEnabled=cut.IsEnabled=work==null;
        checking.Visibility=work==null?Visibility.Collapsed:Visibility.Visible;
        checking.IsIndeterminate=work!=null;
        details.Visibility=details.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        check.IsEnabled=selected!=null&&work==null;
        clear.IsEnabled=selected!=null;
        consent.IsEnabled=pin!=null&&work==null;
        copy.IsEnabled=folder.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
    }
    internal void Reset(){
        work?.Cancel();work=null;
        pin?.Dispose();pin=null;selected=null;
        CandidateChanged?.Invoke(null);
        consent.IsChecked=false;
        digest.Clear();digest.Visibility=Visibility.Collapsed;details.Text="";
        status.Text="手选 MP4 只用于本机核验。请在左侧排片中选集，已绑定的投稿目标保持不变。";
        Controls();
    }
    static string Validate(string file){
        if(!Path.IsPathFullyQualified(file)||file.Any(c=>char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))
            throw new InvalidDataException("请选择本机完整路径。");
        var path=ShelfFiles.Sample(Path.GetDirectoryName(file)??"",Path.GetFileName(file));
        if(!string.Equals(file,path,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请使用规范文件路径。");
        return path;
    }
    internal string? Verified(CreatorQueueItem item)=>work==null&&pin!=null&&selected==item.File&&digest.Text.Length==64&&
        (item.FreshSha256==null||digest.Text.Equals(item.FreshSha256,StringComparison.OrdinalIgnoreCase))?digest.Text:null;
    internal async Task PrepareQueueItem(CreatorQueueItem item){
        await Inspect(item.File);
        if(Verified(item)!=null)
            CandidateChanged?.Invoke(new CreatorCandidate(item.File,item.Title,item.Show,item.Collection,item.Episode,"待线上复核",false));
    }
    async Task Inspect(string file){
        var before=selected==file?digest.Text:"";
        Reset();
        using var cts=new CancellationTokenSource();
        selected=file;work=cts;Controls();
        status.Text="正在只读核对视频与 SHA-256…";
        FileStream? stream=null;
        try{
            stream=new FileStream(Validate(file),FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.Asynchronous);
            var info=await Task.Run(()=>ReadMovie(stream,cts.Token),cts.Token);
            stream.Position=0;
            string hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,cts.Token));
            cts.Token.ThrowIfCancellationRequested();
            Validate(file);
            details.Text=$"{Path.GetFileName(file)}\n{stream.Length:N0} 字节 · {info}\nSHA-256";
            digest.Text=hash;digest.Visibility=Visibility.Visible;
            pin=stream;stream=null;
            status.Text=before!=""&&before!=hash?"文件已变更，请重新确认内容与授权。":
                "已只读锁定此文件。投稿目标取自左侧排片，仍须核对账号和成片指纹。";
        }catch(OperationCanceledException){}
        catch(InvalidDataException e){if(work==cts)status.Text=e.Message;}
        catch(Exception){if(work==cts)status.Text="无法读取。请检查文件是否存在、被占用或已损坏。";}
        finally{
            stream?.Dispose();
            if(work==cts){
                work=null;Controls();
                if(pin!=null)CandidateChanged?.Invoke(null);
            }
        }
    }
    void Use(bool clipboard){
        if(pin==null||work!=null||selected==null||consent.IsChecked!=true)return;
        try{
            var path=Validate(selected);
            if(!File.Exists(path)||!string.Equals(pin.Name,path,StringComparison.OrdinalIgnoreCase))
                throw new IOException();
            if(clipboard){
                Clipboard.SetText(path);
                status.Text="已复制本机路径，未上传。";
            }else{
                Process.Start(new ProcessStartInfo(Path.GetDirectoryName(path)!){UseShellExecute=true});
                status.Text="请核对文件名。尚未由本助手上传或投稿。";
            }
        }catch(Exception){status.Text="操作未完成，请重新核验或稍后重试。";}
    }

    // Read only box headers, movie duration and track handlers. No decoder, network or external tool.
    static string ReadMovie(Stream input,CancellationToken token){
        int remaining=50000,video=0,audio=0;
        bool media=false,format=false;
        double seconds=0;
        Span<byte> header=stackalloc byte[8];
        static uint Word(ReadOnlySpan<byte> bytes)=>BinaryPrimitives.ReadUInt32BigEndian(bytes);
        static ulong Wide(ReadOnlySpan<byte> bytes)=>BinaryPrimitives.ReadUInt64BigEndian(bytes);
        static InvalidDataException Invalid()=>new("MP4 结构不完整或没有可识别的视频轨，请重新导出成片。");
        IEnumerable<(uint Kind,long Start,long End)> Boxes(long from,long until){
            byte[] bytes=new byte[8];
            while(from<until){
                token.ThrowIfCancellationRequested();
                if(--remaining<0||until-from<8)throw Invalid();
                input.Position=from;input.ReadExactly(bytes);
                ulong size=Word(bytes);uint kind=Word(bytes.AsSpan(4));
                if(size==1){
                    if(until-from<16)throw Invalid();
                    input.ReadExactly(bytes);size=Wide(bytes);
                }else if(size==0)size=(ulong)(until-from);
                if(size<(ulong)(input.Position-from)||size>(ulong)(until-from))throw Invalid();
                from+=(long)size;
                yield return (kind,input.Position,from);
            }
        }
        foreach(var box in Boxes(0,input.Length)){
            if(box.Kind==0x66747970&&box.End-box.Start>=8)format=true; // ftyp
            if(box.Kind==0x6D646174&&box.End>box.Start)media=true; // mdat
            if(box.Kind!=0x6D6F6F76)continue; // moov
            foreach(var part in Boxes(box.Start,box.End)){
                if(part.Kind==0x6D766864){ // mvhd
                    input.Position=part.Start;
                    int v=input.ReadByte();
                    if(v is not (0 or 1)||part.End-part.Start<(v==1?32:20))throw Invalid();
                    input.Position=part.Start+(v==1?20:12);
                    input.ReadExactly(header[..4]);uint scale=Word(header);
                    input.ReadExactly(header[..(v==1?8:4)]);
                    ulong duration=v==1?Wide(header):Word(header);
                    if(scale>0&&duration!=(v==1?ulong.MaxValue:uint.MaxValue))seconds=(double)duration/scale;
                }
                if(part.Kind!=0x7472616B)continue; // trak
                foreach(var track in Boxes(part.Start,part.End).Where(b=>b.Kind==0x6D646961)) // mdia
                foreach(var h in Boxes(track.Start,track.End).Where(b=>b.Kind==0x68646C72)){ // hdlr
                    if(h.End-h.Start<12)throw Invalid();
                    input.Position=h.Start+8;input.ReadExactly(header[..4]);
                    if(Word(header)==0x76696465)video++;
                    if(Word(header)==0x736F756E)audio++;
                }
            }
        }
        if(!format||!media||video==0)throw Invalid();
        return (seconds>0?$"{seconds:N2} 秒":"时长待核对")+" · "+(audio==0?"未见音轨":$"{audio} 条音轨");
    }
}
