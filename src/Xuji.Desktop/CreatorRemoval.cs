using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    internal static (string State,string Detail) RemovalReadback(ArchiveRemoval target,long uid,CreatorDirectory? data,
        DateTimeOffset since,bool visited){
        if(!visited)return ("未核实","未轮到本条，未执行操作。");
        if(data==null||uid<=0||uid!=target.Uid||data.Captured<since||data.Pages!=Math.Max(1,(data.Videos.Length+49)/50))
            return ("未核实","账号或目录未完整更新，请重新同步，不要重复删除。");
        var hits=data.Videos.Where(v=>v.Aid==target.Row.Aid||v.Bvid==target.Row.Bvid).Take(2).ToArray();
        if(hits.Length!=0){
            if(hits.Length!=1||hits[0].Aid!=target.Row.Aid||hits[0].Bvid!=target.Row.Bvid)
                return ("未核实","稿件编号冲突，请核对平台记录。");
            return ("未删","本次目录仍有该稿件，请查看创作中心结果，稍后同步。");
        }
        if(data.Seasons.Any(s=>!s.Complete||s.Count!=s.Members.Length||s.Members.Contains(target.Row.Aid??0)))
            return ("未核实","合集成员仍有该编号或未完整读取。");
        return ("回读成功","最新稿件目录和合集均未找到该编号，最终结果以创作中心为准。");
    }
    async Task RequestRemoval(NativeArchiveItem[] rows){
        if(closed||running!=null||controlling||slot!=null||CreatorProfile.Paused||client?.Account is not {} user){
            status.Text="请先停止自动投稿，等待同步完成，并确认账号已连接。";return;
        }
        var targets=rows.Select(row=>new ArchiveRemoval(user.Uid,row)).ToArray();
        if(!ArchiveRemoval.MatchesBatch(targets,user.Uid,client.Directory)){status.Text="选择重复或目录已变化，请重新同步后选稿。";return;}
        await Run(async ct=>{
            var preview=string.Join("\n\n",rows.Select((row,i)=>$"{i+1}. {row.Title}\n{row.Label} · {row.Bvid} · av{row.Aid} · {row.Membership}\n{row.Reason}"));
            string description=$"账号 {user.Name} · UID {user.Uid}\n锁定 {rows.Count(r=>r.State==-4)} · 退回 {rows.Count(r=>r.State==-2)} · 公开（含限流） {rows.Count(r=>r.State==0)} · 其他 {rows.Count(r=>r.State is not (-4 or -2 or 0))}\n删除不可撤销。本地原片和成片保留。\n\n{preview}";
            bool locked=ExactLockedBatch(targets,user.Uid,client.Directory);
            using var approval=await ReviewLockedAsync(description,targets.Length,ct,locked);
            if(approval.Mode==RemovalMode.Cancel){status.Text="已取消，未执行删除。";return;}
            ct.ThrowIfCancellationRequested();
            queue.BeginSync();
            var active=client;
            step=new("删除前复核账号目录");
            bool checking=true;
            string prefix=$"删除前复核 · 已选 {rows.Length} 条";
            status.Text=prefix+" · 正在核对账号…";
            var progress=new Progress<string>(text=>{
                if(checking&&!closed&&!ct.IsCancellationRequested&&running?.Token==ct&&ReferenceEquals(client,active))
                    status.Text=prefix+" · "+text;
            });
            CreatorDirectory fresh;
            try{fresh=await Task.Run(()=>active.Sync(progress,ct),ct);}
            finally{checking=false;}
            ct.ThrowIfCancellationRequested();
            if(!ReferenceEquals(active,client)||!ReferenceEquals(active.Directory,fresh)||
                !ArchiveRemoval.MatchesBatch(targets,active.Account?.Uid??0,fresh)){
                ShowData();status.Text="稿件信息已变化，已停止。请重新同步并选稿。";return;
            }
            await ExecuteLockedAsync(approval,targets,active,user,fresh,ct);
        });
    }
}

internal sealed partial class ArchiveRemovalWindow:UserControl,IDisposable {
    readonly TaskCompletionSource<bool> finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<bool> Finished=>finished.Task;
    public void Dispose(){
        if(disposed)return;
        disposed=true;browser.Dispose();finished.TrySetResult(false);
    }
    static string ProfileRoot=>RuntimePaths.TestDirectory is {} test?Path.Combine(test,"RemovalTest"):
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xuji","CreatorRemoval");
    static string SavedRoot=>Path.Combine(ProfileRoot,"Saved");
    const string ManagerConfirmation="manager-confirmed";
    internal static bool HasManagerProfile(long uid){
        if(uid<=0||!CreatorProfile.Exists||CreatorProfile.Paused)return false;
        var proof=Path.Combine(SavedRoot,uid.ToString(System.Globalization.CultureInfo.InvariantCulture),ManagerConfirmation);
        try{MediaEngine.RejectLinks(proof);return File.Exists(proof);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){return false;}
    }
    // A local marker is only a prerequisite. The official page still has to
    // identify the correct account and exact archive before each operation.
    static CoreWebView2CreationProperties ManagerBrowser(string profile,bool isPrivate=false){
        var cache=MediaLibraryPaths.PrepareFolder(Path.Combine(MediaLibraryPaths.WorkRoot,"网页缓存","稿件管理",
            isPrivate?"临时":"本机",Path.GetFileName(profile)));
        return new(){UserDataFolder=profile,IsInPrivateModeEnabled=isPrivate,
            AdditionalBrowserArguments=$"--disk-cache-dir=\"{cache}\" --disk-cache-size=33554432"};
    }
    internal static void ForgetSavedProfiles(){
        MediaEngine.RejectLinks(SavedRoot);
        if(!Directory.Exists(SavedRoot))return;
        // Only WebView2 data created for numeric accounts under this app's removal module.
        foreach(var path in Directory.GetDirectories(SavedRoot)){
            var name=Path.GetFileName(path);
            if(!name.All(char.IsAsciiDigit)||!long.TryParse(name,out var uid)||uid<=0)continue;
            MediaEngine.RejectLinks(path);
            Directory.Delete(path,true);
            if(Directory.Exists(path))throw new IOException("删除窗口登录未清除。");
        }
    }
    const string Page="https://member.bilibili.com/platform/upload-manager/article";
    readonly WebView2 browser=new();
    readonly TextBlock hint=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)};
    ManagerVerifier? manager;
    readonly Button checkManager=new(){Name="RecheckArchiveManager",Content="返回管理并核对",Margin=new Thickness(5),IsEnabled=false};
    readonly Button locate=new(){Content="查找并标出所选稿件",Margin=new Thickness(5)};
    readonly Button delete=new(){Content="打开平台删除确认…",Margin=new Thickness(5)};
    readonly ArchiveRemoval[] targets;
    internal string[] Notes {get;}
    readonly TextBlock caption=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)};
    readonly Button next=new(){Content="完成或跳过，下一条",Margin=new Thickness(5)};
    internal int Position {get;private set;}
    ArchiveRemoval target=>targets[Position];
    void ShowCurrent(){
        var row=target.Row;
        caption.Text=$"{Position+1} / {targets.Length} · {row.Label} · UID {target.Uid} · {row.Bvid} · av{row.Aid}\n{row.Title}";
        next.Visibility=Position+1<targets.Length?Visibility.Visible:Visibility.Collapsed;
        locate.IsEnabled=delete.IsEnabled=false;
    }
    bool disposed;
    public ArchiveRemovalWindow(ArchiveRemoval[] selected){
        Name="InlineArchiveRemoval";
        caption.FontSize=16;caption.FontWeight=FontWeights.SemiBold;
        hint.Foreground=CreatorVisual.Muted;hint.FontSize=13;
        delete.IsEnabledChanged+=(_,_)=>CreatorVisual.SetAction(delete,delete.IsEnabled,true);
        targets=selected;
        Notes=new string[selected.Length];
        HorizontalContentAlignment=HorizontalAlignment.Stretch;VerticalContentAlignment=VerticalAlignment.Stretch;
        var finish=new Button{Content="结束并回查全部",Margin=new Thickness(5)};
        finish.Click+=(_,_)=>finished.TrySetResult(true);
        ShowCurrent();
        next.IsEnabled=false;
        next.Click+=(_,_)=>{
            if(operating||Position+1>=targets.Length)return;
            next.IsEnabled=false;
            Position++;
            ShowCurrent();
            hint.Text="请重新查找并核对本条稿件。";
            try{browser.CoreWebView2.Navigate(Page);}
            catch{hint.Text="无法进入稿件管理，请结束并回查。";}
        };
        var head=CreatorVisual.Card(new StackPanel{Children={caption,new WrapPanel{Children={locate,delete,checkManager,next,finish}},hint}},8);
        head.Margin=new Thickness(10,8,10,8);
        DockPanel.SetDock(head,Dock.Top);
        Content=new DockPanel{Children={head,browser}};
        locate.IsEnabled=delete.IsEnabled=false;
        bool saved=CreatorProfile.Exists;
        hint.Text=(saved?"优先使用已保存的稿件管理登录。":"未启用保存登录，本次结束后不保留。")+
            "若平台要求授权，请在此页完成。账号不符或稿件受保护时停止。";
        checkManager.Click+=async(_,_)=>{
            if(operating||disposed||manager==null)return;
            locate.IsEnabled=delete.IsEnabled=false;
            await manager.CheckAsync(true);
        };
        locate.Click+=async(_,_)=>await Operate(false);
        delete.Click+=async(_,_)=>await Operate(true);
        bool started=false;
        Loaded+=async(_,_)=>{
            if(disposed||started)return;started=true;
            try{
                var folder=Path.Combine(saved?SavedRoot:Path.Combine(ProfileRoot,"Private"),
                    target.Uid.ToString(System.Globalization.CultureInfo.InvariantCulture));
                MediaEngine.RejectLinks(folder);
                browser.CreationProperties=ManagerBrowser(folder,!saved);
                await browser.EnsureCoreWebView2Async();
                if(disposed)return;
                var core=browser.CoreWebView2;
                manager=new ManagerVerifier(browser,target.Uid,saved,()=>!disposed,state=>{
                    if(disposed)return;
                    checkManager.IsEnabled=!operating;
                    locate.IsEnabled=!operating&&state==ManagerAccess.Confirmed;
                    next.IsEnabled=!operating;
                    delete.IsEnabled=false;
                    hint.Text=ManagerNotice(state);
                });
                core.NavigationStarting+=(_,_)=>{locate.IsEnabled=delete.IsEnabled=false;};
                manager.Attach();
            }catch{hint.Text="创作中心未能加载，请检查 WebView2 后重试。";}
        };
    }
    bool operating;
    // The only platform action this script can request is opening the selected
    // card's official menu entry. The user confirms inside the official page.
    internal static string ManualRemovalScript(ArchiveRemoval item,bool open,string operation){
        var row=item.Row;
        if(item.Uid is <=0 or >9007199254740991||row.Aid is not (>0 and <=9007199254740991)||
            row.Bvid is not {Length:12}||!row.Bvid.StartsWith("BV",StringComparison.Ordinal)||!row.Bvid.All(char.IsAsciiLetterOrDigit)||
            row.State==null||string.IsNullOrWhiteSpace(row.Title)||row.Title.Any(char.IsControl))
            throw new InvalidDataException("稿件身份不完整，请重新同步。");
        return $$$"""
        (()=>{
          const page=()=>location.origin==='https://member.bilibili.com'&&location.pathname==='/platform/upload-manager/article';
          if(!page())return;
          const uid={{{item.Uid}}},aid={{{row.Aid}}},expected={{{JsonSerializer.Serialize(row.Bvid)}}},title={{{JsonSerializer.Serialize(row.Title)}}};
          const open={{{JsonSerializer.Serialize(open)}}},status={{{row.State}}},limited={{{JsonSerializer.Serialize(NativeReview.TrafficAffected(row.State.Value,row.Reason))}}};
          const state=window.xujiRemoval={id:{{{JsonSerializer.Serialize(operation)}}},result:'pending'},deadline=performance.now()+9000;
          const valid=()=>page()&&state===window.xujiRemoval&&performance.now()<deadline;
          const visible=e=>{
            if(!e?.isConnected||!e.getClientRects().length)return false;
            const style=getComputedStyle(e);
            return style.display!=='none'&&style.visibility==='visible'&&Number(style.opacity)>0;
          };
          const enabled=e=>visible(e)&&!e.disabled&&e.getAttribute('aria-disabled')!=='true'&&
            !String(e.className).includes('disabled')&&getComputedStyle(e).pointerEvents!=='none';
          const all=(root,q)=>Array.from(root.querySelectorAll(q));
          const warning=/验证|访问受限|操作受限|操作频繁|请稍后|稍后再试|登录失效|请先登录|不可删除|暂不支持|无法删除|不允许删除|禁止删除|不能删除|删除失败|无权限|没有权限|封禁|拒绝/;
          const blocked=()=>all(document,'[role="alert"],.bcc-message,.bcc-toast,[class*="verify"]').some(e=>visible(e)&&warning.test(e.innerText))||
            all(document,'[role="dialog"],dialog[open],.bcc-dialog,[class*="dialog__wrap"],.del-wrp').some(visible);
          const links=c=>all(c,'a[href*="/video/BV"]').filter(a=>a.protocol==='https:'&&
            ['www.bilibili.com','bilibili.com'].includes(a.hostname)).map(a=>a.pathname.split('/')[2]);
          const find=()=>all(document,'.article-card').filter(c=>visible(c)&&links(c).includes(expected));
          function problem(card){
            if(!valid())return 'expired';
            if(blocked())return 'restricted';
            const hits=find();
            if(hits.length!==1||hits[0]!==card||links(card).some(id=>id!==expected))return 'identity';
            const id=card.getAttribute('data-aid');
            if(id!==null&&id!==String(aid))return 'identity';
            if(!all(card,'[class*="title"]').some(h=>visible(h)&&h.textContent.trim()===title))return 'title';
            const lines=card.innerText.split(/\r?\n/).map(t=>t.trim().replace(/。$/,'')).filter(t=>t!==title);
            if(lines.some(t=>warning.test(t)))return 'restricted';
            const locked=lines.some(t=>/^(?:稿件)?(?:已被|被|已)?锁定$/.test(t));
            const returned=lines.some(t=>/^(?:(?:稿件|审核)?(?:已被|被|已)?退回(?:仅自见)?|审核未通过)$/.test(t));
            const affected=lines.some(t=>/流量受(?:到)?影响|限流/.test(t));
            const published=lines.some(t=>/^(?:已公开|公开|已发布|(?:已)?开放浏览)$/.test(t));
            if(status===-4&&(!locked||returned||affected||published||
               lines.some(t=>/解锁|解除锁定|未锁定|已恢复|审核中|转码中|处理中|待发布|仅自见|已通过/.test(t))))return 'lock';
            if(status!==-4&&locked||status===-2&&(!returned||affected||published)||status!==-2&&returned||
               status===0&&limited!==affected||status!==0&&affected)return 'state';
            return '';
          }
          async function sameAccount(){
            const response=await fetch('https://api.bilibili.com/x/web-interface/nav',{credentials:'include',cache:'no-store',redirect:'error'});
            const data=response.ok?await response.json():null;
            return data?.code===0&&data.data?.isLogin===true&&data.data.mid===uid;
          }
          const pause=ms=>new Promise(done=>setTimeout(done,ms));
          async function check(){
            if(blocked())return 'restricted';
            if(!await sameAccount())return 'account';
            if(!valid()||blocked())return 'restricted';
            if(!open&&!find().length&&[ -4,-2 ].includes(status)){
              const tabs=all(document,'.txt-item').filter(e=>enabled(e)&&e.innerText.replace(/\s/g,'').replace(/[0-9]+$/,'')==='未通过');
              if(tabs.length===1){tabs[0].click();await pause(600);}
            }
            if(!open&&valid()&&!blocked()&&!find().length){
              const inputs=all(document,'input').filter(e=>enabled(e)&&e.placeholder?.includes('搜索稿件'));
              if(inputs.length===1){
                const input=inputs[0];
                Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(input,title.slice(0,80));
                input.dispatchEvent(new Event('input',{bubbles:true}));
                for(const type of ['keydown','keyup'])input.dispatchEvent(new KeyboardEvent(type,{key:'Enter',code:'Enter',keyCode:13,bubbles:true}));
                for(let n=0;n<16&&valid()&&!blocked()&&!find().length;n++)await pause(250);
              }
            }
            const card=find()[0],error=problem(card);
            if(error)return error;
            card.scrollIntoView({block:'center'});card.style.outline='3px solid #5158D6';
            if(!open)return 'found';
            const menu=all(card,'.more-btn').filter(enabled);
            if(menu.length!==1)return 'menu';
            for(const type of ['mouseover','mouseenter'])menu[0].dispatchEvent(new MouseEvent(type,{bubbles:true}));
            await pause(450);
            if(!await sameAccount())return 'account';
            const changed=problem(card);
            if(changed)return changed;
            const entries=all(card,'.select-box .option-footer').filter(e=>visible(e)&&e.innerText.trim()==='删除稿件');
            if(entries.length!==1||!enabled(entries[0]))return 'menu';
            entries[0].click();
            return 'opened';
          }
          check().then(result=>state.result=result).catch(()=>state.result='failed');
        })()
        """;
    }
    internal static string ManualNotice(string? outcome)=>outcome switch{
        "found"=>"已核对账号、标题和 BVID。请再次核对标出行的状态，再打开平台删除确认。",
        "opened"=>"请核对官方弹窗并逐条确认。等平台返回结果后再切换下一条或结束回查。",
        "lock"=>"未能确认此稿仍处于锁定状态，或出现其他状态。本条已停止。",
        "state"=>"稿件状态与目录不符，本条已停止。请结束并重新同步。",
        "title"=>"平台标题与所选稿件不一致，本条已停止。",
        "account"=>"未登录同一账号或账号已变化，本条已停止。请核对当前账号。",
        "identity"=>"稿件编号未唯一匹配，本条已停止。请检查页面筛选与稿件编号。",
        "restricted"=>"平台有验证、限制或未完成的弹窗，本条已停止。请按官方页面提示处理。",
        "menu"=>"平台未提供唯一可用的删除入口，本条已停止。请查看平台限制。",
        "expired"=>"页面已变化或核对已超时，本条已停止。",
        _=>"未能核对平台页面，本条已停止。请结束并回查。"
    };
    async Task Operate(bool open){
        if(operating||disposed||manager?.Verified!=true)return;
        operating=true;
        checkManager.IsEnabled=next.IsEnabled=locate.IsEnabled=delete.IsEnabled=false;
        try{
            if(browser.Source?.GetLeftPart(UriPartial.Path)!=Page){
                browser.CoreWebView2.Navigate(Page);hint.Text="返回稿件管理后请重新查找。";return;
            }
            hint.Text="正在核对账号、稿件编号、标题和平台状态…";
            string id=Guid.NewGuid().ToString("N");
            await browser.ExecuteScriptAsync(ManualRemovalScript(target,open,id));
            string? outcome=null;
            for(int i=0;i<50&&!disposed;i++){
                await Task.Delay(200);
                if(disposed)return;
                outcome=JsonSerializer.Deserialize<string>(await browser.ExecuteScriptAsync(
                    $"window.xujiRemoval?.id==='{id}'?window.xujiRemoval.result:null"));
                if(outcome!="pending")break;
            }
            if(disposed)return;
            if(outcome=="pending")outcome="expired";
            if(outcome=="account"&&manager!=null)await manager.CheckAsync(false);
            bool found=outcome=="found"&&!open&&manager?.Verified==true;
            delete.IsEnabled=found;
            hint.Text=ManualNotice(outcome);
            Notes[Position]=found?"":outcome=="opened"?"已打开平台确认入口。":hint.Text;
        }catch(Exception ex)when(ex is not OutOfMemoryException){
            hint.Text=Notes[Position]=ex is InvalidDataException?ex.Message:ManualNotice(null);
        }finally{
            operating=false;checkManager.IsEnabled=next.IsEnabled=!disposed;
            locate.IsEnabled=!disposed&&manager?.Verified==true;
        }
    }
}
