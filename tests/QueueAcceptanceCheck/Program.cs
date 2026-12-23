using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static int passed;
    static T Read<T>(object target,string name)=>(T)target.GetType().GetField(name,Flags)!.GetValue(target)!;
    static void Set(object target,string name,object? value)=>target.GetType().GetField(name,Flags)!.SetValue(target,value);
    static object? Invoke(object target,string name,params object?[] args)=>target.GetType().GetMethod(name,Flags)!.Invoke(target,args);
    static T Cell<T>(object row,string name)=>(T)row.GetType().GetProperty(name)!.GetValue(row)!;
    static void Check(bool ok,string label){
        if(!ok)throw new InvalidOperationException(label);
        Console.WriteLine($"PASS {++passed} {label}");
    }
    [STAThread] static int Main(string[] args){
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-QueueAcceptance-").FullName;
        Console.WriteLine("ISOLATED "+RuntimePaths.TestDirectory);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async(_,_)=>{
            try{
                if(args is [] or ["--preferences"])Preferences();
                if(args is [] or ["--selection"])Selection();
                if(args is [] or ["--plan"])FullPlan();
                if(args is [] or ["--live-order"])await LiveOrder();
                Console.WriteLine($"PASS queue acceptance {passed} assertions; no window, worker, network or account session started");
                app.Shutdown(0);
            }catch(Exception error){Console.Error.WriteLine(error);app.Shutdown(1);}
        };
        return app.Run();
    }
    static CreatorQueueItem Item(int episode,string render="done",bool review=false){
        var title=CreatorTitles.Suggest("701","隔离队列",episode,[],[]).Title;
        var path=Path.Combine(RuntimePaths.Data,title+".mp4");
        if(render=="done"&&!File.Exists(path)){
            using var file=File.Create(path);
            file.SetLength(1024*1024+1);
        }
        return new(episode,"701","隔离队列",episode,title,render=="done"?path:"",render,"pending",
            false,review,false,false,null,true,[]);
    }
    static CreatorPick Pick(CreatorQueueItem[] items,Store? db=null,PriorityMode mode=PriorityMode.Normal,bool ascending=false){
        var controls=db?.ManualUploadQueue(71)??[];
        return CreatorSelection.Pick(new(items),[],[],DateTimeOffset.UtcNow,ascending:ascending,
            manualOrder:controls.ToDictionary(x=>x.Collection+"/"+x.Episode,x=>x.Position),
            removed:controls.Where(x=>x.Removed).Select(x=>x.Collection+"/"+x.Episode).ToHashSet(),priorityMode:mode);
    }
    static void Preferences(){
        var initial=new PostingPreferences();
        using(var db=new Store(RuntimePaths.Database)){
            Check(db.GetPostingPreferences()==initial&&initial.Priority==PriorityMode.Normal&&!initial.Ascending,
                "空白资料库默认常规顺序、同番最新集优先");
            foreach(var mode in new[]{PriorityMode.Gaps,PriorityMode.Repairs,PriorityMode.Normal}){
                var saved=initial with{Priority=mode};
                db.SetPostingPreferences(saved);
                using var reopened=new Store(RuntimePaths.Database);
                var panel=new AutoQueuePanel();
                Check(reopened.GetPostingPreferences()==saved&&panel.SelectedPreferences==saved,
                    mode+" 偏好持久化并恢复到独立排片控件");
                panel.EndSession();
            }
        }
    }
    static void Selection(){
        CreatorQueueItem[] items=[Item(2) with{CollectionEpisodes=[3]},Item(4),Item(5)];
        var normal=Pick(items);
        var missing=Pick(items,mode:PriorityMode.Gaps);
        var repair=Pick(items,mode:PriorityMode.Repairs);
        Check(normal.Choices.Select(x=>x.Episode).SequenceEqual([5,4,2]),"常规顺序同番先最新集再缺口");
        Check(missing.Choices.Select(x=>x.Episode).SequenceEqual([2,5,4]),"缺集优先可将中间缺口提前");
        Check(repair.Choices.Select(x=>x.Episode).SequenceEqual([5,4,2])&&
            repair.PriorityReasonsByIndex.Values.All(x=>x.StartsWith("补档优先")),
            "补档偏好没有补档候选时保持新增集顺序并给出准确依据");
        Check(Pick(items,ascending:true).Choices.Select(x=>x.Episode).SequenceEqual([4,5,2]),
            "同番升序只改变同优先级内的集序");
    }
    static void FullPlan(){
        var ready=Item(9);var waiting=Item(7,"pending");var overlapping=Item(4,"pending");
        var heldInIndex=Item(6,"pending",true);
        var index=new CreatorQueueIndex([ready,waiting,overlapping,heldInIndex]);
        var pick=Pick(index.Items);
        LocalQueueEntry Local(int episode)=>new(new("test-show",episode,Path.Combine(RuntimePaths.Data,$"raw-{episode}.mp4"),
            200,DateTime.UtcNow),100,1,701,"隔离队列",Path.Combine(RuntimePaths.Data,$"output-{episode}.mp4"),
            Item(episode).Title,"新增","简中");
        var local3=Local(3);var local4=Local(4);
        var snapshot=new CreatorAutoSnapshot(DateTimeOffset.UtcNow,index,new([],[]));
        var plan=new NativeQueuePlan(snapshot,[local3,local4],4,0,2,[]){
            Holds=[new("701","test-show","隔离队列",5,"原片质量预检","缺少完整音轨","raw-5.mp4"),
                new("701","test-show","隔离队列",6,"季号核对","季号待确认","raw-6.mp4")],
            Notices=[new("701","test-show","隔离队列","等待元数据","本次剧集清单不完整")]
        };
        var panel=new AutoQueuePanel();
        typeof(AutoQueuePanel).GetProperty(nameof(AutoQueuePanel.NativePlan),Flags)!.SetValue(panel,plan);
        Set(panel,"workflowPosts",new[]{new NativePost(71,701,2,Item(2).Title,"digest-2",2,"BV0000000002","等待排序",DateTimeOffset.UtcNow)});
        Invoke(panel,"ShowFullPlan",index,pick);Invoke(panel,"ShowManualQueue",pick);
        var rows=Read<DataGrid>(panel,"planRows").Items.Cast<object>().ToArray();
        Check(rows.Select(x=>Cell<int>(x,"Episode")).Order().SequenceEqual([0,2,3,4,5,6,7,9]),
            "完整计划同时显示未下载、待出片、暂缓、元数据等待和已有回执，重叠集号不重复");
        var local=rows.Single(x=>Cell<int>(x,"Episode")==3);
        Check(Cell<string>(local,"State")=="待出片"&&Cell<string>(local,"Source")=="raw-3.mp4"&&
            Cell<string>(local,"Reason").Contains("尚未就绪"),"待出片行显示原片与尚未就绪原因");
        var held=rows.Single(x=>Cell<int>(x,"Episode")==6);
        Check(Cell<string>(held,"Stage")=="季号核对"&&Cell<string>(held,"Reason")=="季号待确认",
            "已有索引的暂缓集保留逐项具体原因与阶段");
        Check(rows.Single(x=>Cell<int>(x,"Episode")==0) is {} metadata&&
            Cell<string>(metadata,"Reason")=="本次剧集清单不完整"&&
            Cell<string>(rows.Single(x=>Cell<int>(x,"Episode")==2),"Stage")=="等待排序",
            "元数据等待与入集排序记录不被当作可上传项目");
        Check(rows.Where(x=>Cell<int?>(x,"Sequence")!=null).Select(x=>Cell<int>(x,"Episode")).SequenceEqual([9]),
            "完整计划只给真正可执行项目分配投稿序号");
        panel.EndSession();
    }
    static async Task LiveOrder(){
        using var db=new Store(RuntimePaths.Database);
        var a=Item(9);var b=Item(8);var restored=Item(7);
        CreatorQueueItem[] items=[a,b,restored];
        db.SetManualUploadQueueItem(71,"701",7,true,2);
        var panel=new AutoQueuePanel{ConfigurationLocked=true};
        Set(panel,"uid",71);
        Set(panel,"directory",new CreatorDirectory(DateTimeOffset.UtcNow,[],[],1));
        var pick=Pick(items,db);
        Invoke(panel,"ShowFullPlan",new CreatorQueueIndex(items),pick);Invoke(panel,"ShowManualQueue",pick);
        db.StartDrill();
        var parked=Read<DataGrid>(panel,"parkedRows");parked.SelectedItem=parked.Items[0];
        await (Task)Invoke(panel,"ChangeQueueState",true)!;
        int[] Visible()=>Read<DataGrid>(panel,"uploadRows").Items.Cast<object>().Select(x=>Cell<int>(x,"Episode")).ToArray();
        Check(Visible().SequenceEqual([9,8,7])&&Pick(items,db).Choices.Select(x=>x.Episode).SequenceEqual(Visible()),
            "运行中首次恢复追加到末尾，界面与下一次实际领取顺序一致");
        var grid=Read<DataGrid>(panel,"uploadRows");grid.SelectedItem=grid.Items[2];
        await (Task)Invoke(panel,"ReorderSelected",-1)!;
        Check(Visible().SequenceEqual([9,7,8])&&Pick(items,db).Choices.Select(x=>x.Episode).SequenceEqual(Visible()),
            "运行中上移未开始项目同时改变界面和下一次领取顺序");
        grid.SelectedItem=grid.Items[1];
        await (Task)Invoke(panel,"ChangeQueueState",false)!;
        Check(Visible().SequenceEqual([9,8])&&Pick(items,db).Choices.Select(x=>x.Episode).SequenceEqual(Visible())&&
            Read<DataGrid>(panel,"parkedRows").Items.Count==1,"运行中移出项目后保留恢复入口并立即排除实际候选");
        var claim=new NativePost(71,701,9,a.Title,"digest-9",0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(claim);
        grid.SelectedItem=grid.Items[0];
        await (Task)Invoke(panel,"ChangeQueueState",false)!;
        Check(Visible().SequenceEqual([9,8])&&db.NativePosts(71).Single()==claim&&
            !db.ManualUploadQueue(71).Single(x=>x.Episode==9).Removed,"已领取项目不能移出，原生传输记录保持不变");
        db.Stop();panel.EndSession();
        using var reopened=new Store(RuntimePaths.Database);
        Check(Pick(items,reopened).Choices.Select(x=>x.Episode).SequenceEqual([9,8])&&
            reopened.ManualUploadQueue(71).Single(x=>x.Episode==7).Removed&&reopened.ManualUploadQueue(72).Length==0,
            "运行中保存的顺序及移出状态重开仍有效，其他账号隔离");
    }
}
