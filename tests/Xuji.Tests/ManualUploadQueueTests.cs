using Xuji.Core;

internal static class ManualUploadQueueTests {
    internal static void Run(string root){
        var path=Path.Combine(root,"manual-upload-queue.db");
        using(var db=new Store(path)){
            db.SetManualUploadQueueItem(71,"701",2,false,0);
            db.SetManualUploadQueueItem(71,"701",1,false,1);
            db.SetManualUploadQueueItem(71,"701",3,true,2);
            db.ReorderManualUploadQueue(71,[("701",1),("701",2)]);
            var rows=db.ManualUploadQueue(71);
            if(rows.Length!=3||rows[0]!=(new ManualUploadQueueEntry("701",1,false,0))||
               rows[1]!=(new ManualUploadQueueEntry("701",2,false,1))||!rows.Single(x=>x.Episode==3).Removed)
                throw new Exception("调整队列顺序不能覆盖已移出项目或混淆集位");
            db.SetManualUploadQueueItem(71,"701",3,false,2);
            db.SetManualUploadQueueItem(71,"701",1,true,3);
        }
        using(var reopened=new Store(path)){
            var user71=reopened.ManualUploadQueue(71);var user72=reopened.ManualUploadQueue(72);
            if(user71.Length!=3||user71.Single(x=>x.Episode==1) is not {Removed:true,Position:3}||
               user71.Single(x=>x.Episode==3) is not {Removed:false,Position:2}||user72.Length!=0)
                throw new Exception("重启后名单恢复、帐号隔离或移出状态错误");
            reopened.StartDrill();
            reopened.ReorderManualUploadQueue(71,[("701",3),("701",2)]);
            var live=reopened.ManualUploadQueue(71);
            if(!live.Where(x=>!x.Removed).Select(x=>(x.Collection,x.Episode)).SequenceEqual([("701",3),("701",2)]))
                throw new Exception("流程运行期间不能保存未开始项目的新顺序");
            reopened.SetManualUploadQueueItem(71,"701",2,true,0);
            if(!reopened.ManualUploadQueue(71).Single(x=>x.Episode==2).Removed)
                throw new Exception("流程运行期间不能移出未开始项目");
            Console.WriteLine("PASS 上传队列调序、移出、恢复状态、帐号隔离和重启持久化");
        }
    }
}
