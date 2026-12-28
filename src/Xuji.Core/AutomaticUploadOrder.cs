namespace Xuji.Core;

public sealed partial class Store {
    // Reset only persisted order overrides. Never re-enable a parked row or
    // clear a receipt, transfer, split authorization, or an account preference.
    internal (ManualUploadQueueEntry[] Remaining,HashSet<(string Collection,int Episode)> Protected)
        RestoreAutomaticUploadOrder(long uid,IReadOnlyList<ManualUploadQueueEntry> expected,
            IReadOnlyList<CreatorQueueItem> displayed,NativeAutoSlot? scope,CreatorDirectory? directory,
            CreatorQueueItem? claimed,NativeReview? editing){
        if(uid<=0)throw new ArgumentException("请先同步当前账号。");
        return Atomic(()=>{
            var rows=ManualUploadQueue(uid);
            if(!rows.SequenceEqual(expected))
                throw new InvalidOperationException("上传顺序已变化，请重新读取队列。");
            var pinned=new HashSet<(string Collection,int Episode)>();
            if(claimed!=null)pinned.Add((claimed.Collection,claimed.Episode));
            if(editing?.Uid==uid)pinned.Add((editing.Collection.ToString(),editing.Episode));
            foreach(var row in rows)
                if(scope?.IsClaiming(long.Parse(row.Collection),row.Episode)==true)
                    pinned.Add((row.Collection,row.Episode));
            var revisions=displayed.Where(x=>x.Revision is {CanSubmitRevision:true}&&x.HistoricalCandidate==null)
                .Select(x=>(x.Collection,x.Episode)).ToHashSet();
            foreach(var post in NativePosts(uid)){
                var key=(post.Collection.ToString(),post.Episode);
                // A previous receipt may belong to an executable, unsent
                // revision. RequireQueueEdits will verify that exact revision.
                if(post.Aid<=0||post.Stage is not ("已受理" or "已公开入集并核序" or "入集待核" or "等待排序" or "排序待核")||
                   !revisions.Contains(key))pinned.Add(key);
            }
            void Protect(string table,string condition){
                if(!MigrationTable(table))return;
                using var query=Cmd($"SELECT season,ep FROM {table} WHERE uid=$0 AND {condition}",uid);
                using var reader=query.ExecuteReader();
                while(reader.Read())pinned.Add((reader.GetInt64(0).ToString(),reader.GetInt32(1)));
            }
            Protect("native_historical_edit","confirmed=0");
            Protect("native_historical_repost","confirmed=0");
            Protect("native_public_series_edit","confirmed=0");
            Protect("native_edit_attempts","outcome='registered'");
            Protect("native_transfer_owner","1");
            var reset=rows.Where(r=>!r.Removed&&!pinned.Contains((r.Collection,r.Episode))).ToArray();
            if(reset.Length>0){
                RequireQueueEdits(uid,reset.Select(r=>(r.Collection,r.Episode)),displayed,scope,directory);
                foreach(var row in reset){
                    if(scope?.IsClaiming(long.Parse(row.Collection),row.Episode)==true)
                        throw new InvalidOperationException("已有任务领取，请重新读取上传顺序。");
                    Exec("DELETE FROM manual_upload_queue WHERE uid=$0 AND collection=$1 AND episode=$2 AND removed=0 AND position=$3",
                        uid,row.Collection,row.Episode,row.Position);
                }
                Event("MANUAL_UPLOAD_QUEUE_RESET",$"账号 {uid} · 已清除 {reset.Length} 项手动排序，保留已移出、在传和待核项目");
            }
            return (ManualUploadQueue(uid),pinned);
        });
    }
}
