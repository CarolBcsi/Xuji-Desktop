using System.Text.Json.Nodes;
using Xuji.Core;
using Snapshot=Xuji.Core.NativeCreator.PublicSeriesSnapshot;

internal static class PublicFormChecks {
    internal static void Run(Snapshot first,Snapshot verified,Snapshot other,Action<bool,string> check){
        var starts=first.Setting.Recipe.Boundaries(first.OriginalSeconds);
        var parts=starts.Select((start,i)=>{
            double duration=(i+1==starts.Length?first.OriginalSeconds:starts[i+1])-start;
            return new EpisodePart(i+1,$"第 {i+1} 部分",Path.Combine(Path.GetTempPath(),$"P{i+1:D3}.mp4"),
                (i+1).ToString("X64"),start,duration){EncodedSeconds=duration};
        }).ToArray();
        var files=parts.Select(p=>$"part_{p.Number}-new").ToArray();
        // CIDs are opaque; the transfer order, not the numeric sort, is binding.
        var ids=parts.Select(p=>50000L-p.Number).ToArray();
        JsonObject Form(Snapshot? before=null,Snapshot? after=null,EpisodePart[]? manifest=null,
            string[]? names=null,long[]? cids=null,string csrf="SECRET_SESSION")=>
            NativeCreator.BuildPublicSeriesForm(before??first,after??verified,manifest??parts,names??files,cids??ids,csrf);
        void Reject(Func<JsonObject> build,string reason){
            try{build();}
            catch(InvalidDataException){check(true,reason);return;}
            throw new InvalidOperationException(reason);
        }
        var body=Form();
        var videos=body["videos"]!.AsArray();
        check(body["title"]!.GetValue<string>()==first.Original.Title&&body["aid"]!.GetValue<long>()==3&&
            body["copyright"]!.GetValue<int>()==3&&body["source"]!.GetValue<string>()=="https://example.test/SECRET_SOURCE"&&
            body["tid"]!.GetValue<int>()==21&&body["creation_statement"]!["id"]!.GetValue<int>()==4&&
            body["season_id"]!.GetValue<long>()==73&&body["section_id"]!.GetValue<long>()==9&&
            body["desc"]!.GetValue<string>()=="SECRET_DESCRIPTION"&&body["csrf"]!.GetValue<string>()=="SECRET_SESSION",
            "原 AID、标题、声明、来源、分区、合集小节和原简介不变");
        var rich=body["desc_v2"]![0]!;
        check(body["human_type2"]!.GetValue<int>()==2&&body["recreate"]!.GetValue<int>()==1&&
            rich["type"]!.GetValue<int>()==1&&rich["type_id"]==null&&rich["biz_id"]!.GetValue<string>()=="42"&&
            body["web_os"]!.GetValue<int>()==1&&body["new_web_edit"]!.GetValue<int>()==1&&
            body["subtitle"]!["open"]!.GetValue<int>()==1&&body["up_selection_reply"]!.GetValue<bool>()&&
            body["space_hidden"]!.GetValue<int>()==1&&!body.ToJsonString().Contains("SECRET_PAGE")&&
            new[]{"mid","state","state_desc","replace_check","bvid","had_passed","duration"}.All(k=>!body.ContainsKey(k)),
            "WEB 设置及富文本按编辑接口转换，不发送页面控制字段");
        check(videos.Count==parts.Length&&videos.Select((v,i)=>v!.AsObject().Count==4&&
            v["cid"]!.GetValue<long>()==ids[i]&&v["filename"]!.GetValue<string>()==files[i]&&
            v["title"]!.GetValue<string>()==parts[i].Title&&v["desc"]!.GetValue<string>()==(i==0?"保留原说明":"")).All(x=>x),
            "按传输顺序保留全 P 映射，仅第一 P 使用原说明");
        body["title"]="外部修改";
        check(Form()["title"]!.GetValue<string>()==first.Original.Title,"表单与原始证据相互独立");
        Reject(()=>Form(before:other),"字段相同但独立首验不配对");
        Reject(()=>Form(after:first),"首验不可作为二验");
        Reject(()=>Form(before:verified,after:first),"倒置核验顺序");
        Reject(()=>Form(csrf:"another-session"),"CSRF 不属于核验会话");
        Reject(()=>Form(csrf:""),"空会话");
        Reject(()=>Form(manifest:[parts[0]],names:[files[0]],cids:[ids[0]]),"不允许单 P");
        Reject(()=>Form(names:files[..^1]),"缺上传文件名");
        Reject(()=>Form(cids:ids[..^1]),"缺 CID");
        Reject(()=>Form(manifest:parts[..^1],names:files[..^1],cids:ids[..^1]),"切掉尾段后边界与名单不符");
        foreach(long wrong in new[]{0L,-1,9007199254740992,first.BeforeCid,first.MemberCids[0],ids[0]})
            Reject(()=>Form(cids:[..ids[..^1],wrong]),"CID 越界、复用或重复");
        foreach(string wrong in new[]{"","previous",files[0],"../test","part\n1","https://example.test"})
            Reject(()=>Form(names:[..files[..^1],wrong]),"媒体名异常、复用或重复");
        var two=parts[1];
        foreach(var wrong in new[]{two with{Number=1},two with{Start=two.Start+1},two with{Duration=double.NaN},
            two with{File=parts[0].File},two with{Sha256=parts[0].Sha256},two with{Title=parts[0].Title},
            two with{UploadedCid=ids[1]},two with{EncodedSeconds=0}})
            Reject(()=>Form(manifest:[parts[0],wrong,..parts[2..]]),"拒绝错序、重叠或重复分段");
    }
}
