using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void ReviewHandoffChecks(){
        var now=DateTimeOffset.UtcNow;
        var owner=new NativeIdentity(99,"offline");
        NativePost Receipt(int id,string stage="已受理")=>new(owner.Uid,72,id,TransferReviewApi.Label(id),"",
            id,TransferReviewApi.Bv(id),stage,now.AddMinutes(-20));
        NativeDirectoryPrefetch Batch(int relativeSeconds,params (int Aid,int State,bool Traffic)[] values){
            var started=now.AddSeconds(relativeSeconds);
            var directory=new CreatorDirectory(now.AddMinutes(-10),[],[],1);
            Dictionary<long,(NativeDetail Detail,long Collection,long Page)> entries=[];
            Dictionary<long,NativeArchiveReadback> traffic=[];
            foreach(var (id,state,limited) in values){
                var p=Receipt(id);
                var status=state switch{0=>"开放浏览",-2=>"退回仅自见",-4=>"已锁定",_=>"审核中"};
                entries[p.Aid]=(new(p.Aid,p.Bvid,p.Title,state,status,"",27,"",1,1500,null,null,null,1,null,null,""),72,0);
                if(limited)traffic[p.Aid]=new(owner.Uid,p.Aid,p.Bvid,p.Title,state,status,"",1,1500,1200,27,1,null,false);
            }
            return new(new object(),owner,directory,directory,directory,started,default,entries,new(),[],"",traffic);
        }
        var queue=new CreatorWorkspace.ReviewHandoff();
        var first=Batch(-9,(1,-2,false),(2,0,true));
        var other=Batch(-8,(3,-4,false),(4,0,true));
        var progress=Batch(-7,(5,-30,false));
        queue.Remember(99,first,default);
        queue.Remember(99,other,default);
        queue.Remember(99,progress,default);
        Check(queue.Latest(Receipt(3),default,now) is {PlatformState:-4}&&
            queue.Latest(Receipt(5),default,now) is {PlatformState:-30}&&
            queue.Latest(Receipt(3) with{Uid=88},default,now)==null&&
            queue.Latest(Receipt(3) with{Title="不同标题"},default,now)==null&&
            queue.Latest(Receipt(3),now,now)==null&&queue.Latest(Receipt(3),default,now.AddMinutes(6))==null,
            "传输中的定点回查按账号与稿件单列，过期、变更或目录更新后不沿用");
        NativePost[] due=[Receipt(1),Receipt(2,"已公开入集并核序"),Receipt(3),Receipt(4,"已公开入集并核序"),Receipt(5),Receipt(6,"等待排序")];
        Check(queue.Choose(due,true,false).Select(p=>p.Aid).SequenceEqual([6L,5]),
            "长传只延后已拿到终态或流量凭据的稿件，仍可查刚入集和在审稿件");
        Check(ReferenceEquals(queue.Take(),first),"后来的不同批次和单纯待审结果不覆盖首份可用回执");
        queue.Applied(99,first.CheckedAids);
        Check(queue.Choose(due,false,true).Select(p=>p.Aid).SequenceEqual([3L,4]),
            "快速交接只补读被挤出的待核稿件，已采纳项不用重读");
        Check(queue.Choose(due.Select(p=>p with{Uid=88}),false,true).Length==0,
            "交接任务按账号区分，不沿用他人同号稿件");
        var mixed=queue.Choose([..Enumerable.Range(10,12).Select(i=>Receipt(i)),..due],true,false);
        Check(mixed.Length==4&&mixed[0].Aid==6&&mixed.Any(p=>p.Aid==3)&&mixed.Any(p=>p.Aid==10)&&
            mixed.Any(p=>p.Stage=="已公开入集并核序")&&mixed.Select(p=>p.Aid).Distinct().Count()==4,
            "普通队列再长也为入集核序、交接和流量核查留出本轮机会");
        queue.Applied(99,other.CheckedAids);
        Check(queue.Latest(Receipt(3),default,now)==null&&!queue.Waiting,"已采纳的交接项不再占名额");
        queue.Remember(99,first,default);
        var missing=Batch(-6,(1,-2,false),(2,0,false),(5,-30,false));
        queue.Remember(99,missing,default);
        Check(ReferenceEquals(queue.Take(),first),"相同 AID 缺少流量双证据不能覆盖原结果");
        queue.Remember(99,first,default);
        var superset=Batch(-5,(1,-2,false),(2,0,true),(3,-4,false));
        queue.Remember(99,superset,default);
        Check(ReferenceEquals(queue.Take(),superset),"覆盖全部原目标和双证据时采用同一份更新的回读");
        queue.Clear();
        queue.Remember(99,first,default);
        queue.Remember(99,progress,first.Started);
        Check(ReferenceEquals(queue.Take(),progress)&&queue.Choose(due,false,true).Length==2,
            "入集写操作超过了前批时间，旧快照只作为重查提示，不再用于写入");
        queue.Clear();
        queue.Remember(99,Batch(-10,(6,0,false)),default);
        Check(queue.Choose([Receipt(6,"等待排序")],true,false).Length==1,
            "公开状态不能压住同集入集后的独立核序");
        queue.Clear();
        Check(queue.Take()==null&&!queue.Waiting&&queue.Choose(due,true,false).Length==4,
            "停机清空交接与临时延后，不遗留旧授权");
    }
}
