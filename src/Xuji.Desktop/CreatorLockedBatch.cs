using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Xuji.Core;

namespace Xuji.Desktop;

internal enum RemovalMode { Cancel, Native, OpenPlatform, Manual }

internal sealed class RemovalApproval:IDisposable {
    internal RemovalMode Mode;
    internal string ClientId="", AppSecret="", AccessToken="";
    public void Dispose(){ClientId=AppSecret=AccessToken="";}
}

public sealed partial class CreatorWorkspace {
    // Never silently downgrade a mixed selection into a partial delete.
    internal static bool ExactLockedBatch(ArchiveRemoval[] targets,long uid,CreatorDirectory? directory){
        if(directory==null||!ArchiveRemoval.MatchesBatch(targets,uid,directory)||
            directory.Seasons.Any(s=>!s.Complete||s.Members.Length!=s.Count))return false;
        var actual=NativeArchive.Directory(directory).Videos.ToDictionary(r=>r.Aid!.Value);
        return targets.All(t=>t.Row.State==-4&&ArchiveRemovalWindow.CanMatch(t)&&
            actual.TryGetValue(t.Row.Aid!.Value,out var item)&&item==t.Row);
    }

    internal async Task<RemovalApproval> ReviewLockedAsync(string description,int count,CancellationToken ct,bool locked=true){
        string label=locked?"锁定稿":"稿件";
        var answer=new TaskCompletionSource<RemovalApproval>(TaskCreationOptions.RunContinuationsAsynchronously);
        var root=new DockPanel{Margin=new Thickness(10)};
        var heading=CreatorVisual.Heading("\uE74D",$"核对{label} · {count} 条");
        var methods=new ComboBox{Name="LockedRemovalMethod",ItemsSource=new[]{
            "当前投稿账号 · 原生批量处理","开放平台 · 已有 ARC_BASE 授权","当前投稿账号 · 逐条确认"},
            SelectedIndex=0,Padding=new Thickness(9,5,9,5),Margin=new Thickness(0,3,0,3),MinWidth=200};
        var info=Note("");
        var banner=new StackPanel{Children={heading,methods,info}};
        DockPanel.SetDock(banner,Dock.Top);root.Children.Add(banner);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,6,0,0)};
        DockPanel.SetDock(buttons,Dock.Bottom);root.Children.Add(buttons);
        var back=Button("取消");back.Name="CancelLockedRemoval";
        var ok=Button("");ok.Name="ConfirmLockedRemoval";
        buttons.Children.Add(back);buttons.Children.Add(ok);
        PasswordBox Input(string id)=>new(){Name=id,Width=196,AllowDrop=false,Padding=new Thickness(6),Margin=new Thickness(3)};
        var app=Input("ArchiveAppId");var secret=Input("ArchiveAppSecret");var token=Input("ArchiveToken");
        var fields=new WrapPanel{Children={Note("应用 ID"),app,Note("应用密钥"),secret,Note("已授权令牌"),token}};
        var list=new TextBox{Name="LockedRemovalPreview",IsReadOnly=true,Text=description,Padding=new Thickness(9),
            TextWrapping=TextWrapping.Wrap,BorderThickness=new Thickness(0),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        root.Children.Add(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            Content=new StackPanel{Children={fields,CreatorVisual.Card(list,4)}}});
        void Clear(){app.Clear();secret.Clear();token.Clear();}
        void Validate(){
            ok.IsEnabled=methods.SelectedIndex is 0 or 2||methods.SelectedIndex==1&&
                !string.IsNullOrWhiteSpace(app.Password)&&!string.IsNullOrWhiteSpace(secret.Password)&&
                !string.IsNullOrWhiteSpace(token.Password);
            CreatorVisual.SetAction(ok,ok.IsEnabled,true);
        }
        void Update(){
            bool api=methods.SelectedIndex==1;
            fields.Visibility=api?Visibility.Visible:Visibility.Collapsed;
            if(!api)Clear();
            info.Text=methods.SelectedIndex switch{
                0=>"使用当前投稿登录。确认后逐条核对并提交，平台拒绝或状态改变即停止。不会打开网页，也不会自动重试。",
                1=>"仅供已获许可的应用。只使用官方接口，输入仅供本批使用，不写入磁盘。请勿填写登录密码或 Cookie。",
                _=>"每条均在本页单独确认，只处理当前账号所选稿件。"};
            ok.Content=methods.SelectedIndex==2?"逐条核对":$"确认删除 {count} 条{label}";
            Validate();
        }
        foreach(var field in new[]{app,secret,token})field.PasswordChanged+=(_,_)=>Validate();
        methods.SelectionChanged+=(_,_)=>Update();
        back.Click+=(_,_)=>answer.TrySetResult(new());
        root.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;answer.TrySetResult(new());}};
        root.Loaded+=(_,_)=>back.Focus();
        ok.Click+=(_,_)=>{
            if(!ok.IsEnabled||answer.Task.IsCompleted)return;
            var result=new RemovalApproval{Mode=methods.SelectedIndex switch{0=>RemovalMode.Native,1=>RemovalMode.OpenPlatform,
                2=>RemovalMode.Manual,_=>RemovalMode.Cancel}};
            if(result.Mode==RemovalMode.OpenPlatform){
                result.ClientId=app.Password;result.AppSecret=secret.Password;result.AccessToken=token.Password;
            }
            if(!answer.TrySetResult(result))result.Dispose();
        };
        Update();
        try{return await InlineAsync(root,()=>answer.Task,ct);}
        finally{Clear();}
    }

    internal static async Task<string[]> ProcessLockedAsync(ArchiveRemoval[] targets,long uid,CreatorDirectory directory,
        Action guard,Func<ArchiveRemoval,int,Task> remove,CancellationToken ct){
        if(!ExactLockedBatch(targets,uid,directory))throw new InvalidDataException("锁定稿身份或状态发生变化，未执行。");
        return await ProcessSelectedAsync(targets,uid,directory,guard,remove,ct);
    }

    internal static async Task<string[]> ProcessSelectedAsync(ArchiveRemoval[] targets,long uid,CreatorDirectory directory,
        Action guard,Func<ArchiveRemoval,int,Task> remove,CancellationToken ct){
        if(!ArchiveRemoval.MatchesBatch(targets,uid,directory)||directory.Seasons.Any(g=>!g.Complete||g.Count!=g.Members.Length))
            throw new InvalidDataException("账号、稿件或合集目录未核实。");
        var notes=Enumerable.Repeat("未轮到：已停止后续操作。",targets.Length).ToArray();
        var selected=targets.ToArray();
        for(int i=0;i<selected.Length;i++){
            bool started=false;
            try{
                ct.ThrowIfCancellationRequested();guard();
                if(!selected.SequenceEqual(targets)||!ArchiveRemoval.MatchesBatch(selected,uid,directory))
                    throw new InvalidDataException("选择或原目录发生变化。");
                started=true;
                await remove(selected[i],i);
                notes[i]="已发出删除操作，等待目录回读。";
            }catch(Exception ex)when(ex is not OutOfMemoryException){
                notes[i]=(started?"结果未明：":"未提交：")+
                    (ex is InvalidDataException?ex.Message:ex is OperationCanceledException?"已停止。":"本条未完成，不会重发。");
                break;
            }
        }
        return notes;
    }

    async Task ExecuteLockedAsync(RemovalApproval approval,ArchiveRemoval[] targets,NativeCreator active,
        NativeIdentity user,CreatorDirectory data,CancellationToken ct){
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(closed||client!=active||client.Account!=user||client.Directory!=data||slot!=null||
                CreatorProfile.Paused||running?.Token!=ct||DateTimeOffset.UtcNow-data.Captured>TimeSpan.FromMinutes(40))
                throw new InvalidDataException("账号、授权、任务或目录已变化，后续操作已停止。");
        }
        Guard();
        if(!ArchiveRemoval.MatchesBatch(targets,user.Uid,data)||data.Seasons.Any(g=>!g.Complete||g.Members.Length!=g.Count)){
            ShowData();status.Text="锁定状态或合集归属已变化，请重新选稿。";return;
        }
        var notes=Enumerable.Repeat("本批尚未核实，请按编号核对。",targets.Length).ToArray();
        bool submitting=true;
        try{
            if(approval.Mode==RemovalMode.OpenPlatform){
                var progress=new Progress<string>(s=>{if(submitting&&!closed&&!ct.IsCancellationRequested)status.Text=s;});
                notes=await CreatorOpenClient.DeleteSelectedAsync(approval.ClientId,approval.AppSecret,approval.AccessToken,
                    targets,user.Uid,data,Guard,progress,ct);
            }else if(approval.Mode is RemovalMode.Native or RemovalMode.Manual){
                async Task Remove(ArchiveRemoval target,int index){
                    Guard();
                    if(approval.Mode==RemovalMode.Manual&&await ReviewInlineAsync($"删除前确认 · 第 {index+1}/{targets.Length} 条",
                        $"{target.Row.Title}\n{target.Row.Bvid} · av{target.Row.Aid}\n{target.Row.Label} · {target.Row.Membership}\n确认后不可恢复。","确认删除这一条",true,ct)!=0)
                        throw new InvalidDataException("已取消，本条未提交。");
                    Guard();
                    status.Text=$"正在核对当前账号 · {index+1}/{targets.Length} · {target.Row.Bvid}";
                    await active.DeleteOwnAsync(target,data,Guard,ct);
                }
                notes=await ProcessSelectedAsync(targets,user.Uid,data,Guard,Remove,ct);
            }else throw new InvalidDataException("没有收到本批删除授权。");
        }finally{
            approval.Dispose();submitting=false;
            if(!closed&&!ct.IsCancellationRequested&&client==active&&client.Account==user&&!CreatorProfile.Paused){
                var since=DateTimeOffset.UtcNow;
                status.Text="正在回读账号与合集，核对删除结果…";
                try{await RefreshDirectory(ct,false);}
                finally{
                    if(!closed&&!ct.IsCancellationRequested&&client==active&&client.Account==user){
                        var outcomes=targets.Select((target,i)=>RemovalReadback(target,user.Uid,client.Directory,since,
                            !notes[i].StartsWith("未轮到",StringComparison.Ordinal))).ToArray();
                        var summary=$"回读成功 {outcomes.Count(t=>t.State=="回读成功")} · 未删 {outcomes.Count(t=>t.State=="未删")} · 未核实 {outcomes.Count(t=>t.State=="未核实")}";
                        status.Text=summary;
                        var lines=targets.Select((t,i)=>$"{i+1}. 【{outcomes[i].State}】{t.Row.Title} · {t.Row.Bvid}\n{notes[i]} {outcomes[i].Detail}");
                        await ReviewInlineAsync("稿件批量处理结果",summary+"\n\n"+string.Join("\n\n",lines),null,false,ct);
                    }
                }
            }
        }
    }
}
