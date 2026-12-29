using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void QueueTransferObservationChecks(NativeAutoSlot grant){
        var panel=new AutoQueuePanel();
        Set(panel,"uid",99L);
        Set(panel,"directory",new CreatorDirectory(DateTimeOffset.UtcNow.AddSeconds(-5),[],[],1));
        panel.Scope=grant;
        CreatorQueueItem Row(int i)=>new(i,"72","演练",i,$"第{i}话【演练】",$"{i}.mp4","done","pending",false,false,false,false,null,true);
        var one=Row(1);
        var two=Row(2);
        var pick=new CreatorPick(one,"测试顺序",3,[]){Choices=[one,two,Row(3)]};
        typeof(AutoQueuePanel).GetProperty("NativePlan",Flags)!.SetValue(panel,new NativeQueuePlan(null!,[],3,0,0,[]));
        void Show(params NativePost[] ledger){
            Set(panel,"workflowPosts",ledger);
            typeof(AutoQueuePanel).GetMethod("IndexReceipts",Flags)!.Invoke(panel,null);
            typeof(AutoQueuePanel).GetMethod("ShowFullPlan",Flags)!.Invoke(panel,[new CreatorQueueIndex(pick.Choices),pick]);
            typeof(AutoQueuePanel).GetMethod("ShowManualQueue",Flags)!.Invoke(panel,[pick]);
            typeof(AutoQueuePanel).GetProperty("Current",Flags)!.SetValue(panel,one);
        }
        Show();
        panel.SetClaimedItem(one);
        var primary=panel.BeginTransferObservation(99,one)??throw new Exception("缺少普通传输观察");
        var request=new SeriesPartRequest(99,72,Guid.NewGuid(),EpisodeSplit.DefaultSeries,two);
        EpisodePart[] parts=[new(1,"P1","a.mp4",new string('A',64),0,10),new(2,"P2","b.mp4",new string('B',64),10,10)];
        var series=new NativeSeriesTransfer(request,parts,()=>{});
        Set(grant,"parallelSeries",series);
        CreatorQueueWorkflowItem Item(int ep)=>CreatorCommandServer.SafeQueueSnapshot(panel.WorkflowSnapshot).Items.Single(i=>i.Episode==ep);
        CreatorQueueWorkflowSnapshot Snapshot()=>Read<CreatorQueueWorkflowSnapshot>(panel,"workflowSnapshot");
        var order=Read<DataGrid>(panel,"uploadRows");
        var remove=Read<Button>(panel,"removeFromQueue");
        static T Value<T>(object row,string name)=>(T)row.GetType().GetProperty(name)!.GetValue(row)!;
        object Plan(int ep)=>Read<DataGrid>(panel,"planRows").Items.Cast<object>().Single(row=>Value<int>(row,"Episode")==ep);
        try{
            var side=panel.BeginTransferObservation(99,two,series)??throw new Exception("缺少分 P 观察");
            Check(Item(1) is {Active:true,State:CreatorQueueWorkflowStates.Preparing,ExecutionSequence:null,ControlKey:null}&&
                  Item(2) is {Active:true,State:CreatorQueueWorkflowStates.Preparing,ExecutionSequence:null,ControlKey:null}&&
                  Item(3) is {Active:false,State:CreatorQueueWorkflowStates.Ready,ControlKey:not null}&&Snapshot().ExecutableCount==1,
                  "普通与并行分 P 领取即从可执行序号移除，保留其他候选");
            var previous=Snapshot();
            panel.ObserveTransferProgress(side,new("复用合并回执",60,100){ReusedBytes=60});
            Check(ReferenceEquals(previous,Snapshot()),"只有复用字节时不标成正在传输");
            panel.ObserveTransferProgress(primary,new("上传",8,100));
            panel.ObserveTransferProgress(side,new("上传",71,100){ReusedBytes=60});
            previous=Snapshot();
            panel.ObserveTransferProgress(primary,new("下一分片",16,100));
            panel.ObserveTransferProgress(side,new("下一分片",90,100){ReusedBytes=60});
            Check(ReferenceEquals(previous,Snapshot())&&Item(1).State==CreatorQueueWorkflowStates.Transmitting&&
                Item(2).State==CreatorQueueWorkflowStates.Transmitting,"首个新字节分别刷新，同阶段分片不重复发布整份快照");
            panel.MarkSeriesWaiting(side);
            panel.ObserveTransferProgress(side,new("迟到分片",100,100));
            panel.ObserveTransferProgress(primary,new("校验"){Submitting=true});
            Check(Item(2) is {UploadState:"waitingCommit",Active:true}&&Item(1) is {UploadState:"submitting",Active:true},
                "分 P 等待提交期间不倒退，普通稿提交独立展示");
            panel.EndTransferObservation(primary);
            panel.ReleaseClaimedItem(one);
            var second=panel.BeginTransferObservation(99,one);
            previous=Snapshot();
            panel.ObserveTransferProgress(primary,new("过期"){Submitting=true});
            panel.EndTransferObservation(primary);
            Check(ReferenceEquals(previous,Snapshot())&&Item(1).UploadState=="checking","同一集新一轮不接收旧进度或旧释放");
            panel.EndTransferObservation(second);
            panel.MarkSeriesSubmitting(side);
            Check(Item(2) is {UploadState:"submitting",Active:true,ControlKey:null},"分 P 已进入最终复核与提交");
            var accepted=new NativePost(99,72,2,two.Title,parts[0].Sha256,22,"BV0000000022","已受理",DateTimeOffset.UtcNow);
            Set(grant,"parallelSeries",null);
            panel.EndTransferObservation(side,accepted);
            previous=Snapshot();
            panel.ObserveTransferProgress(side,new("过期",100,100));
            Check(ReferenceEquals(previous,Snapshot())&&Item(2) is {HasReceipt:true,Active:false,ControlKey:null,ExecutionSequence:null}&&
                Item(1) is {Active:false,ControlKey:not null}&&Snapshot().ExecutableCount==2,
                "分 P 受理后即使尚未重排也不能短暂回到可上传状态"+
                $"（{Item(2).Stage}，回执={Item(2).HasReceipt}，活动={Item(2).Active}，序号={Item(2).ExecutionSequence}，可执行={Snapshot().ExecutableCount}）");
            string digest=new string('C',64);
            var manual=panel.BeginTransferObservation(99,one,digest:digest)??throw new Exception("缺少手动投稿观察");
            bool IsCurrent()=>(bool)typeof(AutoQueuePanel).GetMethod("IsCurrentTask",Flags)!.Invoke(panel,[one])!;
            Check(IsCurrent()&&Item(1) is {Active:true,ExecutionSequence:null,ControlKey:null},
                "手动普通稿未自动领取时仍须锁住当前集的操作");
            var pending=new NativePost(99,72,1,one.Title,digest,0,"","提交待核",manual.Started);
            Set(panel,"workflowPosts",new[]{accepted,pending with{Stage="传输中"}});
            panel.EndTransferObservation(manual,pending);
            Check(!IsCurrent()&&Item(1) is {HasReceipt:true,Active:false,Stage:"提交待核",ControlKey:null,ExecutionSequence:null}&&
                Item(2) is {HasReceipt:true,Active:false,ControlKey:null}&&Snapshot().ExecutableCount==1,
                "普通手点转提交待核的时间与领取相同，也不得在结束时恢复操作");
            Show(accepted);
            var success=panel.BeginTransferObservation(99,one,digest:digest)??throw new Exception("缺少普通稿成功回查");
            pending=pending with{Updated=success.Started};
            var done=pending with{Stage="已受理",Aid=11,Bvid="BV0000000011"};
            Set(panel,"workflowPosts",new[]{accepted,pending});
            panel.EndTransferObservation(success,done);
            Check(!IsCurrent()&&Item(1) is {HasReceipt:true,Active:false,Stage:"已受理",ControlKey:null,ExecutionSequence:null}&&
                Read<NativePost[]>(panel,"workflowPosts").Contains(done)&&Snapshot().ExecutableCount==1,
                "普通手点同时间戳待核推进到已受理，无须等到重排");
            Show(accepted);
            var protectedWork=panel.BeginTransferObservation(99,one,digest:digest)??throw new Exception("缺少普通稿保护回查");
            Set(panel,"workflowPosts",new[]{accepted,done});
            panel.EndTransferObservation(protectedWork,pending with{Updated=protectedWork.Started});
            Check(Read<NativePost[]>(panel,"workflowPosts").Contains(done)&&Item(1).Stage=="已受理",
                "即使回调时间更新也不能让已受理前稿退回提交待核");
            Show(accepted);
            var wrong=panel.BeginTransferObservation(99,one,digest:digest)??throw new Exception("缺少指纹保护回查");
            panel.EndTransferObservation(wrong,done with{Updated=wrong.Started,Sha256=parts[0].Sha256});
            Check(Item(1) is {HasReceipt:false,Active:false,ControlKey:not null}&&Snapshot().ExecutableCount==2,
                "同一集的其他文件回执不能冒充当前普通稿");
            order.SelectedIndex=0;
            Check(Value<int>(order.SelectedItem,"Episode")==1&&remove.IsEnabled,"准备投稿前可以移出选中的普通稿");
            var ranked=panel.BeginTransferObservation(99,one,digest:digest)??throw new Exception("缺少重排期间的传输");
            Check(!remove.IsEnabled,"手点开始后移出按钮立即禁用");
            Show(accepted,pending with{Stage="传输中",Updated=ranked.Started});
            panel.EndTransferObservation(ranked,done with{Updated=ranked.Started});
            Check(!IsCurrent()&&Item(1) is {HasReceipt:true,Active:false,Stage:"已受理",ControlKey:null,ExecutionSequence:null}&&
                Snapshot().ExecutableCount==1,"重排读取过传输中占位后，受理回执必须清除旧计划的活动标记");
            var displayed=Plan(1);
            Check(Value<bool>(displayed,"HasReceipt")&&!Value<bool>(displayed,"Active")&&
                Value<string>(displayed,"Stage")=="已受理"&&Value<string>(displayed,"DisplayState")=="待审核"&&
                !remove.IsEnabled&&order.Items.Cast<object>().All(row=>Value<int>(row,"Episode")!=1),
                "WPF 旧传输行改为已受理待审核，上传顺序不再包含本集且移出按钮保持禁用");
            Show();
            var interruptedSeries=new NativeSeriesTransfer(new SeriesPartRequest(99,72,Guid.NewGuid(),EpisodeSplit.DefaultSeries,two),
                parts,()=>{});
            Set(grant,"parallelSeries",interruptedSeries);
            var interrupted=panel.BeginTransferObservation(99,two,interruptedSeries)??throw new Exception("缺少分 P 异常观察");
            panel.ObserveTransferProgress(interrupted,new("分 P 传输",10,20));
            var held=accepted with{Stage="未提交，待复核",Aid=0,Bvid="",Updated=interrupted.Started};
            Set(grant,"parallelSeries",null);
            panel.EndTransferObservation(interrupted,held);
            Check(Item(2) is {HasReceipt:true,Active:false,Stage:"未提交，待复核",Review:true,
                    State:CreatorQueueWorkflowStates.Unknown,ControlKey:null,ExecutionSequence:null}&&
                Value<string>(Plan(2),"DisplayState")=="提交前中断"&&Item(1).ControlKey!=null&&Snapshot().ExecutableCount==2,
                "分 P 提交前中断的真实占位保留复核，释放时不恢复上传，也不影响其他集");
            Show();
            var afterPost=panel.BeginTransferObservation(99,one,digest:digest)??throw new Exception("缺少待核防倒退观察");
            var fenced=pending with{Updated=afterPost.Started};
            Set(panel,"workflowPosts",new[]{fenced});
            panel.EndTransferObservation(afterPost,fenced with{Stage="未提交，待复核",Updated=DateTimeOffset.UtcNow});
            Check(Item(1) is {Stage:"提交待核",State:CreatorQueueWorkflowStates.AwaitingReceipt,ControlKey:null,ExecutionSequence:null}&&
                Read<NativePost[]>(panel,"workflowPosts").Single()==fenced,
                "提交待核不能因迟来的提交前中断回调退回未提交");
            Show(accepted);
            var obsolete=panel.BeginTransferObservation(99,one);
            panel.ClearTransferObservations();
            Set(panel,"uid",100L);
            previous=Snapshot();
            panel.ObserveTransferProgress(obsolete,new("异号回调",1,9));
            panel.EndTransferObservation(obsolete);
            Check(ReferenceEquals(previous,Snapshot())&&panel.BeginTransferObservation(99,one)==null,"切换账号后旧传输事件全部失效");
        }finally{
            Set(grant,"parallelSeries",null);
            panel.EndSession();
        }
    }
}
