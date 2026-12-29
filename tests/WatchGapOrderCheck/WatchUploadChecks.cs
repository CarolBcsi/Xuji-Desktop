using Xuji.Core;

internal static class WatchUploadChecks {
    internal static async Task Run(string path,ShowRow target,ShowRow first,Action reset,
        Action<string,object[]> sql,Func<string?,string,int,Task> tick,Action<bool,string> check){
        if(RuntimePaths.TestDirectory==null||Path.GetFullPath(path)!=RuntimePaths.Database)
            throw new InvalidOperationException("只允许隔离的下载测试目录。");
        const long uid=7771;
        using var db=new Store(path);
        var session=new object();
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[],[new(72,target.Site,0,0,[],true)],1);
        void Set(int episode,bool clear=false)=>db.ChangeUploadPriority(uid,db.UploadPriorities(uid),
            "72",episode,clear,null,directory);
        void Ordinary(){
            reset();
            sql("INSERT INTO watch_gap_turn VALUES(0,1)",[]);
        }
        try{
            Ordinary();
            Set(0);
            await tick(first.Id,"没有当前账号目录，不能借本地整部优先改变普通下载顺序",12);
            Ordinary();
            db.IndexPublished(session,uid+1,directory);
            await tick(first.Id,"不同账号同号合集不借用整部优先",12);
            Ordinary();
            db.IndexPublished(session,uid,directory with{Captured=DateTimeOffset.UtcNow.AddMinutes(-45)});
            await tick(first.Id,"过期目录不提供提前下载依据",12);
            Ordinary();
            db.IndexPublished(session,uid,directory with{Seasons=[new(72,"同名另一部",0,0,[],true)]});
            await tick(first.Id,"合集编号相同但标题不符，保留普通轮次",12);
            Ordinary();
            db.IndexPublished(session,uid,directory);
            db.ChangeUploadPriority(uid,db.UploadPriorities(uid),"72",0,false,null,directory,readyOnly:true);
            await tick(first.Id,"仅优先可投稿件不抢下载顺序",12);
            Ordinary();
            db.ChangeUploadPriority(uid,db.UploadPriorities(uid),"72",0,false,null,directory,readyOnly:false);
            await tick(target.Id,"整部投稿优先提前下载同番尚未收到的第 7 集",7);
            await tick(target.Id,"第 7 集在冷却，整部继续提前检查第 3 集",3);
            await tick(first.Id,"整部暂无候选时普通游标没丢，立即接回原队列",12);
            Ordinary();
            db.SetScopePaused("upload","",true);
            try{
                var owner=db.Shows().Single(s=>s.Id==target.Id);
                int subject=db.BangumiFor(target.Id)!.Value;
                check(!NativeAutoSlot.Preview(db,uid).Any()&&db.WatchPreparationOwner(owner,subject,uid)&&
                    db.WatchPreparationOwner(owner,subject)&&!db.WatchPreparationOwner(owner,subject+1,uid)&&
                    !db.WatchPreparationOwner(owner with{Season="73"},subject,uid),
                    "仅暂停新投稿，原片补源和本地成片核对保留相同账号与合集，错绑定仍拒绝");
                await tick(target.Id,"暂停新投稿时整部优先仍先检查第 7 集来源",7);
                await tick(target.Id,"暂停新投稿时优先缺源仍按本集冷却推进第 3 集",3);
                await tick(first.Id,"整部暂时无来源后原普通下载轮次继续",12);
                Ordinary();
                db.SetScopePaused("show",target.Id,true);
                try{
                    check(!db.WatchPreparationOwner(owner,subject,uid)&&!db.WatchPreparationOwner(owner,subject),
                        "单番暂缓不受暂停投稿例外影响");
                    await tick(first.Id,"单番暂缓时不抢优先下载轮次",12);
                }finally{db.SetScopePaused("show",target.Id,false);}
                Ordinary();
                db.SetScopePaused("preparation","",true);
                try{
                    check(!db.WatchPreparationOwner(owner,subject,uid)&&!db.WatchPreparationOwner(owner,subject),
                        "准备队列暂停时不能补原片或借用旧成片");
                    await tick(null,"准备队列暂停时不发起下载",12);
                }finally{db.SetScopePaused("preparation","",false);}
                check(db.ManualUploadPaused()&&!NativeAutoSlot.Preview(db,uid).Any()&&db.UploadPriorities(uid).Contains("72",0),
                    "准备操作没有解除投稿暂停或消费整部优先授权");
            }finally{db.SetScopePaused("upload","",false);}
            Ordinary();
            db.SetManualUploadQueueItem(uid,"72",7,true,0);
            await tick(target.Id,"人工移出的第 7 集不随整部优先加速",3);
            db.SetManualUploadQueueItem(uid,"72",7,false,0);
            Ordinary();
            sql("INSERT INTO watch_retry VALUES($0,1,12,$1); INSERT INTO watch_download_turn VALUES(1,1)",
                [first.Id,DateTimeOffset.UtcNow.AddMinutes(-2).UtcTicks]);
            await tick(first.Id,"整部优先不吞掉已有到期重试轮",12);
            Ordinary();
            db.SetPermission(target.Id,"upload",false);
            await tick(first.Id,"投稿关闭后不使用已存优先，不改变正常下载权限",12);
            db.SetPermission(target.Id,"upload",true);
            Ordinary();
            Set(3);
            db.SetScopePaused("upload","",true);
            try{
                await tick(target.Id,"只暂停投稿也保留显式单集优先，高于后面的整部且不抢同集其他路线",3);
            }finally{db.SetScopePaused("upload","",false);}
            Set(0,true);
            await tick(first.Id,"只保留单集优先，单集冷却不提前同番第 7 集",12);
            Ordinary();
            Set(3,true);
            await tick(first.Id,"已撤销优先，按原顺序检查其他番",12);
            check(!db.UploadPriorities(uid).Any&&db.GetWatchPriority()==null,"排序过程不伪造下载或投稿优先记录");
        }finally{
            Store.ClearPublished(session);
            reset();
        }
    }
}
