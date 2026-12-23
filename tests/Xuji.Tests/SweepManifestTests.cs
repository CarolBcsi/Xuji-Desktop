using System.Text;
using Xuji.Core;

public static class SweepManifestTests {
    public static Task Run(string temp,Action<bool,string> check){
        var folder=Directory.CreateDirectory(Path.Combine(temp,"sweep-plan-"+Guid.NewGuid().ToString("N"))).FullName;
        string FileIn(string name)=>Path.Combine(folder,name);
        var file=FileIn("追番.JSON");
        var probe=FileIn("probe.json");
        var flow=new SweepInput("七色动漫","优先.HTML","甲.json","默认",-10000);
        var original=new SweepInput("FSDM","原站.txt","","",0);
        var alt=new SweepInput("AniCh","候补.xml","备用.json","简体",10000);
        var plan=new SweepManifest(1,123,9999,[flow,original,alt]);
        void Test(bool ok,string label)=>check(ok,"联搜清单 · "+label);
        void Reject(Action action,string label){
            try{action();}
            catch(InvalidDataException){Test(true,label);return;}
            Test(false,label);
        }
        SweepManifest Read(string json){
            File.WriteAllText(probe,json,new UTF8Encoding(true));
            return SweepManifest.Read(probe);
        }
        plan.SaveNew(file);
        var saved=SweepManifest.Read(file);
        var text=File.ReadAllText(file);
        Test(saved.Format==1&&saved.Subject==123&&saved.Season==9999&&saved.Inputs.SequenceEqual(plan.Inputs)&&
            Directory.GetFiles(folder).Length==1,"四种响应扩展名、季号和偏移边界往返；不要求响应预先到达");
        bool intact=false;
        try{(plan with{Subject=444}).SaveNew(file);}
        catch(IOException){intact=File.ReadAllText(file)==text&&Directory.GetFiles(folder).Length==1;}
        Test(intact,"另存不覆盖同名清单，无临时件残留");
        Test(Read(text.Replace("\"subject\": 123","\"subject\": 0")).Subject==0,"接受 UTF-8 BOM 和未关联名单");
        Reject(()=>Read(text.Replace("\"format\"","\"Format\"")),"拒绝错误大小写");
        Reject(()=>Read(text.Replace("\"format\":","\"format\": 1,\"format\":")),"拒绝重复版本");
        Reject(()=>Read(text.Replace("\"offset\":","\"offset\":0,\"offset\":")),"拒绝重复偏移");
        Reject(()=>Read(text.Replace("\"provider\":","\"url\":\"ignored\",\"provider\":")),"拒绝未定义来源字段");
        Reject(()=>Read(text.Replace("\"line\": \"\",","")),"空线路仍需显式声明");
        Reject(()=>Read(text.Replace("\"detail\": \"\"","\"detail\": null")),"拒绝 null 详情");
        File.WriteAllBytes(probe,[0xff,0xfe]);
        Reject(()=>SweepManifest.Read(probe),"拒绝错误编码");
        bool cancelled=false;
        try{SweepManifest.Read(file,new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        Test(cancelled,"读取响应取消");
        var output=FileIn("new.json");
        void Bad(SweepManifest invalid,string label)=>Reject(()=>invalid.SaveNew(output),label);
        Bad(plan with{Format=2},"拒绝不支持的格式");
        Bad(plan with{Subject=-1},"拒绝负数条目");
        Bad(plan with{Season=0},"拒绝季号为零");
        Bad(plan with{Inputs=[]},"拒绝空联搜");
        Bad(plan with{Inputs=[null!]},"拒绝空来源项");
        Bad(plan with{Inputs=[original,alt with{Provider="ＦＳＤＭ"}]},"来源规范化后不得重复");
        Bad(plan with{Inputs=[flow,alt with{Search="甲.JSON"}]},"搜索与其他来源详情不得重名");
        Bad(plan with{Inputs=[flow with{Detail="甲.xml"}]},"详情只接受 JSON");
        Bad(plan with{Inputs=[original with{Search="NEW.JSON"}]},"不得自指清单");
        Bad(plan with{Inputs=[flow with{Line="双\u202E线"}]},"拒绝线路方向控制符");
        Bad(plan with{Inputs=[flow with{Offset=-10001}]},"拒绝偏移越界");
        foreach(var unsafeName in new[]{"","../a.json","x\\a.txt","NUL.xml","A~1.json","x.json:stream.txt","x.mp4","https://example.invalid/a.json"})
            Bad(plan with{Inputs=[original with{Search=unsafeName}]},"拒绝非普通响应名 "+unsafeName);
        var many=Enumerable.Range(1,33).Select(i=>new SweepInput("AF"+i,i+".json","","",0)).ToArray();
        Bad(plan with{Inputs=many},"拒绝超过 32 源");
        Test(!File.Exists(output)&&!Directory.GetFiles(folder,"*.tmp").Any(),"输入验证失败不触碰输出");
        (plan with{Inputs=many[..32]}).SaveNew(output);
        Test(SweepManifest.Read(output).Inputs.SequenceEqual(many[..32]),"恰好 32 源保持录入顺序");
        return Task.CompletedTask;
    }
}
