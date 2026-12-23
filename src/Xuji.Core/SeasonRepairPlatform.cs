using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // The platform owns the directory evidence and ordered members. A successful
    // remote write is NOT the checkpoint: restart must first reconcile the readback.
    void InitRepairPlatform()=>Exec("""
        CREATE TABLE IF NOT EXISTS dream_directory(
          account TEXT PRIMARY KEY, snapshot TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS dream_album(
          account TEXT PRIMARY KEY, collection TEXT NOT NULL, title TEXT NOT NULL,
          cover BLOB NOT NULL, members TEXT NOT NULL, step INTEGER NOT NULL);
        """);

    (string Id,int Count,bool Final) RepairRemoteStep(SeasonRepairTask row,SeasonRepairInput approved,
        SeasonRepairDecision plan,string proof,DateTimeOffset now,Action? afterCommit){
        var s=approved.Snapshot;
        var path=db.DataSource+".simulated-platform.db";
        var target=plan.Target;
        if(plan.Create){
            long id=8000001;
            do{target=(id++).ToString(System.Globalization.CultureInfo.InvariantCulture);}
            while(target==row.OldId||approved.Directory.Any(x=>x.Id==target));
        }
        if(row.Target!=""&&row.Target!=target)throw new InvalidDataException("已绑定的目标合集发生变化");
        var initial=s.Members;
        var missing=plan.PublicOrder.Except(initial).ToArray();
        var baseline=initial.Length;
        var committed=row.Target==""?0:row.Verified-baseline;
        if(committed<0||committed>missing.Length||row.Target==""&&row.Verified!=0)
            throw new InvalidDataException("回填进度不匹配");
        long[] Ordered(int step){
            var active=initial.Concat(missing.Take(step)).ToHashSet();
            return plan.PublicOrder.Where(active.Contains).ToArray();
        }
        var expectedCover=plan.Create?approved.Media!.Cover():[];
        void CheckDirectory(Store platform){
            using var c=platform.Cmd("SELECT snapshot FROM dream_directory WHERE account=$0",row.Account);
            if(c.ExecuteScalar() is not string text||JsonSerializer.Deserialize<SeasonRepairInput>(text) is not {} actual||
                SeasonProof(actual)!=proof)throw new InvalidOperationException("旧 ID、目录、公开状态或权限变化");
            // The independent snapshot was read now. The local approval still has a 40-minute expiry.
            RequireSeasonPlan(actual with{Snapshot=actual.Snapshot with{Captured=now}},now);
        }
        (int Step,long[] Members) Inspect(Store platform){
            using var c=platform.Cmd("SELECT collection,title,cover,members,step FROM dream_album WHERE account=$0",row.Account);
            using var r=c.ExecuteReader();
            if(!r.Read())return (-1,[]);
            var step=r.GetInt32(4);
            var members=JsonSerializer.Deserialize<long[]>(r.GetString(3));
            if(r.GetString(0)!=target||r.GetString(1)!=plan.Title||
               plan.Create&&!expectedCover.SequenceEqual((byte[])r[2])||step<0||step>missing.Length||
               members==null||!members.SequenceEqual(Ordered(step)))
                throw new InvalidDataException("目标合集、封面或已回填成员与计划不一致");
            return (step,members);
        }
        bool final=row.Target!=""&&committed==missing.Length;
        int wanted=final?committed:Math.Min(committed+1,missing.Length);
        bool changed;
        if(row.Target!=""&&!File.Exists(path))throw new InvalidDataException("模拟平台库丢失");
        using(var platform=new Store(path)){
            changed=platform.Atomic(()=>{
                platform.InitRepairPlatform();
                if(row.Target==""){
                    // Seed only the isolated fixture. Existing directory data is never overwritten.
                    using var seed=platform.Cmd("INSERT OR IGNORE INTO dream_directory VALUES($0,$1)",row.Account,JsonSerializer.Serialize(approved));
                    if(seed.ExecuteNonQuery()==1&&!plan.Create){
                        // Existing synthetic candidate, including its own pre-existing image.
                        // Membership writes below must never replace its title or cover.
                        var original=SeasonRepair.DreamFixture(now).Media!.Cover();
                        platform.Exec("INSERT INTO dream_album VALUES($0,$1,$2,$3,$4,0)",row.Account,
                            target,plan.Title,original,JsonSerializer.Serialize(initial));
                    }
                }
                CheckDirectory(platform);
                var current=Inspect(platform);
                if(current.Step==-1&&!plan.Create)throw new InvalidDataException("已匹配的存量合集不可见，禁止重建。");
                if(current.Step==wanted)return false; // Last commit succeeded; only its acknowledgement was lost.
                if(final||current.Step!=committed&&!(current.Step==-1&&row.Target==""))
                    throw new InvalidDataException("远端进度与本机检查点冲突");
                var order=Ordered(wanted);
                if(order.Length==0)throw new InvalidOperationException("不能创建空合集");
                if(current.Step==-1)
                    platform.Exec("INSERT INTO dream_album VALUES($0,$1,$2,$3,$4,$5)",row.Account,target,plan.Title,
                        expectedCover,JsonSerializer.Serialize(order),wanted);
                else
                    platform.Exec("UPDATE dream_album SET members=$0,step=$1 WHERE account=$2",
                        JsonSerializer.Serialize(order),wanted,row.Account);
                platform.Event("DREAM_ORDER_COMMIT",$"{row.Account} {target}: "+string.Join(",",order));
                return true;
            });
        }
        if(changed)afterCommit?.Invoke();
        using var reopened=new Store(path);
        return reopened.Atomic(()=>{
            CheckDirectory(reopened);
            var fresh=Inspect(reopened);
            if(fresh.Step!=wanted)throw new InvalidDataException("关闭重开后进度未确认");
            if(final){
                var before=s with{Collection=target};
                var after=before with{Captured=DateTimeOffset.UtcNow,MemberCount=fresh.Members.Length,Members=fresh.Members};
                if(!CollectionReview.Confirm(before,after,DateTimeOffset.UtcNow))
                    throw new InvalidDataException("终核未通过，不能结案");
            }
            return (target,fresh.Members.Length,final);
        });
    }
}
