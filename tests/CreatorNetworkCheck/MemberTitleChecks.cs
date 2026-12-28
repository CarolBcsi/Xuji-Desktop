using System.Reflection;
using System.Text.Json;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

internal static partial class CollectionMembersEdgeChecks {
    static async Task MemberTitleChecks(Fixture fixture,Action<bool,string> check){
        var directory=fixture.Directory;
        var section=new{id=81,mid=99,seasonId=72,epCount=2};
        var season=new{id=72,mid=99,title="作品",epCount=2};
        async Task<NativeMembers> Read(object[] episodes,bool detail=false){
            var data=JsonSerializer.SerializeToElement(new{season,sections=new[]{new{section,episodes=detail?null:episodes}}});
            return await NativeMembers.ReadAsync(72,99,data,(id,_)=>id==81&&detail?
                Task.FromResult(JsonSerializer.SerializeToElement(new{section,episodes=new{episodes}})):
                throw new InvalidOperationException("不应额外读取小节"),default);
        }
        var first=new{aid=301,bvid="BV1xx4110301",title="unlabeled current clip"};
        var second=new{aid=302,bvid="BV1xx4110302",title="作品 第2话"};
        var raw=await Read([new{id=901,aid=301,title=first.title,archive=first},
            new{id=902,aid=302,title="旧版展示名 第2话",archive=second}],true);
        ExistingPartOutline.Bind(directory,99,new(),new(){[72]=raw});
        var rows=NativeArchive.Directory(directory).Groups.Single();
        check(rows.Members[0].TitleCheck=="名称一致"&&rows.Members[1].TitleMismatch&&
            rows.Members[1].Title==second.title&&rows.Matches("旧版展示名")&&rows.Matches("作品 第2话"),
            "小节展示名与稿件标题分别读取、比较、检索");
        var panel=new NativeArchivePanel();
        panel.SetDirectory(directory);
        panel.Browse(true);
        T Field<T>(string name)=>(T)typeof(NativeArchivePanel).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(panel)!;
        Field<ComboBox>("groupFilter").SelectedItem="名称不一致";
        var detailText=Field<TextBox>("detail").Text;
        check(Field<DataGrid>("members").SelectedItem is NativeArchiveMember{Aid:302}&&
            detailText.Contains("旧版展示名 第2话")&&detailText.Contains(second.title),
            "工作台差异筛选选中不一致成员并列出两个标题");
        var snapshot=Snapshot(await fixture.Members());
        var page=snapshot.GetProperty("items");
        check(snapshot.GetProperty("memberTitleMismatchCount").GetInt32()==1&&
            snapshot.GetProperty("memberTitleUnknownCount").GetInt32()==0&&
            page[0].GetProperty("memberTitleState").GetString()=="match"&&
            page[1].GetProperty("memberTitleState").GetString()=="mismatch"&&
            page[1].GetProperty("memberTitle").GetString()=="旧版展示名 第2话"&&
            page[1].GetProperty("title").GetString()==second.title,"原生查询返回展示名、稿件标题和独立差异统计");
        check(NativeMemberTitles.Read(directory,directory.Seasons[0],directory.Videos[1],100)==null&&
            NativeArchive.Directory(directory with{}).Groups[0].Members.All(m=>m.MemberTitle==null),
            "其他账号或复制快照不能借用当前的名称证据");
        foreach(object item in new object[]{
            new{aid=302,archive=second},new{aid=302,mid=100,title="其他账号"},
            new{aid=302,title="名称",archive=second with{bvid=first.bvid}},
            new{aid=302,title="名称",archive=second with{title="稿件标题已变化"}},
            new{aid=302,title="坏\n标题"}}){
            var incomplete=await Read([new{aid=301,archive=first},item]);
            var next=directory with{};
            ExistingPartOutline.Bind(next,99,new(),new(){[72]=incomplete});
            fixture.Use(next);
            var unknown=Snapshot(await fixture.Members());
            check(unknown.GetProperty("memberTitleUnknownCount").GetInt32()==2&&
                unknown.GetProperty("memberTitleMismatchCount").GetInt32()==0&&
                unknown.GetProperty("items")[1].GetProperty("memberTitleState").GetString()=="unknown",
                "缺失、身份冲突或异常字段保持未知，不用稿件标题代填");
        }
    }
}
