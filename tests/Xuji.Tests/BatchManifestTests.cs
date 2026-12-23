using System.Text;
using Xuji.Core;

public static class BatchManifestTests {
    public static Task Run(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"batch-manifest-"+Guid.NewGuid().ToString("N"))).FullName;
        var file=Path.Combine(root,"示例.JSON");
        var scratch=Path.Combine(root,"check.json");
        var first=new BatchFile("AF_1",3,"银河 3.mp4",new string('b',64),123);
        var second=first with{Source="AniCh",Name="银河 3-备.MP4"};
        var batch=new BatchManifest("Show36",1,[first,second]);
        void Test(bool ok,string label)=>check(ok,"附件清单 · "+label);
        void Reject(Action action,string label){
            try{action();}
            catch(InvalidDataException){Test(true,label);return;}
            Test(false,label);
        }
        BatchManifest Parse(string raw){
            File.WriteAllText(scratch,raw,new UTF8Encoding(true));
            return BatchManifest.Read(scratch);
        }
        BatchManifest.SaveNew(file,batch);
        var saved=BatchManifest.Read(file);
        Test(saved.Show=="Show36"&&saved.Season==1&&saved.Files.Length==2&&saved.Files[0].Sha256==new string('B',64)&&
             saved.Files[1].Name==second.Name&&!File.Exists(Path.Combine(root,first.Name)),
             "同集双来源不合并，指纹标准化，不依赖媒体在场");
        string original=File.ReadAllText(file);
        bool intact=false;
        try{BatchManifest.SaveNew(file,batch with{Season=2});}
        catch(IOException){intact=File.ReadAllText(file)==original&&Directory.GetFiles(root).Length==1;}
        Test(intact,"原子发布不覆盖既有清单、临时件不残留");
        var raw=original.Replace("\"show\"","\"SHOW\"").Replace("\"source\"","\"Source\"");
        Test(Parse(raw).Files.SequenceEqual(saved.Files),"读取 BOM、混合大小写字段和 Unicode 文件名");
        Reject(()=>Parse(raw.Replace("\"SHOW\":","\"show\":\"X\",\"SHOW\":")),"拒绝顶层异形重复字段");
        Reject(()=>Parse(raw.Replace("\"Source\":","\"source\":\"X\",\"Source\":")),"拒绝明细异形重复字段");
        Reject(()=>Parse(raw.Replace("\"Source\":","\"Source\":\"X\",\"Source\":")),"拒绝同名重复字段");
        Reject(()=>Parse(raw.Replace("\"files\":","\"path\":\"x\",\"files\":")),"拒绝未知顶层字段");
        Reject(()=>Parse(raw.Replace("\"bytes\":","\"url\":\"x\",\"bytes\":")),"拒绝未知明细字段");
        Reject(()=>Parse(raw.Replace("\"bytes\": 123","\"bytes\": \"123\"")),"拒绝非数值长度");
        Reject(()=>Parse("""{"show":"X","season":1,"files":[null]}"""),"拒绝空明细");
        Reject(()=>Parse("""{"show":"X","season":1,"files":[{}]}"""),"拒绝缺失明细字段");
        Reject(()=>Parse("""{"show":"X","season":1,"files":[]}"""),"拒绝空清单");
        Reject(()=>Parse("""{"show":"X","season":1,"files":[{"source":"X","episode":3,"name":"f.mp4","bytes":4}]}"""),"拒绝没有摘要的附件");
        File.WriteAllBytes(scratch,[0xff,0xfe]);
        Reject(()=>BatchManifest.Read(scratch),"非 UTF-8 不能进入解析");
        File.WriteAllBytes(scratch,new byte[4*1024*1024+1]);
        Reject(()=>BatchManifest.Read(scratch),"拒绝大于 4 MiB 的快照");
        bool canceled=false;
        try{BatchManifest.Read(file,new CancellationToken(true));}
        catch(OperationCanceledException){canceled=true;}
        Test(canceled,"读取响应取消");
        Reject(()=>BatchManifest.SaveNew(Path.Combine(root,"表.xml"),batch),"保存限制 JSON 扩展名");
        Reject(()=>BatchManifest.SaveNew(Path.Combine(root,"PRN.json"),batch),"保存拒绝设备名");
        Reject(()=>BatchManifest.SaveNew(Path.Combine(root,"..","清单.json"),batch),"保存拒绝向上路径");
        string invalid=Path.Combine(root,"invalid.json");
        void Bad(BatchManifest m,string name)=>Reject(()=>BatchManifest.SaveNew(invalid,m),name);
        Bad(batch with{Show="X_Y"},"拒绝无效番 ID");
        Bad(batch with{Season=10000},"拒绝非法季号");
        Bad(batch with{Files=[first,second with{Source="af_1"}]},"来源标识大小写变体不能重复登记同一集");
        Bad(batch with{Files=[first,second with{Name=first.Name.ToUpperInvariant()}]},"文件名不分大小写去重");
        foreach(var name in new[]{"child/clip.mp4",@"..\outside.mp4","clip.mp4:stream.mp4","clip.txt","NUL.mp4","a~1.mp4",".mp4","x.mp4 "})
            Bad(batch with{Files=[first with{Name=name}]},"拒绝文件名 "+name);
        foreach(var row in new[]{first with{Episode=0},first with{Episode=100000},first with{Source=" bad "},
                first with{Sha256=new string('g',64)},first with{Sha256="B"},first with{Bytes=0},first with{Bytes=17179869185L}})
            Bad(batch with{Files=[row]},$"无效明细不落盘 {row.Source}/{row.Episode} · {row.Bytes} · {row.Sha256[..1]}/{row.Sha256.Length}");
        var max=Enumerable.Range(1,2000).Select(n=>first with{Episode=n,Name=n+".mp4"}).ToArray();
        Bad(batch with{Files=[..max,second]},"超过 2000 项整批拒绝");
        Test(!File.Exists(invalid),"无效清单不会留下正式文件");
        BatchManifest.SaveNew(invalid,batch with{Files=max});
        Test(BatchManifest.Read(invalid).Files.Length==2000,"2000 项边界完整往返");
        return Task.CompletedTask;
    }
}
