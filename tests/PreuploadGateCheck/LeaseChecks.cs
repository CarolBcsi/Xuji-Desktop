using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static class LeaseChecks {
    internal static void Run(string root,Action<bool,string> check,CancellationToken ct){
        string file=Path.Combine(root,"ownership.db");
        using var db=new Store(file);
        using var sql=new SqliteConnection("Data Source="+file);
        sql.Open();
        const long uid=971;
        const string show="星港",key="90312";
        db.UpsertLibraryShow(key,show,show,[],"72");
        db.SaveBangumiCalendar([new(100,show,show,3,2026)]);
        db.BindBangumi(key,100);
        foreach(string flag in new[]{"tracking","download","upload"})db.SetPermission(key,flag,true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var grant=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
        using var session=new NativeCreator();
        var who=new NativeIdentity(uid,"隔离账号");
        typeof(NativeCreator).GetProperty("Account")!.SetValue(session,who);
        int Mark(bool primary=true)=>db.MarkInterruptedTransfers(session,who,grant,()=>primary,ct);
        NativePost Claim(int ep,NativeTransferLease? lease=null){
            var row=new NativePost(uid,72,ep,$"第{ep}话『星港』【简中字幕】",ep.ToString("X64"),0,"","传输中",
                DateTimeOffset.UtcNow.AddMinutes(-10));
            db.ClaimPost(row,lease:lease);
            return row;
        }
        void Change(string command,int count=1){
            using var q=sql.CreateCommand();
            q.CommandText=command;
            if(q.ExecuteNonQuery()!=count)throw new Exception("模拟回执数量不符 "+command);
        }
        void PreviousSession()=>Change($"UPDATE native_transfer_owner SET session='{Guid.NewGuid():N}' WHERE ep=2");
        var unknown=Claim(1);
        NativePost old,pending;
        using(var a=NativeTransferLease.Begin(file,uid))
        using(var b=NativeTransferLease.Begin(file,uid)){
            old=Claim(2,a);
            var submitted=Claim(3,b);
            pending=db.AdvancePost(submitted,"提交待核");
            Change("DELETE FROM native_transfer_owner WHERE ep=3",0);
            check(NativeTransferLease.Exclusive(file,uid)==null&&Mark()==0,
                "两路可同时持有读锁，独占恢复失败，最终提交前已使恢复凭据作废");
        }
        check(Mark()==0,"同一进程退出领取仍不能伪装成上次冷启动");
        PreviousSession();
        using(var live=NativeTransferLease.Begin(file,uid+1))
            check(Mark()==0,"同库另一路尚在传输，旧凭据也不处理");
        check(Mark(false)==0&&db.MarkInterruptedTransfers(session,new NativeIdentity(uid+1,"其他"),grant,()=>true,ct)==0,
            "非唯一主桌面或登录身份变化时不恢复");
        Change($"UPDATE native_transfer_owner SET build='{Guid.NewGuid():N}' WHERE ep=2");
        check(Mark()==0,"另一版本遗留的传输保持原状");
        Change($"UPDATE native_transfer_owner SET build='{NativeTransferLease.Build:N}' WHERE ep=2");
        Change("UPDATE native_posts SET title='身份变化' WHERE ep=2");
        check(Mark()==0,"原占位题名变化不能继承旧凭证");
        Change($"UPDATE native_posts SET title='{old.Title}' WHERE ep=2");
        db.SetPermission(key,"upload",false);
        check(Mark()==0&&db.NativePosts(uid).Contains(old),"撤销授权后没有恢复权限");
        db.SetPermission(key,"upload",true);
        grant.Cancel();
        grant=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
        var stale=DateTimeOffset.UtcNow.AddMinutes(-1);
        check(Mark()==1&&Mark()==0&&db.NativePosts(uid).Contains(unknown)&&db.NativePosts(uid).Contains(pending)&&
            db.NativePosts(uid).Contains(old with{Stage="未提交，待复核",Updated=db.NativePosts(uid).Single(p=>p.Episode==2).Updated}),
            "只标记同版本上个进程的精确首发一次，旧版无证据与提交待核不动");
        typeof(NativeCreator).GetProperty("MemberChecks",System.Reflection.BindingFlags.Instance|
            System.Reflection.BindingFlags.NonPublic)!.SetValue(session,(1,0));
        var directory=new CreatorDirectory(stale,
            [new(11,"BV0000000011","第11话『星港』【简中字幕】",0,"")],[new(72,show,0,1,[11],true)],1);
        int Recover(CreatorDirectory snapshot){
            typeof(NativeCreator).GetProperty("Directory")!.SetValue(session,snapshot);
            return db.RecoverUnsubmitted(session,uid,snapshot,grant);
        }
        check(Recover(directory)==0&&Recover(directory with{Captured=DateTimeOffset.UtcNow,
            Videos=[..directory.Videos,new(22,"BV0000000022",old.Title,-30,"审核中")]})==0,
            "旧目录或同集已在审均不得释放");
        check(Recover(directory with{Captured=DateTimeOffset.UtcNow})==1&&db.NativePosts(uid).Length==2&&
            db.NativePosts(uid).Contains(unknown)&&db.NativePosts(uid).Contains(pending),
            "独立完整目录复核后仅原有未提交路径可释放，不触及未证实回执");
        grant.Cancel();
    }
}
