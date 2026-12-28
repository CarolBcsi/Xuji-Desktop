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
    static void Set(object target,string name,object value)=>target.GetType().GetField(name,Flags)!.SetValue(target,value);
    static void Invoke(object target,string name,params object[] args)=>target.GetType().GetMethod(name,Flags)!.Invoke(target,args);
    static void Check(bool condition,string message){
        if(!condition)throw new InvalidOperationException(message);
        Console.WriteLine($"PASS {++passed} {message}");
    }
    [STAThread] static int Main(){
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-AutoQueueReset-").FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=(_,_)=>{
            try{
                Exercise();
                Console.WriteLine($"PASS {passed} isolated checks");
                app.Shutdown(0);
            }catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
        };
        return app.Run();
    }
    static CreatorQueueItem Item(int episode){
        var title=CreatorTitles.Suggest("701","隔离队列",episode,[],[]).Title;
        var fileName=Path.Combine(RuntimePaths.Data,title+".mp4");
        using var file=File.Create(fileName);
        file.SetLength(1024*1024+1);
        return new(episode,"701","隔离队列",episode,title,fileName,"done","pending",false,false,false,false,null,true,[]);
    }
    static void Exercise(){
        using var db=new Store(RuntimePaths.Database);
        var items=new[]{7,8,9,10,11}.Select(Item).ToArray();
        CreatorPick Pick(Store store){
            var order=store.ManualUploadQueue(71);
            return CreatorSelection.Pick(new(items),[],[],DateTimeOffset.UtcNow,
                manualOrder:order.ToDictionary(x=>x.Collection+"/"+x.Episode,x=>x.Position),
                removed:order.Where(x=>x.Removed).Select(x=>x.Collection+"/"+x.Episode).ToHashSet());
        }
        db.SetManualUploadQueueItem(71,"701",7,true,4);
        db.ReorderManualUploadQueue(71,[("701",8),("701",9),("701",10),("701",11),("701",12),("701",13)]);
        db.SetManualUploadQueueItem(72,"701",8,false,8);
        var other=db.ManualUploadQueue(72);
        var transfer=new NativePost(71,701,12,"别集传输","digest-12",0,"","传输中",DateTimeOffset.UtcNow);
        var pending=new NativePost(71,701,13,"别集待核","digest-13",0,"","提交待核",DateTimeOffset.UtcNow);
        db.ClaimPost(transfer);
        db.ClaimPost(pending);
        var before=db.ManualUploadQueue(71);
        var preferences=db.GetPostingPreferences();
        var selected=Pick(db);
        Check(selected.Next?.Episode==8&&selected.PriorityReasonsByIndex[8].StartsWith("手动排序"),"选片按手动顺序并解释原因");
        var panel=new AutoQueuePanel{ConfigurationLocked=true};
        Set(panel,"uid",71);
        Set(panel,"directory",new CreatorDirectory(DateTimeOffset.UtcNow,[],[],1));
        Set(panel,"manualSnapshot",before);
        Invoke(panel,"ShowFullPlan",new CreatorQueueIndex(items),selected);
        Invoke(panel,"ShowManualQueue",selected);
        panel.OpenOrdering();
        var reset=Read<Button>(panel,"restoreAutomatic");
        var grid=Read<DataGrid>(panel,"uploadRows");
        int[] Visible()=>grid.Items.Cast<object>().Select(x=>(int)x.GetType().GetProperty("Episode")!.GetValue(x)!).ToArray();
        Check(reset.IsEnabled&&Visible().SequenceEqual([8,9,10,11]),"全流程配置锁定时仍能调整未开始的任务");
        db.SetManualUploadQueueItem(71,"701",14,false,6);
        var changed=db.ManualUploadQueue(71);
        Check(!panel.RestoreAutomaticOrder().Ok&&db.ManualUploadQueue(71).SequenceEqual(changed)&&
            Visible().SequenceEqual([8,9,10,11]),"并发改动使旧快照失效，无部分写入");
        Set(panel,"manualSnapshot",changed);
        Set(panel,"claimedItem",items.Single(x=>x.Episode==9));
        reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Visible().SequenceEqual([11,9,10,8]),"已领取固定原位，其他项目即时回到同番最新优先");
        Check(db.ManualUploadQueue(71).SequenceEqual(before.Where(r=>r.Episode is 7 or 9 or 12 or 13)),
            "保留移出、已领取、在传、待核，只清除本账号其他手排项");
        Check(db.NativePosts(71).ToHashSet().SetEquals([transfer,pending])&&
            db.ManualUploadQueue(72).SequenceEqual(other)&&db.GetPostingPreferences()==preferences,
            "其他账号、投稿凭据及排序偏好不变");
        grid.SelectedIndex=0;
        string details=Read<TextBlock>(panel,"rowInfo").Text;
        Check(details.Contains("最新集优先")&&!details.Contains("手动排序"),"上传顺序展示恢复后的优先原因");
        panel.ReleaseClaimedItem(items.Single(x=>x.Episode==9));
        Check(panel.RestoreAutomaticOrder().Ok&&Visible().SequenceEqual([11,10,9,8])&&panel.Current?.Episode==11,
            "释放后再次恢复，更新当前候选");
        using var reopened=new Store(RuntimePaths.Database);
        var restored=Pick(reopened);
        Check(restored.Choices.Select(i=>i.Episode).SequenceEqual(Visible())&&restored.ParkedChoices.Single().Episode==7&&
            restored.PriorityReasonsByIndex.Values.All(s=>!s.Contains("手动排序")),"重开资料库后实际选择顺序与界面一致");
        Check(panel.RestoreAutomaticOrder().Ok&&reopened.ManualUploadQueue(71).SequenceEqual(before.Where(r=>r.Episode is 7 or 12 or 13)),
            "重复恢复不会清空受保护项目");
        panel.EndSession();
    }
}
