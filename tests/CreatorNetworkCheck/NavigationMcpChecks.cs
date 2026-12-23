using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static Task NavigationMcpChecks(){
        var route=typeof(MainWindow).GetMethod("HandleCreatorCommandAsync",Flags);
        Check(route is not null,"main-window navigation uses the real creator command route");
        string? previous=RuntimePaths.TestDirectory;
        RuntimePaths.TestDirectory=System.IO.Directory.CreateTempSubdirectory("Xuji-Navigation-").FullName;
        MainWindow? host=null;
        CreatorWorkspace? creator=null;
        using var remote=new NavigationNoNetwork();
        using var client=new NativeCreator(remote,remote);
        try{
            using(var store=new Store(RuntimePaths.Database))store.Stop();
            host=new MainWindow();
            var pages=Read<WorkspacePages>(host,"Pages");
            var studio=Read<ContentControl>(host,"StudioHost");
            CreatorReply Call(string operation,string arguments="{}"){
                using var args=JsonDocument.Parse(arguments);
                // The wire protocol only accepts an object for arguments. Keep
                // the one malformed-shape assertion below on the typed handler
                // so it can verify the handler's own error contract; all valid
                // navigation calls use the encoded route.
                if(args.RootElement.ValueKind is not JsonValueKind.Object)
                    return (CreatorReply)typeof(MainWindow).GetMethod("HandleDesktopNavigation",Flags)!
                        .Invoke(host,[new CreatorControlRequest(operation,args.RootElement.Clone())])!;
                // Exercise the same encoded protocol command used by the MCP server and
                // the named-pipe command server, rather than bypassing MainWindow routing.
                var command=CreatorControlProtocol.Encode(operation,args.RootElement.Clone());
                Check(CreatorControlProtocol.TryParse(command,out var parsed)&&parsed?.Operation==operation,
                    "protocol round-trip preserves navigation operation: "+operation);
                return ((Task<CreatorReply>)route!.Invoke(host,[command])!).GetAwaiter().GetResult();
            }
            static JsonElement Snapshot(CreatorReply reply)=>JsonSerializer.SerializeToElement(reply.Snapshot,JsonSerializerOptions.Web);
            var first=Call("list_desktop_pages");
            var view=Snapshot(first);
            var actual=(ValueTuple<string,string,string,string>[])typeof(MainWindow).GetField("MenuPages",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
            var list=view.GetProperty("pages").EnumerateArray().ToArray();
            Check(first.Ok&&list.Length==actual.Length&&list.Length==39&&
                list.Select(x=>x.GetProperty("key").GetString()).SequenceEqual(actual.Select(x=>x.Item2))&&
                list.Select(x=>x.GetProperty("title").GetString()).SequenceEqual(actual.Select(x=>x.Item3)),
                "page listing uses every actual native menu key and visible title in menu order");
            Check(studio.Content is null&&view.GetProperty("current_key").GetString()=="工作台"&&
                view.GetProperty("current_title").GetString()=="概览"&&view.GetProperty("revision").GetInt64()>0,
                "cold page listing reports the selected native page without opening an account workspace");
            long revision=view.GetProperty("revision").GetInt64();
            Check(Snapshot(Call("list_desktop_pages")).GetProperty("revision").GetInt64()==revision,
                "a repeated local page read does not advance the navigation revision");
            var unknown=Call("navigate_desktop_page","{\"page_key\":\"unknown\"}");
            Check(!unknown.Ok&&unknown.State=="invalid"&&pages.SelectedItem is TabItem{Header:"工作台"}&&studio.Content is null,
                "an unknown page key cannot change selection or instantiate the creator");
            foreach(string args in new[]{"[]","{\"extra\":true}","{\"page_key\":\"工作台\",\"page_key\":\"运行记录\"}",
                "{\"page_key\":\"工作台\",\"extra\":true}","{\"page_key\":3}","{\"page_key\":\" 工作台\"}","{}"}){
                Check(Call("navigate_desktop_page",args).State=="invalid","navigation rejects unknown, duplicate, missing or mistyped arguments: "+args);
            }
            Check(Call("list_desktop_pages","{\"extra\":true}").State=="invalid"&&
                Call("list_desktop_pages","{\"extra\":1,\"extra\":2}").State=="invalid",
                "page listing rejects unknown and duplicate arguments");

            creator=new CreatorWorkspace();
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(client,new NativeIdentity(99,"navigation fixture"));
            Set(creator,"client",client);Set(creator,"startRequested",true);Set(creator,"waitingForFlow",true);
            studio.Content=creator;
            var original=creator.CaptureWorkflowRuntime();
            foreach(var page in actual){
                var result=Call("navigate_desktop_page",JsonSerializer.Serialize(new{page_key=page.Item2}));
                var current=Snapshot(result);
                Check(result.Ok&&current.GetProperty("current_key").GetString()==page.Item2&&
                    current.GetProperty("current_title").GetString()==page.Item3&&
                    ((pages.SelectedItem as TabItem)?.Header as string)==page.Item2&&Read<TextBlock>(host,"PageTitle").Text==page.Item3,
                    "typed navigation selects native page and exact visible title: "+page.Item2);
            }
            Check(ReferenceEquals(studio.Content,creator)&&ReferenceEquals(Read<object>(creator,"client"),client)&&
                Read<bool>(creator,"startRequested")&&Read<bool>(creator,"waitingForFlow")&&client.Account?.Uid==99&&
                creator.CaptureWorkflowRuntime().Gate==original.Gate&&creator.CaptureWorkflowRuntime().StartRequest==original.StartRequest,
                "all native page changes preserve creator, account and workflow state");
            var liveReply=Call("list_desktop_pages");
            Check(liveReply.LoggedIn&&liveReply.Workflow?.Gate.LoggedIn==true&&
                liveReply.Workflow.StartRequest?.Requested==true,
                "local navigation replies retain the existing creator account and workflow observation");
            long after=Snapshot(Call("list_desktop_pages")).GetProperty("revision").GetInt64();
            pages.SelectedItem=pages.Items.OfType<TabItem>().Single(x=>x.Header as string=="工作台");
            Check(Snapshot(Call("list_desktop_pages")).GetProperty("revision").GetInt64()>after,
                "navigation revision includes page changes made by the native UI");
            var noop=Snapshot(Call("navigate_desktop_page","{\"page_key\":\"工作台\"}"));
            Check(Snapshot(Call("navigate_desktop_page","{\"page_key\":\"工作台\"}")).GetProperty("revision").GetInt64()==noop.GetProperty("revision").GetInt64(),
                "selecting the already current page does not create a false change revision");

            var preferences=Snapshot(Call("get_desktop_preferences"));
            string version=preferences.GetProperty("expected_version").GetString()!;
            Check(version.Length==64&&preferences.GetProperty("startup_page").GetString()=="工作台"&&
                preferences.GetProperty("accent").GetInt32()==0&&preferences.GetProperty("pinned_pages").GetArrayLength()==0,
                "desktop preferences expose current native values with an optimistic version");
            string saveArgs=JsonSerializer.Serialize(new{expected_version=version,accent=2,spacing=1,focus=true,
                startup_page="运行记录",pinned_pages=new[]{"剪辑与投稿工具","运行记录"},show_news=false});
            var saved=Call("set_desktop_preferences",saveArgs);
            var updated=Snapshot(Call("get_desktop_preferences"));
            string next=updated.GetProperty("expected_version").GetString()!;
            using(var store=new Store(RuntimePaths.Database)){
                var persisted=store.DeskLayout();
                Check(saved.Ok&&next!=version&&persisted.Accent==2&&persisted.Spacing==1&&persisted.Focus&&
                    persisted.Startup=="运行记录"&&!persisted.ShowNews&&persisted.Pins.SequenceEqual(new[]{"剪辑与投稿工具","运行记录"})&&
                    updated.GetProperty("accent").GetInt32()==2&&Read<DeskOptions>(host,"desk")==persisted,
                    "preference patch reuses native persistence and exact UI readback");
            }
            Check(Call("set_desktop_preferences",saveArgs).State=="stale",
                "a stale preference revision is rejected before a second write");
            foreach(string patch in new[]{"\"accent\":5","\"accent\":-1","\"accent\":1.0","\"spacing\":3","\"focus\":\"true\"",
                "\"startup_page\":\"审核中心\"","\"pinned_pages\":[\"工作台\",\"工作台\"]","\"pinned_pages\":[\"unknown\"]",
                "\"pinned_pages\":[\"工作台\",\"运行记录\",\"剪辑与投稿工具\",\"实际逐集进度\",\"环境与路径\",\"追番库\",\"后台渲染\"]",
                "\"extra\":true","\"show_news\":true,\"show_news\":false"}){
                Check(Call("set_desktop_preferences","{\"expected_version\":\""+next+"\","+patch+"}").State=="invalid",
                    "invalid preference patches are rejected without persistence: "+patch);
            }
            Check(Call("set_desktop_preferences","{}").State=="invalid"&&
                Call("set_desktop_preferences",JsonSerializer.Serialize(new{expected_version=next})).State=="invalid"&&
                Call("get_desktop_preferences","{\"extra\":1}").State=="invalid"&&
                Snapshot(Call("get_desktop_preferences")).GetProperty("expected_version").GetString()==next,
                "preference reads and writes reject empty changes, missing versions and extra fields without changing state");
            var native=Read<DeskOptions>(host,"desk") with{ShowStats=false};
            Check((bool)typeof(MainWindow).GetMethod("SaveDesk",Flags)!.Invoke(host,[native])!&&
                Call("set_desktop_preferences",JsonSerializer.Serialize(new{expected_version=next,show_status=false})).State=="stale",
                "changes made through native appearance controls invalidate an older MCP version");
            Check(!host.IsVisible&&remote.Requests==0&&remote.Writes==0&&ReferenceEquals(studio.Content,creator),
                "isolated navigation and appearance operations never show a login window or make account requests");
        }finally{
            creator?.EndSession();
            if(host is not null){host.AllowSessionExit();host.Close();}
            RuntimePaths.TestDirectory=previous;
        }
        return Task.CompletedTask;
    }
    sealed class NavigationNoNetwork:HttpMessageHandler {
        internal int Requests,Writes;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel){
            Requests++;if(request.Method!=HttpMethod.Get)Writes++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }
}
