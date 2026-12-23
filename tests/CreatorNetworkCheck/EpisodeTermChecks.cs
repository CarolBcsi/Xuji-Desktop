using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task EpisodeTermChecks(CreatorEpisodeTarget target,Func<Window,string,Task> capture,Action<Button> click){
        Check(RuntimePaths.TestDirectory!=null&&RuntimePaths.Data==RuntimePaths.TestDirectory,"译名只写入测试会话的临时目录");
        const int subject=637802;
        var sample=target with{Subject=subject,CollectionTitle="乱马1/2 第三季"};
        bool current=true;int calls=0;
        Task<string> Lookup(int id,int episode,CancellationToken ct){
            calls++;
            return Task.FromResult(PlotGlossary.Apply(id,"シャンプーが来た。","洗发水走了过来。"));
        }
        var preview=new CreatorEpisodeWindow(sample,()=>current,Lookup);
        await preview.RefreshAsync();
        var result=Read<TextBox>(preview,"candidate");
        var original=PlotGlossary.Default(subject);
        var other=PlotGlossary.Read(499474);
        Check(Read<Button>(preview,"terms").IsEnabled&&result.Text=="珊璞走了过来。","单集预览提供本作译名入口和默认译名");
        async Task<CreatorTermWindow> Open(){
            var w=preview.CreateTermEditor();
            w.ShowInTaskbar=false;w.ShowActivated=false;w.Opacity=0;w.Show();
            await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            return w;
        }
        var edit=await Open();
        var grid=Read<DataGrid>(edit,"grid");
        Check(grid.Items.Count==original.Length&&grid.Columns.Count==3,"译名表读取本作的原称、机翻词和规范译名");
        grid.SelectedIndex=0;
        grid.CurrentCell=new DataGridCellInfo(grid.Items[0],grid.Columns[2]);
        Check(grid.BeginEdit(),"实际打开第三列文本编辑框");
        var field=grid.Columns[2].GetCellContent(grid.Items[0]) as TextBox??throw new InvalidOperationException("缺少编辑框");
        field.Text="香波";
        click(Read<Button>(edit,"save"));
        Check(!edit.IsVisible&&PlotGlossary.Read(subject).Single().Preferred=="香波","保存前提交仍在编辑的单元格");
        Check(calls==2&&result.Text=="香波走了过来。"&&Read<TextBlock>(preview,"status").Text.Contains("已保存"),
            "保存后自动重查同一集预览");
        var draft=await Open();grid=Read<DataGrid>(draft,"grid");
        click(Read<Button>(draft,"add"));
        Check(grid.Items.Count==2&&grid.SelectedIndex==1,"添加译名选中新增行");
        click(Read<Button>(draft,"save"));
        Check(draft.IsVisible&&Read<TextBlock>(draft,"note").Text.Contains("第 2 行")&&calls==2,"不完整行留在原窗口并标出行号");
        var row=(CreatorTermWindow.Draft)grid.Items[1];
        row.Original="シャンプー";row.Machine="洗发水";row.Preferred="珊璞";
        click(Read<Button>(draft,"save"));
        Check(draft.IsVisible&&Read<TextBlock>(draft,"note").Text.Contains("重复"),"同一机翻词冲突时不覆盖本地设置");
        click(Read<Button>(draft,"remove"));click(Read<Button>(draft,"restore"));
        Check(grid.Items.Count==1&&((CreatorTermWindow.Draft)grid.Items[0]).Preferred==original[0].Preferred&&
            PlotGlossary.Read(subject)[0].Preferred=="香波","移除和恢复默认先在草稿表中生效");
        click(Read<Button>(draft,"cancel"));
        Check(!draft.IsVisible&&calls==2&&PlotGlossary.Read(subject)[0].Preferred=="香波","取消不会写入或重查");
        var stop=await Open();
        Read<DataGrid>(stop,"grid").SelectedIndex=0;
        click(Read<Button>(stop,"remove"));
        Check(Read<TextBlock>(stop,"note").Text.Contains("停用"),"删除最后一条时说明停用语义");
        click(Read<Button>(stop,"save"));
        Check(PlotGlossary.Read(subject).Length==0&&calls==3&&result.Text=="洗发水走了过来。","保存空表停用本作词表");
        var reset=await Open();
        click(Read<Button>(reset,"restore"));click(Read<Button>(reset,"save"));
        Check(PlotGlossary.Read(subject).SequenceEqual(original)&&PlotGlossary.Read(499474).SequenceEqual(other)&&calls==4&&
            result.Text=="珊璞走了过来。","恢复默认并保存只影响当前 Bangumi 条目");
        var changed=await Open();current=false;click(Read<Button>(changed,"save"));
        Check(!Read<Button>(changed,"save").IsEnabled&&Read<TextBlock>(changed,"note").Text.Contains("未保存")&&calls==4,
            "账号变化阻止译名保存及预览刷新");
        changed.Close();preview.Close();
        await capture(new CreatorTermWindow(499474,"东京复仇者 三天战争篇",()=>true),"terms-default");
        var list=Enumerable.Range(1,128).Select(i=>new PlotTerm($"スター{i}",$"星光{i}",$"星港{i}")).ToArray();
        PlotGlossary.Save(9101,list);
        var narrow=new CreatorTermWindow(9101,"星港 第二季 周二更新",()=>true){Width=470,Height=440};
        Check(!Read<Button>(narrow,"add").IsEnabled,"译名表达到 128 条限制时禁止继续添加");
        narrow.Loaded+=(_,_)=>{
            var rows=Read<DataGrid>(narrow,"grid");
            rows.SelectedIndex=127;rows.ScrollIntoView(rows.SelectedItem);
        };
        await capture(narrow,"terms-narrow");
    }
}
