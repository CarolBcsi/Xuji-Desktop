'use strict';
// Offline DOM contract for the actual WebView script. No WebView, network or account is used.
const vm=require("node:vm"),assert=require("node:assert/strict"),fs=require("node:fs");
const scripts=JSON.parse(fs.readFileSync(0,"utf8"));
const title="第2话【离线测试番】【简中字幕】",bv="BV0000000088";
const node=(text="",props={})=>({
  innerText:text,textContent:text,disabled:false,className:"",isConnected:true,
  getAttribute(){return null;},getClientRects(){return [{}];},querySelectorAll(){return [];},
  dispatchEvent(){},scrollIntoView(){},contains(){return false;},...props
});
async function run(version,mode){
  let now=0,auth=0,opened=0,confirmed=0,active=false,show=mode!=="tab";
  const reason=["已锁定","审核退回","稿件流量受影响","稿件流量受影响"][version];
  const button=node("确认删除",{click(){confirmed++;active=false;}});
  const dialog=node("确认删除稿件 "+bv,{
    querySelectorAll(selector){
      if(selector.includes("button"))return mode==="two-buttons"?[button,button]:[button];
      if(selector.includes("input"))return mode==="extra-input"?[node("input")]:[];
      return [];
    }
  });
  const entry=node(version===3?"编辑":version===2?"删除稿件":"删除",{click(){opened++;active=true;}});
  const link=node(title,{pathname:"/video/"+bv+"/",hostname:"www.bilibili.com",protocol:"https:"});
  const heading=node(title);
  const more=node();
  const card=node(title+"\n"+reason,{
    querySelectorAll(selector){
      if(selector.includes("a[href"))return [link];
      if(selector.includes("title"))return [heading];
      if(selector.includes("meta-view"))return [entry];
      if(selector.includes("more-btn"))return version===2?[more]:[];
      if(selector.includes("option-footer"))return version===2?[entry]:[];
      return [];
    }
  });
  if(mode==="wrong-title")heading.textContent=heading.innerText="同名但不是目标";
  if(mode==="wrong-video")link.pathname="/video/BV0000000099/";
  if(mode==="public")card.innerText=title+"\n公开";
  if(mode==="conflict")card.innerText+="\n已公开";
  if(mode==="new-warning")card.innerText+="\n暂不可删除";
  if(mode==="disabled")entry.disabled=true;
  if(mode==="ambiguous")dialog.innerText="确定删除稿件 BV0000000099";
  if(mode==="generic")dialog.innerText="确定删除稿件吗？";
  if(mode==="verify")dialog.innerText+="\n需要安全验证";
  const tab=node("未通过 3",{click(){show=true;}});
  const document={body:node(),querySelectorAll(selector){
    if(selector===".article-card")return show?(mode==="duplicate"?[card,card]:[card]):[];
    if(selector===".txt-item")return [tab];
    if(selector.includes("dialog"))return active?(mode==="two-dialogs"?[dialog,dialog]:[dialog]):[];
    if(selector.includes("alert"))return mode==="restricted"?[node("操作受限")]:[];
    return [];
  }};
  const location={origin:"https://member.bilibili.com",pathname:"/platform/upload-manager/article"};
  const context=vm.createContext({window:{},document,location,performance:{now:()=>now},
    getComputedStyle:()=>({visibility:"visible",display:"block",opacity:"1",pointerEvents:"auto"}),
    MouseEvent:class{},fetch:async (url,options)=>{
      assert.equal(url,"https://api.bilibili.com/x/web-interface/nav");
      assert.equal(options.credentials,"include");
      assert.equal(options.cache,"no-store");
      auth++;
      return {ok:true,json:async()=>({code:0,data:{isLogin:mode!=="logout",mid:mode==="other-uid"||
          mode==="change-uid"&&auth>2?101:99}})};
    }});
  let result;
  for(const [phase,script] of Object.entries(scripts[version])){
    if(phase==="confirm"){
      if(mode==="change-state")card.innerText=title+"\n公开";
      if(mode==="change-bvid")link.pathname="/video/BV0000000099/";
      if(mode==="change-title")heading.innerText=heading.textContent="另一条";
      if(mode==="navigate")location.pathname="/another-page";
      if(mode==="expired")now+=20000;
      if(mode==="disabled-confirm")button.disabled=true;
    }
    for(let i=0;i<12;i++){
      result=vm.runInContext(script,context,{timeout:300});
      await new Promise(resolve=>setImmediate(resolve));
      now+=400;
      if(result!=="wait")break;
    }
    if(result!=="ok")break;
  }
  const expected=mode==="success"||mode==="tab";
  assert.equal(result==="ok",expected,"step status "+version+" "+mode+" "+result);
  assert.equal(confirmed,expected&&version<3?1:0,"wrong confirmation count "+mode);
  assert.ok(opened<=1&&auth<=3);
  if(expected){assert.equal(auth,version===3?2:3);assert.equal(opened,1);}
  console.log("PASS offline DOM "+version+" "+mode);
}
async function edit(mode){
  let now=0,auth=0,chosen=0,uploads=0,submits=0,listener,opened=false;
  const manager={addEventListener(type,fn){assert.equal(type,"message");listener=fn;},removeEventListener(){}};
  const location={origin:"https://member.bilibili.com",pathname:"/platform/upload/video/frame",search:"?aid=88"};
  const heading=node("",{value:mode==="wrong-title"?"别的稿件":title});
  const file={name:mode==="wrong-file"?"错误.mp4":"修订.mp4",size:mode==="swapped"?5000:4567};
  const field=node("",{accept:"video/mp4",type:"file",files:[],multiple:false,
    dispatchEvent(event){if(event.type==="change"){uploads++;assert.equal(this.files.length,1);}}});
  const action=node("更换视频",{click(){opened=true;}});
  if(mode==="disabled")action.disabled=true;
  if(mode==="wrong-id")location.search="?aid=99";
  const submit=node("提交修改",{click(){submits++;}});
  const result=node(mode==="uncertain"?"提交中":"修改已提交审核");
  const progress=node("修订.mp4\n上传完成");
  const document={body:node(["unavailable","description"].includes(mode)?"本页仅支持编辑稿件信息":""),querySelectorAll(selector){
    if(selector.includes("placeholder"))return [heading];
    if(selector.includes("alert"))return mode==="verify"&&chosen?[node("安全验证")]:[];
    if(selector.includes("dialog"))return mode==="unknown-dialog"&&chosen?[node("请确认下一步")]:[];
    if(selector.includes("feature-tip"))return mode==="unavailable"?[node("本页仅支持编辑稿件信息")]:[];
    if(selector.includes('type="file"'))return opened?[field]:[];
    if(selector.includes("button"))return ["unavailable","description"].includes(mode)?[submit]:[action,submit];
    if(selector.includes("success"))return submits?[result]:[];
    if(selector.includes("progress"))return uploads&&mode!=="never-complete"?[progress]:[];
    return [];
  }};
  class DataTransfer{
    constructor(){this.files=[];this.items={add:file=>this.files.push(file)};}
  }
  const context=vm.createContext({window:{chrome:{webview:manager}},document,location,performance:{now:()=>now},
    URLSearchParams,DataTransfer,Event:class{constructor(type){this.type=type;}},
    getComputedStyle:()=>({visibility:"visible",display:"block",opacity:"1",pointerEvents:"auto"}),
    fetch:async(url,options)=>{
      assert.equal(url,"https://api.bilibili.com/x/web-interface/nav");
      assert.equal(options.credentials,"include");
      auth++;
      return {ok:true,json:async()=>({code:0,data:{isLogin:true,mid:mode==="change-uid"&&auth>2?115:99}})};
    }});
  let state;
  for(const [phase,script] of Object.entries(scripts[4])){
    if(phase==="submit"&&mode==="change-title")heading.value="另一个标题";
    if(phase==="transfer"&&mode==="change-id")location.search="?aid=11";
    for(let i=0;i<12;i++){
      state=vm.runInContext(script,context,{timeout:300});
      await new Promise(resolve=>setImmediate(resolve));now+=250;
      if(state!=="wait")break;
    }
    if(state!=="ok")break;
    if(phase==="select"){
      chosen++;
      listener({source:manager,data:"local_id",additionalObjects:[{kind:"file",getFile:async()=>file}]});
      await new Promise(resolve=>setImmediate(resolve));
    }
  }
  const success=mode==="success";
  assert.equal(state==="ok",success,"edit outcome "+mode+" "+state);
  assert.equal(state==="unavailable",mode==="unavailable","feature availability "+mode);
  assert.equal(uploads,["success","change-uid","change-title","uncertain","never-complete"].includes(mode)?1:0,"upload count "+mode);
  assert.equal(submits,success||mode==="uncertain"?1:0,"submit count "+mode);
  assert.ok(chosen<=1&&auth<=3);
  console.log("PASS offline editor "+mode);
}
async function manual(mode,expected){
  let auth=0,opened=0,now=0,shown=mode!=="tab";
  const location={origin:"https://member.bilibili.com",pathname:"/platform/upload-manager/article"};
  const entry=node("删除稿件",{disabled:mode==="disabled",click(){opened++;}});
  const link=node("",{pathname:"/video/"+bv+"/",protocol:"https:",hostname:"www.bilibili.com"});
  const heading=node(mode==="other-title"?"其他稿件":title);
  const card=node(title+"\n已锁定",{
    style:{},getAttribute(key){return key==="data-aid"?(mode==="other-aid"?"89":"88"):null;},
    querySelectorAll(q){
      if(q.includes('a[href'))return [link];
      if(q.includes('title'))return [heading];
      if(q.includes('more-btn'))return [node("更多")];
      if(q.includes('option-footer'))return mode==="missing"?[]:[entry];
      return [];
    }
  });
  if(mode==="public")card.innerText=title+"\n已公开";
  if(mode==="unknown")card.innerText=title;
  if(mode==="limited")card.innerText+="\n稿件流量受影响";
  if(mode==="returned")card.innerText+="\n审核退回";
  if(mode==="forbid")card.innerText+="\n当前禁止删除";
  const document={querySelectorAll(q){
    if(q===".article-card")return shown?(mode==="duplicate"?[card,card]:[card]):[];
    if(q===".txt-item")return [node("未通过 2",{click(){shown=true;}})];
    if(q.includes("alert")&&mode==="verification")return [node("安全验证")];
    if(q.includes("dialog")&&mode==="dialog")return [node("请确认删除",{click(){throw new Error("禁止代确认");}})];
    return [];
  }};
  const context=vm.createContext({window:{},document,location,performance:{now:()=>now},MouseEvent:class{},
    getComputedStyle:()=>({visibility:"visible",display:"block",opacity:"1",pointerEvents:"auto"}),
    setTimeout(fn,ms){now+=ms;setImmediate(fn);},
    fetch:async(url,options)=>{
      assert.equal(url,"https://api.bilibili.com/x/web-interface/nav");
      assert.equal(options.redirect,"error");auth++;
      if(auth===2){
        if(mode==="changed-bv")link.pathname="/video/BV0000009999/";
        if(mode==="changed-state")card.innerText=title+"\n已开放浏览";
        if(mode==="expired")now=20000;
      }
      return {ok:true,json:async()=>({code:0,data:{isLogin:mode!=="logout",mid:mode==="changed-uid"&&auth>1?102:99}})};
    }});
  vm.runInContext(scripts[5][mode==="tab"?"locate":"open"],context,{timeout:300});
  for(let i=0;i<20&&context.window.xujiRemoval.result==="pending";i++)await new Promise(resolve=>setImmediate(resolve));
  assert.equal(context.window.xujiRemoval.result,expected,mode);
  assert.equal(opened,expected==="opened"?1:0,"不得误开确认入口 "+mode);
  console.log("PASS manual locked "+mode+" "+expected);
}
(async()=>{
  for(const [reply,wanted] of [
    [{code:0,data:{mid:99,isLogin:true}},"same"],[{code:0,data:{mid:98,isLogin:true}},"different"],
    [{code:-101},"signedOut"],[{code:0,data:{isLogin:false}},"signedOut"],[{code:-412},"unknown"],
    [{code:0,data:{mid:"99",isLogin:true}},"unknown"],[null,"unknown"]]){
    let count=0;
    const ctx=vm.createContext({location:{origin:"https://member.bilibili.com",pathname:"/platform/upload-manager/article"},window:{},
      fetch:async(url,options)=>{
        count++;assert.equal(url,"https://api.bilibili.com/x/web-interface/nav");
        assert.equal(options.redirect,"error");assert.equal(options.method,undefined);
        return {ok:reply!==null,json:async()=>reply};
      }});
    const check=()=>vm.runInContext(scripts[6].manager,ctx,{timeout:300});
    assert.equal(check(),"wait");assert.equal(check(),"wait");
    await new Promise(resolve=>setImmediate(resolve));
    assert.equal(check(),wanted);assert.equal(count,1);
    assert.deepEqual(Object.keys(ctx.window),[]);
    ctx.location.origin="https://wrong.invalid";
    assert.equal(check(),"unknown");assert.equal(count,1);
    console.log("PASS manager identity, single read",wanted);
  }
  for(const [mode,expected] of Object.entries({success:"opened",tab:"found",public:"lock",unknown:"lock",limited:"lock",
    returned:"lock",forbid:"restricted",verification:"restricted",dialog:"restricted","other-title":"title","other-aid":"identity",
    duplicate:"identity",missing:"menu",disabled:"menu",logout:"account","changed-uid":"account","changed-bv":"identity",
    "changed-state":"lock",expired:"expired"}))await manual(mode,expected);
  for(let kind=0;kind<4;kind++)await run(kind,"success");
  for(const scenario of ["tab","wrong-title","wrong-video","public","conflict","duplicate","disabled","ambiguous","new-warning",
    "verify","generic","extra-input","two-buttons","two-dialogs","restricted","logout","other-uid","change-uid",
    "change-state","change-bvid","change-title","navigate","expired","disabled-confirm"])await run(0,scenario);
  for(const scenario of ["success","change-id","change-uid","change-title","verify","wrong-file","swapped","wrong-title",
    "wrong-id","disabled","unavailable","description","unknown-dialog","never-complete","uncertain"])await edit(scenario);
})().catch(e=>{console.error(e);process.exitCode=1;});
