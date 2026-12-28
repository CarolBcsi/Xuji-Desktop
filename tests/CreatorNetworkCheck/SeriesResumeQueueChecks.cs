using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void SeriesResumeQueueChecks(CreatorQueueItem ordinary,CreatorQueueItem listed){
        var now=DateTimeOffset.UtcNow;
        var hint=new SeriesContinuation("origin",now.AddMinutes(-35),new string('A',64),null){Expires=now.AddMinutes(85)};
        var urgent=hint with{Expires=now.AddMinutes(30)};
        var episode=listed with{Episode=1};
        var target=new SeriesPartRequest(99,71,Guid.NewGuid(),EpisodeSplit.DefaultSeries,episode);
        var one=new NativePost(99,72,6,"普通六",new string('B',64),100,"BV0000000100","已受理",now.AddMinutes(-3));
        var two=one with{Episode=7,Aid=101,Bvid="BV0000000101"};
        var pick=new CreatorPick(ordinary,"普通优先",2,new()){
            Choices=[ordinary,episode],KindsByIndex=new(){[episode.Index]="缺口"}};
        AutoQueuePanel.SeriesQueue Plan(SeriesContinuation checkpoint,NativePost[] receipts,bool verified=true,
            bool manual=false,bool parked=false){
            var q=new AutoQueuePanel.SeriesQueue();
            q.Add(target,true);
            Dictionary<string,int> order=[];
            if(manual)order[ordinary.Collection+"/"+ordinary.Episode]=0;
            q.ScheduleResume(parked?pick with{Choices=[ordinary],ParkedChoices=[episode]}:pick,order,now,
                _=>checkpoint,(request,point)=>point.Due(now,receipts,request),(_,_)=>verified);
            return q;
        }
        Check(Plan(hint,[]).Executable(pick).Next==ordinary&&Plan(hint,[one]).Executable(pick).Next==ordinary,
            "未让足两次且仍有充足时间，普通成片优先");
        Check(Plan(hint,[one,one,two with{Stage="提交待核"},two with{Stage="未提交，待复核"},
                two with{Stage="入集待核"},two with{Aid=0},two with{Uid=100},two with{Updated=hint.Claimed},
                two with{Updated=now.AddSeconds(1)},two with{Collection=71,Episode=1}]).Executable(pick).Next==ordinary,
            "重复、待核、异账号、同集和非断点之后的受理均不累计");
        var turn=Plan(hint,[one,two]);
        var selected=turn.Executable(pick);
        Check(selected.Next==episode&&selected.Kind=="缺口"&&selected.Choices.SequenceEqual(pick.Choices)&&
            selected.Basis.Contains("断点")&&pick.Next==ordinary,"两次真实普通受理后下一空位续传，保留编辑顺序");
        var visible=turn.WithVisibleOrder(selected,pick.Choices);
        Check(visible.Choices.SequenceEqual([episode,ordinary])&&visible.PriorityReasonsByIndex[episode.Index].Contains("断点")&&
            pick.Choices[0]==ordinary,"当前工作台按实际接续次序显示，未改写已存顺序");
        turn.ManualOrderChanged();
        Check(turn.Executable(pick).Next==ordinary&&Plan(urgent,[],manual:true).Executable(pick).Next==ordinary&&
            Plan(urgent,[],parked:true).Executable(pick).Next==ordinary,"手排在先、新手排和已移出均不抢位");
        Check(Plan(urgent,[]).Executable(pick).Next==episode&&
            Plan(urgent with{Expires=urgent.Expires.AddTicks(1)},[]).Executable(pick).Next==ordinary&&
            Plan(urgent,[],verified:false).Executable(pick).Next==ordinary&&
            Plan(hint with{Expires=now},[one,two]).Executable(pick).Next==ordinary,
            "剩余三十分钟优先，未到期阈值、无精确分段证明或已过期不提位");
        var newer=target with{Item=listed with{Index=18}};
        var more=pick with{Choices=[ordinary,newer.Item,episode],Eligible=3};
        AutoQueuePanel.SeriesQueue Pending(bool manual){
            var q=new AutoQueuePanel.SeriesQueue();
            q.Add(newer,false);
            q.Add(target,false);
            Dictionary<string,int> order=[];
            if(manual)order[newer.Item.Collection+"/"+newer.Item.Episode]=0;
            q.ScheduleResume(more,order,now,x=>x==target?urgent:null,(_,_)=>true,(_,_)=>true);
            return q;
        }
        var pending=Pending(false);
        Check(pending.PrioritizeResume&&pending.PreparationOrder(more).First()==target&&
            pending.Executable(more).Next==ordinary&&Pending(true).PreparationOrder(more).First()==newer,
            "限频解除后优先核实断点，其间普通稿仍可传，手排整部不让位");
    }
}
