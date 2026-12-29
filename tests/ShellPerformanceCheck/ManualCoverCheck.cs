using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void ManualCoverCheck(MainWindow w){
        if(RuntimePaths.TestDirectory==null||CreatorProfile.Exists)throw new InvalidOperationException("仅允许隔离封面检查");
        const string file="隔离稿甲",other="隔离稿乙",proof="摘要一";
        int samples=0;
        VideoCoverFrame[] frames=[];
        Task<(VideoCoverFrame[]? Frames,bool Verified)> Sample(string path,string digest,string? raw,CancellationToken token){
            token.ThrowIfCancellationRequested();
            if(path!=file&&path!=other||raw!="隔离原片")throw new InvalidOperationException("抽帧输入不匹配");
            // Identity markers only. The hidden panel never decodes a thumbnail
            // and the sampler cannot call FFmpeg, open a file or contact a service.
            var tag=(byte)++samples;
            frames=[new(8,[tag,1]),new(28,[tag,2]),new(48,[tag,3]),new(9,[tag,4,4])];
            return Task.FromResult<(VideoCoverFrame[]?,bool)>((frames,true));
        }
        var panel=new VideoCoverPanel(Sample);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        T Field<T>(string name)=>(T)typeof(VideoCoverPanel).GetField(name,flags)!.GetValue(panel)!;
        var options=Field<WrapPanel>("choices");
        RadioButton Radio(int index)=>(RadioButton)options.Children[index];
        static void Click(ButtonBase control){
            // Invoke WPF's own click path, including ToggleButton.OnToggle.
            // Raising ClickEvent alone would not actually check a radio button.
            typeof(ButtonBase).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(control,null);
        }
        void Space(RadioButton option){
            var source=PresentationSource.FromVisual(w)!;
            foreach(var routed in new[]{Keyboard.KeyDownEvent,Keyboard.KeyUpEvent})
                option.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Space){RoutedEvent=routed});
        }
        byte[]? Read(string path=file,string digest=proof)=>
            panel.SelectedAsync(path,digest,default).GetAwaiter().GetResult();
        bool Selected(int i,string path=file,string digest=proof)=>ReferenceEquals(Read(path,digest),frames[i].Jpeg)&&
            Radio(i).IsChecked==true&&options.Children.OfType<RadioButton>().Count(r=>r.IsChecked==true)==1;
        try{
            panel.Prefer(PostingCoverMode.Early);
            panel.LoadVideo(file,proof,"隔离原片");
            Check(samples==0&&Selected(0)&&samples==1,"隐藏时延后抽帧，实际使用时选到靠前帧");
            panel.Prefer(PostingCoverMode.Late);
            Check(Selected(2),"自动选择尚未手动变更时可跟随新的偏好");
            Click(Radio(2));
            panel.Prefer(PostingCoverMode.Detail);
            Check(Selected(2)&&samples==1,"点击已勾选的自动帧也算手选，更改偏好不覆盖它");
            Click(Radio(1));
            panel.Prefer(PostingCoverMode.Early);
            Check(Selected(1),"鼠标重选其他封面后保留本稿手选结果");
            var prior=Radio(1);
            Click(Field<Button>("again"));
            Check(panel.Selected(file,proof)==null&&Selected(0)&&samples==2,"换一批清除上次手选，按最新偏好重新抽帧");
            Space(Radio(2));
            panel.Prefer(PostingCoverMode.Middle);
            Check(Selected(2),"空格键更改封面后切换偏好不覆盖键盘选择");
            panel.LoadVideo(other,proof,"隔离原片");
            Check(Read()==null&&Selected(1,other)&&samples==3,"换稿后重新按最新偏好选择，不跨文件复用");
            Click(prior);
            Check(Selected(1,other),"上一批已移除的选择按钮不能改写新稿");
            Click(Radio(2));
            panel.Prefer(PostingCoverMode.Detail);
            panel.LoadVideo(other,"摘要二","隔离原片");
            Check(Read(other,proof)==null&&Selected(3,other,"摘要二")&&samples==4,"同名文件摘要变化不继承手选帧");
            Click(Radio(0));
            panel.Reset();
            Check(options.Children.Count==0&&Read(other,"摘要二")==null&&samples==4,"重置清除封面及手选，不再启动抽帧");
        }finally{panel.Reset();}
    }
}
