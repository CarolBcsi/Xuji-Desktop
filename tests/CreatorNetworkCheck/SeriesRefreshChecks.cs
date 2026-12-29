using System.IO;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task SeriesRefreshChecks(Store db){
        using var api=new DirectoryFixture{Offline=true};
        using var active=new NativeCreator(api,api);
        var user=new NativeIdentity(99,"分区隔离检查");
        var category=new NativeCategory(27,"动画","原授权子区",127);
        var generic=new NativeCategory(1,"动画","综合动画",101);
        var grant=NativeAutoSlot.Arm(db,user.Uid,category,true,DateTimeOffset.UtcNow,true);
        var other=NativeAutoSlot.Arm(db,user.Uid,category,true,DateTimeOffset.UtcNow,true);
        var data=new CreatorDirectory(DateTimeOffset.UtcNow,[],[new(72,"星港",0,0,[],true)],1);
        var panel=new CreatorWorkspace();
        Set(panel,"client",active);Set(panel,"slot",grant);
        var tid=Read<ComboBox>(panel,"tid");
        var gate=new SeriesRefreshGate();
        var timeout=TimeSpan.FromSeconds(2);
        void Property(string name,object value)=>typeof(NativeCreator).GetProperty(name)!.SetValue(active,value);
        void Choices(params NativeCategory[] entries)=>Property(nameof(NativeCreator.Categories),entries);
        SeriesRefreshGate.Read Begin(CancellationToken ct=default)=>gate.Begin(active,user,grant,category,ct);
        Task<bool> Wait(CancellationToken ct=default)=>gate.WaitAsync(active,user,grant,category,ct).WaitAsync(timeout);
        async Task<bool> Denied(Task<bool> task){
            try{await task.WaitAsync(timeout);return false;}
            catch(InvalidDataException){return true;}
        }
        try{
            Property(nameof(NativeCreator.Account),user);
            Choices(generic,category);
            panel.RestoreRefreshedCategory(active);
            Check(tid.SelectedItem as NativeCategory==category&&NativeCreator.Preferred(active.Categories,[])==generic&&
                await Wait(),"分 P 无目录刷新时直接继续，原授权子区优先于综合动画");
            using(var read=gate.Begin(active,user,grant,tid.SelectedItem as NativeCategory,default)){
                tid.ItemsSource=null;Choices();
                var pending=Wait();
                Check(!pending.IsCompleted,"分 P 预检碰到清空分区的窗口时等候，不误判授权变化");
                Property(nameof(NativeCreator.Directory),data);
                Choices(generic,category with{});
                panel.RestoreRefreshedCategory(active);
                read.Complete(data);
                Check(await pending&&tid.SelectedItem as NativeCategory==category,
                    "分区重新绑定后立即放行同账号同授权的等候任务，无需等待前台后续工作");
            }
            using(var first=Begin()){
                var pending=Wait();
                using var replacement=Begin();
                first.Complete(data);
                await Task.Yield();
                Check(!pending.IsCompleted,"旧目录迟到不能放行新一轮目录刷新");
                replacement.Complete(data);
                Check(await pending,"等候者跟随替换的目录刷新，复核后恢复");
            }
            using(var failed=Begin()){}
            Check(!await Wait(),"封面预检期间目录读取已失败，稍后到达也必须延期");
            using(var source=new CancellationTokenSource())
            using(var read=Begin(source.Token)){
                var pending=Wait();
                source.Cancel();
                read.Complete(data);
                Check(!await pending,"目录取消即解挂，迟到成功不能覆盖取消");
            }
            using(var source=new CancellationTokenSource())
            using(var read=Begin()){
                var pending=Wait(source.Token);
                source.Cancel();
                bool cancelled=false;
                try{await pending;}catch(OperationCanceledException){cancelled=true;}
                read.Complete(data);
                Check(cancelled&&await Wait(),"取消分 P 等候不阻塞前台目录刷新");
            }
            using(var read=Begin()){
                read.Complete(data);
                Check(await Denied(gate.WaitAsync(active,user,other,category,default))&&
                    await Denied(gate.WaitAsync(active,user,grant,generic,default)),
                    "同账号换授权或临时改选分区均不得继续");
                Property(nameof(NativeCreator.Account),user with{});
                Check(await Denied(Wait()),"同 UID 重登也不得继承旧分 P 等候");
                Property(nameof(NativeCreator.Account),user);
                Property(nameof(NativeCreator.Directory),data with{});
                Check(await Denied(Wait()),"刷新完成后目录再被替换不得借用旧确认");
            }
            foreach(var invalid in new[]{data with{Pages=2},data with{Captured=data.Captured.AddHours(-1)}}){
                using var read=Begin();
                Property(nameof(NativeCreator.Directory),invalid);
                read.Complete(invalid);
                Check(await Denied(Wait()),"分 P 恢复必须拒绝不完整或过期目录");
            }
            Property(nameof(NativeCreator.Directory),data);
            foreach(var entries in new[]{new[]{generic},new[]{generic,category with{ModernId=128}},
                new[]{generic,category,category with{ModernId=128}}}){
                using var read=Begin();
                Choices(entries);
                panel.RestoreRefreshedCategory(active);
                read.Complete(data);
                Check(tid.SelectedItem==null&&await Denied(Wait()),"原分区消失、编号变化或歧义均不得自动换区");
            }
            Choices(generic,category);
            using(var read=Begin()){
                var pending=Wait();
                grant.Cancel();
                read.Complete(data);
                Check(await Denied(pending),"等待中撤销授权后不得继续");
            }
            Check(api.Requests==0&&api.Writes==0,"分区刷新隔离检查无网络请求与提交");
        }finally{
            Set(panel,"slot",null);Set(panel,"client",null);
            panel.EndSession();grant.Cancel();other.Cancel();
        }
    }
}
