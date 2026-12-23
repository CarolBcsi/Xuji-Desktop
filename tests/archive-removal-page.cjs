// Offline harness for the exact script embedded in the WPF window. No network.
const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const template=fs.readFileSync('src/Xuji.Desktop/CreatorRemoval.cs','utf8').split('$$"""')[1].split('"""')[0];
const bv='BV1234567890';
async function run({uid=2,ids=[bv],entries=1,open=true,replace=false}={}){
    let clicks=0, cards;
    const entry={getClientRects:()=>[1],innerText:'删除稿件',click(){clicks++}};
    cards=ids.map(id=>({
        querySelectorAll:q=>q.startsWith('a[')?[{pathname:'/video/'+id+'/'}]:Array(entries).fill(entry),
        querySelector:()=>({dispatchEvent(){if(replace)cards=[]}}),
        scrollIntoView(){},style:{}
    }));
    const page={location:{origin:'https://member.bilibili.com',pathname:'/platform/upload-manager/article'},
        document:{querySelectorAll:q=>q==='.article-card'?cards:[]},window:{},performance,
        fetch:async()=>({json:async()=>({code:0,data:{mid:uid}})}),MouseEvent:class{},setTimeout:f=>f()};
    vm.runInNewContext(template.replace('{{JsonSerializer.Serialize(row.Bvid)}}',JSON.stringify(bv))
        .replace('{{JsonSerializer.Serialize(row.Title)}}','"测试"').replace('{{target.Uid}}','2')
        .replace('{{(open?"true":"false")}}',String(open)),page);
    await new Promise(resolve=>setImmediate(resolve));
    return [clicks,page.window.xujiRemoval.result];
}
(async()=>{
    assert.deepEqual(await run({open:false}),[0,'found']);
    assert.equal((await run())[0],1);
    for(const test of [{uid:3},{ids:[bv,bv]},{ids:[bv+'X']},{entries:0},{entries:2},{replace:true}]){
        assert.equal((await run(test))[0],0);
    }
    console.log('PASS 8 offline creator page cases');
})();
