using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed partial class ArchiveRemovalWindow {
    const string ManualHint="请停止自动投稿后，在“稿件与合集 → 全部稿件”按编号核对旧稿。可按 Ctrl 多选，点“删除所选稿件”或“批量删除”逐条处理。";
    static InvalidDataException Pending(string reason)=>new(reason+ManualHint);

    internal static bool CanMatch(ArchiveRemoval target){
        var row=target.Row;
        if(target.Uid is <=0 or >9007199254740991||row.Aid is not (>0 and <=9007199254740991)||
            row.Uncertain||row.PossibleGap&&row.State!=0||row.Bvid is not {Length:12}||!row.Bvid.StartsWith("BV",StringComparison.Ordinal)||
            !row.Bvid.All(char.IsAsciiLetterOrDigit)||string.IsNullOrWhiteSpace(row.Title)||row.Title.Length>1024||
            row.Title.Any(char.IsControl)||string.IsNullOrWhiteSpace(row.Reason))return false;
        if(row.State==0)return NativeTrafficEdit.Allowed(new(row.Aid.Value,row.Bvid,row.Title,0,row.Reason));
        return row.State is -2 or -4&&NativeRepairPlan.KnownReason(new(row.Aid.Value,row.Bvid,row.Title,row.State.Value,row.Reason));
    }

    internal static async Task RemoveMatchedAsync(CreatorWorkspace owner,ArchiveRemoval target,Action guard,CancellationToken ct){
        if(!owner.Dispatcher.CheckAccess()){
            await owner.Dispatcher.InvokeAsync(()=>RemoveMatchedAsync(owner,target,guard,ct)).Task.Unwrap();
            return;
        }
        ct.ThrowIfCancellationRequested();guard();
        if(!owner.IsLoaded||!CanMatch(target))throw Pending("旧稿身份或状态未核实。");
        string profile=Path.Combine(SavedRoot,target.Uid.ToString(System.Globalization.CultureInfo.InvariantCulture));
        MediaEngine.RejectLinks(profile);
        if(!CreatorProfile.Exists||CreatorProfile.Paused||!Directory.Exists(profile))
            throw Pending("没有本账号的独立创作中心登录。");

        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(TimeSpan.FromSeconds(48));
        var token=stop.Token;
        using var view=new WebView2{IsHitTestVisible=false,Focusable=false,
            CreationProperties=ManagerBrowser(profile)};
        var cancel=new Button{Content="停止并转人工核对",Margin=new Thickness(6),Padding=new Thickness(8,4,8,4)};
        var text=new TextBlock{Margin=new Thickness(8),TextWrapping=TextWrapping.Wrap,
            Text=$"仅核对旧稿 · UID {target.Uid} · {target.Row.Bvid} · {target.Row.Title} · {target.Row.Label}"};
        DockPanel.SetDock(cancel,Dock.Right);
        var head=new DockPanel{Children={cancel,text}};
        DockPanel.SetDock(head,Dock.Top);
        var host=new DockPanel{Children={head,view}};
        cancel.Click+=(_,_)=>stop.Cancel();
        bool changed=false;
        void Guard(){
            token.ThrowIfCancellationRequested();guard();
            if(changed||!owner.IsLoaded||!host.IsLoaded||!CreatorProfile.Exists||CreatorProfile.Paused||
                view.Source?.GetLeftPart(UriPartial.Path)!=Page)throw Pending("创作中心页面或账号已变化。");
        }
        try{
            await owner.InlineAsync(host,async ()=>{
            await view.EnsureCoreWebView2Async().WaitAsync(token);
            var core=view.CoreWebView2;
            var loaded=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NewWindowRequested+=(_,e)=>{e.Handled=true;changed=true;};
            core.NavigationStarting+=(_,e)=>{
                if(loaded.Task.IsCompleted||!Uri.TryCreate(e.Uri,UriKind.Absolute,out var uri)||uri.UserInfo!=""||
                    uri.GetLeftPart(UriPartial.Path)!=Page){
                    e.Cancel=true;changed=true;loaded.TrySetResult(false);
                }
            };
            core.NavigationCompleted+=(_,e)=>loaded.TrySetResult(e.IsSuccess);
            core.Navigate(Page);
            if(!await loaded.Task.WaitAsync(token))throw Pending("独立登录未就绪或页面需要人工操作。");
            string key="xuji_cleanup_"+Guid.NewGuid().ToString("N");
            async Task<string> Invoke(string phase){
                token.ThrowIfCancellationRequested();
                if(changed||view.Source?.GetLeftPart(UriPartial.Path)!=Page)return "blocked";
                var response=await view.ExecuteScriptAsync(MatchedPageScript(target,key,phase)).WaitAsync(token);
                return JsonSerializer.Deserialize<string>(response)??"blocked";
            }
            await RunMatchedPageAsync(Invoke,Guard,token);
            return true;
            },ct);
        }catch(OperationCanceledException)when(!ct.IsCancellationRequested){
            throw Pending("已停止或页面等待超时。");
        }catch(Exception e)when(e is System.Runtime.InteropServices.COMException or JsonException){
            throw Pending("创作中心页面状态无法核对。");
        }
    }

    // No asynchronous script can click anything. Each write is a single synchronous
    // page action dispatched only after the application and page have rechecked it.
    internal static async Task RunMatchedPageAsync(Func<string,Task<string>> invoke,Action guard,CancellationToken ct){
        async Task Step(string phase,int polls=1){
            ct.ThrowIfCancellationRequested();guard();
            for(int i=0;i<polls;i++){
                ct.ThrowIfCancellationRequested();
                string result=await invoke(phase);
                ct.ThrowIfCancellationRequested();
                if(result=="ok")return;
                if(result!="wait")break;
                await Task.Delay(180,ct);
            }
            throw Pending("独立账号、稿件或操作入口未唯一核实，或平台要求验证、限制操作。");
        }
        await Step("start");
        await Step("checkPage",32);
        await Step("find",44);
        await Step("checkOpen",32);
        await Step("open");
        await Step("dialog",24);
        await Step("checkConfirm",32);
        await Step("confirm");
        await Step("result",30);
        ct.ThrowIfCancellationRequested();guard();
    }

    const string ManagerIdentity="""
        if(!s.reading){
          s.reading=true;
          fetch('https://api.bilibili.com/x/web-interface/nav',{credentials:'include',cache:'no-store',redirect:'error'})
            .then(r=>r.ok?r.json():null).then(r=>{
              s.same=r?.code===0&&r.data?.isLogin===true&&r.data.mid===uid;
              s.checked=performance.now();
            }).catch(()=>s.same=false);
          return 'wait';
        }
        if(s.same===undefined)return 'wait';
        if(s.same!==true)return 'blocked';
        s.reading=false;delete s.same;
        """;

    internal static string MatchedPageScript(ArchiveRemoval target,string key,string phase,bool edit=false){
        if(!CanMatch(target)||edit&&target.Row.State!=0)throw Pending("旧稿身份不完整。");
        return $$$"""
            (()=>{
              'use strict';
              const key={{{JsonSerializer.Serialize(key)}}}, phase={{{JsonSerializer.Serialize(phase)}}};
              const edit={{{JsonSerializer.Serialize(edit)}}};
              const reason={{{JsonSerializer.Serialize(target.Row.Reason.Split(" · ",2,StringSplitOptions.TrimEntries)[0].TrimEnd('。'))}}};
              const uid={{{target.Uid}}}, expected={{{JsonSerializer.Serialize(target.Row.Bvid)}}},
                    title={{{JsonSerializer.Serialize(target.Row.Title)}}}, status={{{target.Row.State}}};
              if(location.origin!=='https://member.bilibili.com'||location.pathname!=='/platform/upload-manager/article')return 'blocked';
              const all=(root,q)=>Array.from(root.querySelectorAll(q));
              const visible=e=>{
                if(!e||!e.isConnected||!e.getClientRects().length)return false;
                const c=getComputedStyle(e);
                return c.display!=='none'&&c.visibility==='visible'&&Number(c.opacity)>0;
              };
              const active=e=>visible(e)&&!e.disabled&&e.getAttribute('aria-disabled')!=='true'&&
                !String(e.className).includes('disabled')&&getComputedStyle(e).pointerEvents!=='none';
              const now=performance.now(), words=e=>e.innerText.trim();
              const warning=/验证|访问受限|操作受限|操作频繁|稍后再试|登录失效|请先登录|暂不支持|不可删除|无法删除|删除失败|拒绝|请填写|不可修改|无权限|申诉|封禁|版权争议|侵权|投诉/;
              if(all(document,'[role="alert"],.bcc-message,.bcc-toast,[class*="verify"]').some(e=>visible(e)&&warning.test(words(e))))return 'blocked';
              const dialogs=()=>all(document,'[role="dialog"],dialog[open],.bcc-dialog,[class*="dialog__wrap"],.del-wrp,.del-title')
                .filter(visible).filter((e,i,a)=>!a.some(x=>x!==e&&x.contains(e)));
              if(phase==='start'){
                if(window[key]||dialogs().length)return 'blocked';
                window[key]={step:'checkPage',started:now};
                return 'ok';
              }
              const s=window[key];
              if(!s||s.step!==phase||now-s.started>45000)return 'blocked';
              const next=step=>{s.step=step;return 'ok';};
              if(phase==='checkPage'||phase==='checkOpen'||phase==='checkConfirm'){
                {{{ManagerIdentity}}}
                return next(phase==='checkPage'?'find':phase==='checkOpen'?'open':'confirm');
              }
              const codes=card=>all(card,'a[href*="/video/BV"]').filter(a=>a.protocol==='https:'&&
                (a.hostname==='www.bilibili.com'||a.hostname==='bilibili.com')).map(a=>a.pathname.split('/')[2]);
              const matches=()=>all(document,'.article-card').filter(e=>visible(e)&&codes(e).includes(expected));
              function exact(card){
                if(!visible(card)||codes(card).some(id=>id!==expected))return false;
                const heads=all(card,'[class*="title"]').filter(visible);
                if(!heads.some(h=>h.textContent.trim()===title))return false;
                const lines=words(card).split(/\r?\n/).map(t=>t.trim().replace(/。$/,'')).filter(t=>t!==title);
                if(lines.some(t=>warning.test(t)))return false;
                const locked=lines.some(x=>/^(?:稿件)?(?:已被|被|已)?锁定$/.test(x));
                const rejected=lines.some(x=>/^(?:(?:稿件|审核)?(?:已被|被|已)?退回(?:仅自见)?|审核未通过)$/.test(x));
                const restricted=lines.includes('稿件流量受影响')||lines.includes('稿件流量受到影响');
                if(lines.some(x=>/^(?:审核中|转码中|处理中|待发布|已恢复)$/.test(x)))return false;
                if(status===0)return restricted&&lines.includes(reason)&&!locked&&!rejected&&!lines.some(x=>x.includes('解除')||x.includes('已恢复'));
                if(restricted||lines.some(x=>/^(已公开|公开|已发布|开放浏览)$/.test(x)))return false;
                return status===-4?locked&&!rejected:status===-2&&rejected&&!locked;
              }
              const unique=()=>{
                const hits=matches();
                return hits.length===1&&hits[0]===s.card&&exact(s.card);
              };
              const actions=card=>all(card,'.meta-view a,.meta-view button,.meta-view span,.select-box .option-footer,[class*="edit-btn"]')
                .filter(e=>visible(e)&&(edit?['编辑','编辑稿件']:['删除','删除稿件']).includes(words(e)))
                .filter((e,i,a)=>!a.some(x=>e!==x&&e.contains(x)));
              if(phase==='find'){
                if(dialogs().length)return 'blocked';
                const hits=matches();
                if(hits.length>1)return 'blocked';
                if(hits.length===0){
                  const filter=status===0?'已发布':'未通过';
                  const tabs=all(document,'.txt-item').filter(x=>active(x)&&words(x).replace(/\s/g,'').replace(/[0-9]+$/,'')===filter);
                  if(tabs.length>1)return 'blocked';
                  if(!s.filter&&tabs.length===1){s.filter=true;s.click=now;tabs[0].click();return 'wait';}
                  if(!s.searched&&now-(s.click??s.started)>850){
                    const fields=all(document,'input').filter(x=>active(x)&&x.placeholder.includes('搜索稿件'));
                    if(fields.length!==1)return 'wait';
                    const field=fields[0];
                    s.searched=true;
                    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(field,title.slice(0,80));
                    field.dispatchEvent(new Event('input',{bubbles:true}));
                    for(const type of ['keydown','keyup'])field.dispatchEvent(new KeyboardEvent(type,{key:'Enter',code:'Enter',keyCode:13,bubbles:true}));
                  }
                  return 'wait';
                }
                const card=hits[0];
                if(!exact(card)||s.card&&s.card!==card)return 'blocked';
                s.card=card;card.scrollIntoView({block:'center'});
                const buttons=actions(card);
                if(buttons.length===0){
                  if(edit&&all(card,'.feature-tip,.edit-tip,[role="status"]').some(e=>visible(e)&&words(e)==='暂未提供稿件编辑功能'))return 'unavailable';
                  const menus=all(card,'.more-btn').filter(active);
                  if(menus.length!==1)return 'blocked';
                  if(!s.hover){
                    s.hover=true;
                    for(const type of ['mouseover','mouseenter'])menus[0].dispatchEvent(new MouseEvent(type,{bubbles:true}));
                  }
                  return 'wait';
                }
                if(buttons.length!==1||!active(buttons[0]))return 'blocked';
                s.entry=buttons[0];
                return next('checkOpen');
              }
              if(phase==='open'){
                const items=actions(s.card);
                if(now-s.checked>3500||dialogs().length||!unique()||!active(s.entry)||
                   items.length!==1||items[0]!==s.entry)return 'blocked';
                s.step=edit?'editing':'dialog';s.entry.click();return 'ok';
              }
              if(phase==='result'){
                if(dialogs().some(e=>warning.test(words(e))||all(e,'input,iframe,canvas,textarea').some(visible)))return 'blocked';
                return now-s.sent>1000&&!dialogs().length?next('finished'):'wait';
              }
              if(phase!=='dialog'&&phase!=='confirm'||!unique())return 'blocked';
              const windows=dialogs();
              if(!windows.length&&phase==='dialog')return 'wait';
              if(windows.length!==1)return 'blocked';
              const modal=windows[0], text=words(modal), ids=text.match(/BV[a-zA-Z0-9]{10}/g)??[];
              if(warning.test(text)||all(modal,'input,iframe,canvas,textarea').some(visible)||
                 !/删除稿件|删除该稿件|删除此稿件|确定删除|确认删除/.test(text)||
                 ids.some(id=>id!==expected)||!s.card.contains(modal)&&!ids.includes(expected))return 'blocked';
              const buttons=all(modal,'button,.bcc-button,[role="button"]').filter(e=>visible(e)&&
                /^(?:删除|确认删除|确定删除|确定)$/.test(words(e)));
              if(buttons.length!==1||!active(buttons[0]))return 'blocked';
              if(phase==='dialog'){s.modal=modal;s.button=buttons[0];return next('checkConfirm');}
              if(now-s.checked>3500||modal!==s.modal||s.button!==buttons[0])return 'blocked';
              s.step='result';s.sent=now;s.button.click();return 'ok';
            })()
            """;
    }
}
