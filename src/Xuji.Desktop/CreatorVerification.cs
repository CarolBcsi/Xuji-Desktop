using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed partial class CreatorProfile {
    static string WaitName=>Path.Combine(Folder,"creator.retry");
    // The file contains only a UTC deadline and a bounded retry count. It
    // confers no permission, even when a saved login is restored later.
    internal VerificationWindow ReadVerification(){
        Acquire();
        MediaEngine.RejectLinks(WaitName);
        if(!File.Exists(WaitName))return default;
        using var input=new BinaryReader(File.OpenRead(WaitName));
        if(input.BaseStream.Length!=12)throw new InvalidDataException("复查时间记录不完整，请检查本机资料。");
        var ticks=input.ReadInt64();
        int attempts=input.ReadInt32();
        if(ticks<0||ticks>DateTimeOffset.MaxValue.Ticks||attempts is <1 or >4)
            throw new InvalidDataException("复查时间记录异常，请检查本机资料。");
        return new(new DateTimeOffset(ticks,TimeSpan.Zero),attempts);
    }
    internal void SaveVerification(VerificationWindow value){
        Acquire();
        MediaEngine.RejectLinks(WaitName);
        if(value==default){File.Delete(WaitName);return;}
        string temp=WaitName+"."+Guid.NewGuid().ToString("N");
        using(var output=new BinaryWriter(File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))){
            output.Write(value.Until.UtcTicks);
            output.Write(value.Attempts);
        }
        File.Move(temp,WaitName,true);
    }
}

public sealed partial class CreatorWorkspace {
    VerificationWindow verification;
    VerificationWindow previousVerification;
    bool VerificationPending=>verification.Until>DateTimeOffset.UtcNow;
    string VerificationLabel=>$"账号接口需要验证或限流 · {verification.Until.ToLocalTime():MM-dd HH:mm:ss} 自动复核。若平台要求本人操作，请在官方页面完成验证。";
    void PersistVerification(VerificationWindow value){
        verification=value;
        try{profile.SaveVerification(value);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){
            rememberNote.Text="未能保存复查时间，本次仍按原定时间核验。";
        }
    }
    void CheckSavedWait(NativeCreator active){
        var saved=profile.ReadVerification();
        if(saved.Until>verification.Until)verification=saved;
        if(verification!=default)active.WaitForVerification(verification.Until,0);
        if(!VerificationPending)return;
        throw NativeCreator.Verification(0,verification.Until);
    }
    void KeepVerificationWait(){
        if(slot is not {Continuous:true}||!VerificationPending)return;
        autoState="waiting";
        fullReadRequired=true;
        if(retryDirectoryAt==null||retryDirectoryAt<verification.Until)retryDirectoryAt=verification.Until;
        status.Text=automaticHint.Text=flowHint.Text=VerificationLabel;
        ScheduleDirectoryRetry(NextReadAt??verification.Until);
    }
    bool WaitForPlatform(Exception error,CreatorFlowIssue? source=null){
        if(!NativeCreator.VerificationRequired(error)||closed||CreatorProfile.Paused||
           client is not {} active||NativeCreator.NeedsLogin(error))return false;
        var now=DateTimeOffset.UtcNow;
        // A successful directory sync alone doesn't prove that the original
        // endpoint is available. Retain its backoff for an hour.
        var deadline=NativeCreator.VerificationDeadline(error);
        // A local request rejected by the existing wait is not a second
        // server incident. Keep the route and stage of the first response.
        if(VerificationPending&&deadline==verification.Until){
            KeepVerificationWait();
            return true;
        }
        var next=(verification==default?previousVerification:verification).Extend(now,deadline);
        active.WaitForVerification(next.Until,NativeCreator.ResponseCode(error)??0);
        if(next!=verification)PersistVerification(next);
        previousVerification=next;
        RecordIssue(error,true,source);
        if(slot is {Continuous:true}){
            // Keep the preparation generation and original grant alive. A
            // parallel callback must never release the foreground claim.
            KeepVerificationWait();
        }else{
            if(slot!=null)Disarm("held","单次操作已结束，等待核对回执。");
            if(CurrentUid!=0||CreatorProfile.Exists&&remember.IsChecked==true){
                reconnectUid=CurrentUid;
                reconnectAt=next.Until;
                reconnect.Stop();
                reconnect.Interval=next.WakeIn(now);
                reconnect.Start();
            }
            status.Text=automaticHint.Text=flowHint.Text=VerificationLabel;
        }
        return true;
    }
}
