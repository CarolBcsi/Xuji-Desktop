using System.Reflection;
using System.Text.Json;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

internal static partial class CollectionMembersEdgeChecks {
    static async Task MemberTitleChecks(Fixture fixture,Action<bool,string> check){
        var directory=fixture.Directory;
        var section=new{id=81,mid=99,seasonId=72,epCount=2};
        async Task<NativeMembers> Read(object[] episodes,bool detail=false,string groupTitle="作品"){
            var season=new{id=72,mid=99,title=groupTitle,epCount=2};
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
        const string groupTitle="作品【简中字幕】";
        async Task<CreatorDirectory> Captions(string member1,string archive1,string member2,string archive2,
            int pages=1,int minutes=0){
            var a=first with{title=archive1};
            var b=second with{title=archive2};
            var source=await Read([new{id=901,aid=a.aid,title=member1,archive=a},
                new{id=902,aid=b.aid,title=member2,archive=b}],groupTitle:groupTitle);
            var view=directory with{Pages=pages,Captured=DateTimeOffset.UtcNow.AddMinutes(-minutes),
                Videos=[directory.Videos[0] with{Title=archive1},directory.Videos[1] with{Title=archive2}],
                Seasons=[directory.Seasons[0] with{Title=groupTitle}]};
            ExistingPartOutline.Bind(view,99,new(),new(){[72]=source});
            return view;
        }
        async Task<JsonElement> One(int offset)=>Snapshot(await fixture.Pane.HandleCommandAsync(
            CreatorControlProtocol.Encode("list_creator_collection_members",
                JsonSerializer.SerializeToElement(new{collection_id=72,offset,limit=1}))));
        static bool Counts(JsonElement result,int member,int collection)=>
            result.GetProperty("memberCaptionConflictCount").GetInt32()==member&&
            result.GetProperty("collectionCaptionConflictCount").GetInt32()==collection;
        static JsonElement Labels(JsonElement result,int i=0)=>result.GetProperty("items")[i].GetProperty("captionLabels");
        static bool FlagsMatch(JsonElement labels,bool member,bool collection)=>
            labels.GetProperty("memberConflict").GetBoolean()==member&&labels.GetProperty("collectionConflict").GetBoolean()==collection;
        const string simplified="作品【简中字幕】",traditional="作品【繁中字幕】",secondTraditional="作品 第2话【繁中字幕】";
        var tagged=await Captions(simplified,traditional,secondTraditional,secondTraditional);
        fixture.Use(tagged);
        var firstPage=await One(0);var nextPage=await One(1);var beyond=await One(99);
        var one=Labels(firstPage);var two=Labels(nextPage);
        check(Counts(firstPage,1,1)&&Counts(nextPage,1,1)&&Counts(beyond,1,1)&&
            firstPage.GetProperty("memberTitleMismatchCount").GetInt32()==1&&
            firstPage.GetProperty("items").GetArrayLength()==1&&beyond.GetProperty("items").GetArrayLength()==0&&
            firstPage.GetProperty("items")[0].GetProperty("identityState").GetString()=="unknown_episode"&&
            firstPage.GetProperty("items")[0].GetProperty("memberTitleState").GetString()=="mismatch"&&
            nextPage.GetProperty("items")[0].GetProperty("memberTitleState").GetString()=="match",
            "按整组统计两个层级的字幕冲突，翻页与空页不重计，保留标题全文比较");
        check(one.GetProperty("collection").GetString()=="simplified"&&one.GetProperty("member").GetString()=="simplified"&&
            one.GetProperty("archive").GetString()=="traditional"&&FlagsMatch(one,true,false)&&
            two.GetProperty("collection").GetString()=="simplified"&&two.GetProperty("member").GetString()=="traditional"&&
            two.GetProperty("archive").GetString()=="traditional"&&FlagsMatch(two,false,true),
            "精确绑定的单集即使没有可解析集号也能比对，单集冲突与总标题冲突互斥");
        foreach(var view in new[]{await Captions(simplified,traditional,secondTraditional,secondTraditional,pages:2),
            await Captions(simplified,traditional,secondTraditional,secondTraditional,minutes:61),tagged with{}}){
            fixture.Use(view);
            var ignored=Snapshot(await fixture.Members());
            check(Counts(ignored,0,0)&&FlagsMatch(Labels(ignored),false,false)&&FlagsMatch(Labels(ignored,1),false,false),
                "目录缺页、已过期或复制后丢失绑定时，不推断字幕冲突");
        }
        var foreign=Snapshot(CreatorWorkspace.CollectionMembersSnapshot(100,tagged,tagged.Seasons[0],[],0,50));
        check(Counts(foreign,0,0)&&Labels(foreign).GetProperty("member").GetString()=="unknown"&&
            FlagsMatch(Labels(foreign),false,false),"同一目录换账号后，不借用旧账号的小节标题或冲突结论");
        var staleReceipt=fixture.Receipt with{Aid=302,Bvid=second.bvid,Title=secondTraditional,Episode=19};
        var conflicting=Snapshot(CreatorWorkspace.CollectionMembersSnapshot(99,tagged,tagged.Seasons[0],[staleReceipt],0,50));
        check(Counts(conflicting,1,0)&&FlagsMatch(Labels(conflicting,1),false,false)&&
            conflicting.GetProperty("items")[1].GetProperty("identityState").GetString()=="ambiguous",
            "本机回执与标题集号冲突时仅排除该条，解析缓存不覆盖新的身份判断");
        fixture.Use(tagged);
        check(Counts(await One(0),1,1),"按页重读重新判断当前账号和本机身份，其他查询不污染原组");
        fixture.Use(await Captions("作品【简繁字幕】",traditional,"作品 第2话【中文字幕】",secondTraditional));
        var mixed=Snapshot(await fixture.Members());
        check(Counts(mixed,0,0)&&Labels(mixed).GetProperty("member").GetString()=="both_scripts"&&
            Labels(mixed,1).GetProperty("member").GetString()=="chinese"&&mixed.GetProperty("memberTitleMismatchCount").GetInt32()==2,
            "双语和笼统中文标记只能说明标题不同，不能推断简繁对立");
        fixture.Use(await Captions("作品【简中字幕】【繁中字幕】",traditional,"作品 第2话",secondTraditional));
        var uncertain=Snapshot(await fixture.Members());
        check(Counts(uncertain,0,0)&&Labels(uncertain).GetProperty("member").GetString()=="ambiguous"&&
            Labels(uncertain,1).GetProperty("member").GetString()=="unknown"&&
            FlagsMatch(Labels(uncertain),false,false)&&FlagsMatch(Labels(uncertain,1),false,false),
            "同一标题内部标签冲突或没有字幕标签时，不用总标题或稿件标签代填");
    }
}
