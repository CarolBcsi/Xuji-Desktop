using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    Button NativeDirectoryButton(){
        nativeDirectoryLink.Name="BrowseNativeDirectory";
        nativeDirectoryLink.ToolTip="使用同一投稿账号核对已同步目录，在本机查看稿件与合集。编辑和删除权限由平台决定。";
        ToolTipService.SetShowOnDisabled(nativeDirectoryLink,true);
        nativeDirectoryLink.Click+=(_,_)=>BrowseDirectory(false,"全部状态");
        return nativeDirectoryLink;
    }
}

internal sealed partial class ArchiveRemovalWindow {
    internal static bool EditorAddress(Uri? uri,ArchiveRemoval target){
        if(uri==null||!uri.IsAbsoluteUri||uri.Scheme!="https"||uri.Host!="member.bilibili.com"||!uri.IsDefaultPort||
            uri.UserInfo!=""||uri.Fragment!=""||uri.AbsolutePath is not ("/platform/upload/video/frame" or "/platform/upload/video/edit")||
            target.Row.State!=0||!CanMatch(target))return false;
        var query=System.Web.HttpUtility.ParseQueryString(uri.Query);
        if(query.AllKeys.Any(k=>k==null||k is "id" or "archive_id" or "archiveId" or "aid[]" or "bvid[]"))return false;
        var aid=query.GetValues("aid");var bv=query.GetValues("bvid");
        return (aid!=null||bv!=null)&&(aid==null||aid.Length==1&&aid[0]==target.Row.Aid!.Value.ToString(CultureInfo.InvariantCulture))&&
            (bv==null||bv.Length==1&&bv[0]==target.Row.Bvid);
    }

    internal static async Task<NativeEditOutcome> RunWebRevisionAsync(Func<string,Task<string>> invoke,Action guard,CancellationToken ct){
        bool transfer=false;
        foreach(string step in new[]{"start","checkPage","find","checkOpen","open","editor","checkFile",
            "replace","select","file","checkTransfer","transfer","upload","checkSubmit","submit","receipt"}){
            int polls=step switch{
                "start" or "open" or "replace" or "transfer" or "submit"=>1,
                "upload"=>3600,"editor"=>90,"receipt"=>80,_=>40
            };
            string state="wait";
            for(int i=0;i<polls&&state=="wait";i++){
                ct.ThrowIfCancellationRequested();
                if(i==0||step=="upload"&&i%10==0)guard();
                ct.ThrowIfCancellationRequested();
                if(step=="transfer")transfer=true;
                try{state=await invoke(step);}
                catch(Exception e)when(e is TimeoutException or JsonException or System.Runtime.InteropServices.COMException){
                    return transfer?NativeEditOutcome.Unconfirmed:NativeEditOutcome.NeedsAttention;
                }
                ct.ThrowIfCancellationRequested();
                if(state=="wait")await Task.Delay(step=="upload"?1000:200,ct);
            }
            if(state=="ok")continue;
            if(!transfer&&state=="unavailable"&&step is "find" or "editor")return NativeEditOutcome.Unavailable;
            return transfer?NativeEditOutcome.Unconfirmed:NativeEditOutcome.NeedsAttention;
        }
        guard();ct.ThrowIfCancellationRequested();
        return NativeEditOutcome.Submitted;
    }
    internal static async Task<NativeEditOutcome> ReplaceMatchedAsync(CreatorWorkspace owner,ArchiveRemoval target,string file,
        Action guard,CancellationToken ct){
        if(!owner.Dispatcher.CheckAccess())
            return await owner.Dispatcher.InvokeAsync(()=>ReplaceMatchedAsync(owner,target,file,guard,ct)).Task.Unwrap();
        ct.ThrowIfCancellationRequested();guard();
        if(!owner.IsLoaded||target.Row.State!=0||!CanMatch(target)||!CreatorProfile.Exists||CreatorProfile.Paused)
            return NativeEditOutcome.NeedsAttention;
        string profile=Path.Combine(SavedRoot,target.Uid.ToString(CultureInfo.InvariantCulture));
        MediaEngine.RejectLinks(profile);
        if(!Directory.Exists(profile)||!Path.IsPathFullyQualified(file)||
            ShelfFiles.Sample(Path.GetDirectoryName(file)!,Path.GetFileName(file))!=file)return NativeEditOutcome.NeedsAttention;
        using var pinned=File.OpenRead(file);
        if(pinned.Length<1||pinned.Length>9007199254740991)return NativeEditOutcome.NeedsAttention;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(TimeSpan.FromMinutes(62));
        var token=stop.Token;
        using var view=new WebView2{IsHitTestVisible=false,Focusable=false,
            CreationProperties=ManagerBrowser(profile)};
        var cancel=new Button{Content="停止并转人工核对",Margin=new Thickness(6),Padding=new Thickness(8,4,8,4)};
        var text=new TextBlock{Margin=new Thickness(8),TextWrapping=TextWrapping.Wrap,
            Text=$"正在核对限流原稿 · {target.Row.Title} · {target.Row.Bvid} · UID {target.Uid}"};
        DockPanel.SetDock(cancel,Dock.Right);
        var head=new DockPanel{Children={cancel,text}};
        DockPanel.SetDock(head,Dock.Top);
        var host=new DockPanel{Children={head,view}};
        cancel.Click+=(_,_)=>stop.Cancel();
        bool edit=false,changed=false,started=false;
        void Guard(){
            token.ThrowIfCancellationRequested();guard();
            if(!owner.IsLoaded||!host.IsLoaded||!CreatorProfile.Exists||CreatorProfile.Paused)
                throw new InvalidDataException("稿件编辑授权已变化，停止操作。");
        }
        try{
            return await owner.InlineAsync(host,async ()=>{
            await view.EnsureCoreWebView2Async().WaitAsync(token);
            var core=view.CoreWebView2;
            var loaded=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NewWindowRequested+=(_,e)=>{
                e.Handled=true;
                if(edit&&!started&&Uri.TryCreate(e.Uri,UriKind.Absolute,out var address)&&EditorAddress(address,target))
                    core.Navigate(address.AbsoluteUri);
                else changed=true;
            };
            core.NavigationStarting+=(_,e)=>{
                if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var uri)||uri.UserInfo!=""||
                    (edit?!EditorAddress(uri,target):uri.GetLeftPart(UriPartial.Path)!=Page)){
                    e.Cancel=true;changed=true;loaded.TrySetResult(false);
                }
            };
            core.NavigationCompleted+=(_,e)=>loaded.TrySetResult(e.IsSuccess);
            core.Navigate(Page);
            if(!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(30),token))return NativeEditOutcome.NeedsAttention;
            string key="xuji_edit_"+Guid.NewGuid().ToString("N");
            async Task<string> Invoke(string phase){
                token.ThrowIfCancellationRequested();
                if(changed)return started?"unknown":"blocked";
                if(!edit){
                    if(view.Source?.GetLeftPart(UriPartial.Path)!=Page)return "blocked";
                    if(phase=="open")edit=true;
                    var script=MatchedPageScript(target,key,phase,true);
                    var raw=await view.ExecuteScriptAsync(script).WaitAsync(token);
                    return JsonSerializer.Deserialize<string>(raw)??(phase=="open"&&EditorAddress(view.Source,target)?"ok":"blocked");
                }
                if(!EditorAddress(view.Source,target))return phase=="editor"?"wait":started?"unknown":"blocked";
                if(phase=="transfer"){
                    started=true;
                    text.Text=$"正在更换视频 · {target.Row.Title} · {Path.GetFileName(file)}";
                }
                if(phase=="submit")text.Text=$"{target.Row.Title} · 上传完成，核对原稿后提交审核 · {target.Row.Bvid}";
                var response=await view.ExecuteScriptAsync(EditorScript(target,key,phase,Path.GetFileName(file),pinned.Length)).WaitAsync(token);
                var state=JsonSerializer.Deserialize<string>(response)??"unknown";
                if(phase=="select"&&state=="ok"){
                    Guard();
                    // Expose just the single pinned file, read-only, to the checked editor.
                    var handle=core.Environment.CreateWebFileSystemFileHandle(file,CoreWebView2FileSystemHandlePermission.ReadOnly);
                    if(changed||!EditorAddress(view.Source,target)||!EditorAddress(new Uri(core.Source),target))return "blocked";
                    core.PostWebMessageAsJson(JsonSerializer.Serialize(key),[handle]);
                }
                return state;
            }
            return await RunWebRevisionAsync(Invoke,Guard,token);
            },ct);
        }catch(OperationCanceledException)when(!ct.IsCancellationRequested){
            return started?NativeEditOutcome.Unconfirmed:NativeEditOutcome.NeedsAttention;
        }catch(Exception error)when(error is TimeoutException or NotImplementedException or System.Runtime.InteropServices.COMException){
            return started?NativeEditOutcome.Unconfirmed:NativeEditOutcome.NeedsAttention;
        }
    }

    internal static string EditorScript(ArchiveRemoval target,string key,string phase,string name,long bytes){
        if(target.Row.State!=0||!CanMatch(target)||bytes<=0||name!=Path.GetFileName(name)||
            !name.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("原稿或修订成片不符。");
        return $$$"""
            (()=>{
              'use strict';
              const key={{{JsonSerializer.Serialize(key)}}},phase={{{JsonSerializer.Serialize(phase)}}};
              const uid={{{target.Uid}}},aid={{{JsonSerializer.Serialize(target.Row.Aid!.Value.ToString(CultureInfo.InvariantCulture))}}},
                    expected={{{JsonSerializer.Serialize(target.Row.Bvid)}}},title={{{JsonSerializer.Serialize(target.Row.Title)}}},
                    name={{{JsonSerializer.Serialize(name)}}},bytes={{{bytes}}};
              const params=new URLSearchParams(location.search),aids=params.getAll('aid'),bvs=params.getAll('bvid');
              if(location.origin!=='https://member.bilibili.com'||location.hash||!['/platform/upload/video/frame','/platform/upload/video/edit'].includes(location.pathname)||
                 ['id','archive_id','archiveId','aid[]','bvid[]'].some(key=>params.has(key))||
                 !aids.length&&!bvs.length||aids.length>1||bvs.length>1||aids.length&&aids[0]!==aid||bvs.length&&bvs[0]!==expected)return 'blocked';
              const all=(root,q)=>Array.from(root.querySelectorAll(q));
              const visible=e=>{
                if(!e||!e.isConnected||!e.getClientRects().length)return false;
                const c=getComputedStyle(e);
                return c.display!=='none'&&c.visibility==='visible'&&Number(c.opacity)>0;
              };
              const active=e=>visible(e)&&!e.disabled&&e.getAttribute('aria-disabled')!=='true'&&
                !String(e.className).includes('disabled')&&getComputedStyle(e).pointerEvents!=='none';
              const words=e=>e.innerText.trim(),now=performance.now();
              const warning=/验证|验证码|访问受限|操作受限|操作频繁|稍后再试|请先登录|登录失效|禁止|上传失败|提交失败|拒绝|无权限|不可修改|无法修改|申诉|封禁|投诉|侵权/;
              if(all(document,'[role="dialog"],.bcc-dialog,dialog[open]').some(visible))return 'blocked';
              if(all(document,'[role="alert"],.bcc-message,.bcc-toast,.error-message,[class*="verify"]')
                   .some(e=>visible(e)&&(warning.test(words(e))||all(e,'input,canvas,iframe').some(visible))))return 'blocked';
              if(phase==='editor'&&(!window[key]||window[key].step==='editing'))window[key]={step:'editor',started:now};
              const s=window[key];
              if(!s||s.step!==phase)return 'blocked';
              const next=step=>{s.step=step;return 'ok';};
              const progress=()=>all(document,'[class*="progress"],[class*="upload-status"],[class*="file-item"],[class*="video-item"]')
                  .filter(visible).map(words);
              if(phase==='receipt'){
                const success=all(document,'[class*="success"],[class*="result"],[role="status"],.bcc-message')
                    .filter(visible).map(words).filter(t=>/已提交审核|已进入审核|修改成功.+审核中|稿件正在审核中/.test(t));
                if(success.length!==1)return 'wait';
                if(warning.test(success[0])||(success[0].match(/BV[a-zA-Z0-9]{10}/g)??[]).some(bv=>bv!==expected))return 'blocked';
                return next('finished');
              }
              const titles=all(document,'input[placeholder*="标题"],textarea[placeholder*="标题"],.video-title input,.video-title textarea')
                .filter(visible);
              if(!titles.length&&phase==='editor')return 'wait';
              if(titles.length!==1||titles[0].value.trim()!==title)return 'blocked';
              const buttons=()=>all(document,'button,a,label,[role="button"],.bcc-button,[class*="replace-btn"]')
                  .filter(visible);
              const replacements=()=>buttons().filter(e=>/^(替换视频|更换视频|替换文件|更换文件)$/.test(words(e)));
              const submits=()=>buttons().filter(e=>/^(提交修改|确认修改|保存并提交|提交审核)$/.test(words(e)));
              const fileFields=()=>all(document,'input[type="file"]').filter(e=>
                e.isConnected&&!e.disabled&&!e.multiple&&e.getAttribute('aria-disabled')!=='true'&&
                e.accept.split(',').some(t=>/^(?:video\/(?:\*|mp4)|\.mp4)$/i.test(t.trim())));
              if(phase==='editor'){
                const actions=replacements();
                if(!actions.length){
                  const notes=all(document,'.feature-tip,.edit-tip,.upload-tip,[role="status"]').filter(visible);
                  if(notes.length===1&&/^(?:本页仅支持编辑稿件信息|暂未提供视频替换功能)$/.test(words(notes[0]))&&
                     !warning.test(document.body.innerText)&&submits().length===1&&!fileFields().length)return 'unavailable';
                  return 'wait';
                }
                if(actions.length!==1||!active(actions[0])||fileFields().length>1)return 'blocked';
                s.replace=actions[0];return next('checkFile');
              }
              if(phase==='checkFile'||phase==='checkTransfer'||phase==='checkSubmit'){
                {{{ManagerIdentity}}}
                return next(phase==='checkFile'?'replace':phase==='checkTransfer'?'transfer':'submit');
              }
              if(phase==='replace'){
                const actions=replacements();
                if(now-s.checked>3500||actions.length!==1||actions[0]!==s.replace||!active(s.replace))return 'blocked';
                // A standard file label already exposes its input. For a button,
                // use only the normal control the page creates for that action.
                s.before=fileFields();
                if(!s.before.length)s.replace.click();
                return next('select');
              }
              if(phase==='select'){
                const fields=fileFields();
                if(!fields.length)return 'wait';
                if(fields.length!==1||fields[0].files.length||!window.chrome?.webview||now-s.checked>6000)return 'blocked';
                s.field=fields[0];
                if(s.before.length&&s.replace.control!==s.field&&!s.replace.contains(s.field)&&
                   !s.replace.closest?.('[class*="replace"]')?.contains(s.field))return 'blocked';
                const manager=window.chrome.webview;
                function receive(event){
                  if(event.source!==manager||event.data!==key||s.step!=='file')return;
                  manager.removeEventListener('message',receive);
                  const handles=event.additionalObjects;
                  if(handles?.length!==1||handles[0]?.kind!=='file'){s.bad=true;return;}
                  handles[0].getFile().then(f=>{
                    if(f.name!==name||f.size!==bytes){s.bad=true;return;}
                    s.file=f;
                  }).catch(()=>s.bad=true);
                }
                manager.addEventListener('message',receive);return next('file');
              }
              if(phase==='file')return s.bad?'blocked':s.file?next('checkTransfer'):'wait';
              if(phase==='transfer'){
                const fields=fileFields();
                if(now-s.checked>3500||fields.length!==1||fields[0]!==s.field||s.field.files.length||
                    !s.file||s.file.name!==name||s.file.size!==bytes||progress().some(t=>t.includes(name)&&/上传(?:成功|完成)/.test(t)))return 'blocked';
                const selection=new DataTransfer();
                selection.items.add(s.file);
                s.field.files=selection.files;
                if(s.field.files.length!==1||s.field.files[0].name!==name||s.field.files[0].size!==bytes)return 'blocked';
                s.step='upload';s.field.dispatchEvent(new Event('change',{bubbles:true}));return 'ok';
              }
              const rows=progress().filter(t=>t.includes(name));
              if(rows.some(t=>warning.test(t)))return 'blocked';
              const complete=rows.length>0&&rows.some(t=>/上传(?:成功|完成)/.test(t))&&!rows.some(t=>/上传中|等待上传|重新上传/.test(t));
              if(phase==='upload'){
                if(!complete)return 'wait';
                const choices=submits();
                if(choices.length!==1||!active(choices[0]))return 'blocked';
                s.submit=choices[0];return next('checkSubmit');
              }
              if(phase==='submit'){
                const choices=submits();
                if(!complete||now-s.checked>3500||choices.length!==1||choices[0]!==s.submit||!active(s.submit))return 'blocked';
                if(all(document,'[class*="success"],[class*="result"],[role="status"],.bcc-message').some(e=>visible(e)&&/已提交审核|审核中/.test(words(e))))return 'blocked';
                s.step='receipt';s.submit.click();return 'ok';
              }
              return 'blocked';
            })()
            """;
    }
}
