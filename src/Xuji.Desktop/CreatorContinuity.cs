using System.IO;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly CreatorProfile profile=new();
    readonly CheckBox remember=new(){Name="RememberHere",Content="在本机记住登录",Margin=new Thickness(6,10,10,5),
        ToolTip="仅保留本软件经你扫码确认的有效登录。仅在本人使用的 Windows 账户启用；共用电脑请勿勾选。"};
    readonly Button forget=Button("清除本机登录");
    readonly TextBlock rememberNote=Note("");
    bool attemptedResume;
    readonly System.Windows.Threading.DispatcherTimer reconnect=new();
    DateTimeOffset? reconnectAt;
    long reconnectUid;
    int reconnectFailures;
    void ClearReconnect(bool reset=true){
        reconnect.Stop();
        reconnectAt=null;reconnectUid=0;
        if(reset)reconnectFailures=0;
    }
    // This path has no posting grant. It is separate from the running flow's
    // directory recovery and cannot replay a follow-up, upload or account edit.
    bool ScheduleReconnect(Func<CancellationToken,Task> job,Exception failure,CancellationToken token){
        if(closed||token.IsCancellationRequested||slot!=null||waitingForFlow||controlling||
            job!=Restore&&job!=Refresh&&job!=ReadOnlySync||
            step.Stage is not ("核验已保存的登录" or "同步账号稿件和合集" or "读取投稿分区")||
            CreatorProfile.Paused||NativeCreator.NeedsLogin(failure)||NativeCreator.RequiresPause(failure)||
            !(CreatorReadRecovery.Temporary(failure)||NativeCreator.LocalProxyRefused(failure)||
              step.Stage=="同步账号稿件和合集"&&CreatorReadRecovery.TemporaryCollection(failure)))return false;
        if(CurrentUid==0&&(job!=Restore||!CreatorProfile.Exists||remember.IsChecked!=true))return false;
        var delay=++reconnectFailures==1?TimeSpan.FromSeconds(30):CreatorReadRecovery.Delay(reconnectFailures-1);
        reconnectUid=CurrentUid;
        reconnectAt=DateTimeOffset.UtcNow+delay;
        reconnect.Interval=delay;
        reconnect.Start();
        RecordIssue(failure,true);
        var action=reconnectUid==0?"核验本机登录":"核对目录";
        var next=startRequested?"复查后继续核对启动条件":resumeOnStartup&&!resumeRevoked&&CreatorProfile.HasInterruptedFlow?
            "完成后核验一次性接续许可":"不会投稿";
        status.Text=$"{step.Stage} · {step.Explain(failure)}。{reconnectAt.Value.ToLocalTime():HH:mm:ss} 自动{action}，{next}。";
        if(CurrentUid>0)summary.Text="等待重新同步，保留回执和本地任务。";
        return true;
    }
    Task ReadOnlySync(CancellationToken ct)=>RefreshAccount(ct,false,false,false,readOnlyLogin:true);
    async Task ReconnectReadOnly(){
        if(reconnectAt==null)return;
        if(VerificationPending){
            reconnect.Interval=verification.WakeIn(DateTimeOffset.UtcNow);
            return;
        }
        bool stillHere=!closed&&!waitingForFlow&&!controlling&&slot==null&&running==null&&
            !CreatorProfile.Paused&&CurrentUid==reconnectUid;
        var login=reconnectUid==0;
        ClearReconnect(false);
        if(!stillHere||login&&(!CreatorProfile.Exists||remember.IsChecked!=true))return;
        if(login)await Run(Restore);else await Run(ReadOnlySync);
    }
    void ConfigureContinuity(){
        reconnect.Tick+=async(_,_)=>await ReconnectReadOnly();
        bool saved=CreatorProfile.Exists;
        remember.IsChecked=true;
        sign.Content=saved?"核验已有登录":"扫码登录";
        rememberNote.Text=saved?"已保存本机登录，核对账号后才可使用。":"默认由 Windows 加密保存登录，重开或升级后自动核验。取消勾选仅本次有效。";
        if(CreatorProfile.Paused)status.Text="上次平台要求验证或限流，已暂停自动连接。问题解决后再手动核验。";
        remember.Click+=(_,_)=>{
            if(remember.IsChecked==true){
                if(client?.Account!=null)SaveCurrent();
                else rememberNote.Text="扫码并核实账号后保存，仅当前 Windows 用户可用。";
            }else{
                ForgetSaved();
                if(client?.Account==null)profile.Dispose();
            }
            Controls();
        };
        forget.Click+=(_,_)=>Logout("已断开当前连接。");
        Loaded+=async(_,_)=>await ResumeIfAvailable();
    }
    internal Task ResumeIfAvailable(){
        if(attemptedResume||closed||running!=null||client!=null||!CreatorProfile.Exists||CreatorProfile.Paused)return Task.CompletedTask;
        attemptedResume=true;
        resumeOnStartup=Application.Current is App {LocalStart:false}&&flowOwner!=null&&CreatorProfile.HasInterruptedFlow;
        return Run(Restore);
    }
    void AcquireProfile(){
        try{profile.Acquire();}
        catch{throw new InvalidDataException("登录区已被另一工作台使用或不可访问。请回到已打开的工作台，不要重复扫码。");}
    }
    void SaveCurrent(){
        try{
            if(client==null||!client.Remember(profile)){
                remember.IsChecked=false;
                rememberNote.Text="平台未提供完整的可持续登录，本次仅在软件打开时有效。";return;
            }
            rememberNote.Text="本机已加密记住登录 · 有效期以平台为准，最长 30 天。";
        }catch{
            remember.IsChecked=CreatorProfile.Exists;
            rememberNote.Text="未能保存本机登录，当前连接仍可使用。";
        }
    }
    void ForgetSaved(){
        ClearReconnect();
        try{
            if(CreatorProfile.Exists)profile.Forget();
            remember.IsChecked=false;sign.Content="扫码登录";
            rememberNote.Text=client?.Account==null?"本机未保存登录。":"已清除本机记录，当前连接仅本次有效。";
        }catch{
            remember.IsChecked=CreatorProfile.Exists;
            sign.Content=CreatorProfile.Exists?"核验已有登录":"扫码登录";
            rememberNote.Text="本机登录记录未确认清除，请检查其他工作台或文件权限后重试。";
        }
    }
    async Task Restore(CancellationToken ct){
        attemptedResume=true;
        AcquireProfile();
        step=new("核验已保存的登录");
        status.Text="正在核对已保存的登录，不请求新二维码…";
        loginHint.Visibility=Visibility.Collapsed;
        var active=client=new NativeCreator();
        CheckSavedWait(active);
        NativeIdentity identity;
        try{identity=await active.RestoreRemembered(profile,ct);}
        catch(Exception ex)when(ex is System.Security.Cryptography.CryptographicException or FileNotFoundException
            or System.Net.CookieException){
            throw new InvalidDataException("未能打开本机加密登录。请检查 Windows 账户，或清除本机登录后再扫码。");
        }
        ct.ThrowIfCancellationRequested();
        if(closed||active!=client)return;
        account.Text=identity.Name;IdentityChanged?.Invoke(identity);
        remember.IsChecked=true;
        rememberNote.Text="已核验本机登录 · 未重新扫码。退出账号会清除本机记录。";
        // Restoring a profile is read-only and never carries over a publish approval.
        rights.SelectedIndex=0;restoredLogin=true;acceptedThisSession.Clear();standaloneAccepted.Clear();standaloneOnly=false;
        follow.Content="本次新投稿受理后自动回查、入集并按集号排序";
        await ReadOnlySync(ct);
    }
}
