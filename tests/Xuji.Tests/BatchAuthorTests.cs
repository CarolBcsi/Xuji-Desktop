using System.Security.Cryptography;
using Xuji.Core;

public static class BatchAuthorTests {
    sealed class SyncProgress(Action<int> completed):IProgress<int>{
        public void Report(int value)=>completed(value);
    }

    public static async Task Run(string temp,Action<bool,string> check){
        var dir=Directory.CreateDirectory(Path.Combine(temp,"batch-author-"+Guid.NewGuid().ToString("N"))).FullName;
        string Sample(string name,params byte[] content){
            var path=Path.Combine(dir,name);
            File.WriteAllBytes(path,content);
            return path;
        }
        var file3=Sample("Orbit36-S01E03.mp4",3,0,3);
        var file4=Sample("Orbit36-S01E04.mp4",4,0,4);
        var file103=Sample("Orbit36-S01E103-aNiCH.mp4",1,0,3);
        var duplicate=Sample("Orbit36-S01E05.mp4",4,0,4);
        var alternate=Sample("Orbit36-S01E03-AniCh.mp4",3,1,3);
        var foreign=Sample("Orbit36-S01E03-FSDM.mp4",3,2,3);
        var empty=Sample("Orbit36-S01E06.mp4");
        var sourceHash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file3)));
        void Test(bool ok,string what)=>check(ok,"本机清单生成 · "+what);
        Task<BatchManifest> Prepare(string[] files,CancellationToken token=default,IProgress<int>? progress=null)=>
            BatchAuthor.Prepare("Orbit36",1,"AniCh",files,token,progress);
        async Task Reject(string[] files,string label){
            try{await Prepare(files);}
            catch(InvalidDataException){Test(true,label);return;}
            Test(false,label);
        }
        var counts=new List<int>();
        var manifest=await Prepare([file103,file3,file4],progress:new SyncProgress(counts.Add));
        Test(manifest.Show=="Orbit36"&&manifest.Season==1&&manifest.Files.Select(f=>f.Episode).SequenceEqual([3,4,103])
            &&manifest.Files.All(f=>f.Source=="AniCh"&&f.Bytes==3)&&manifest.Files[0].Name==Path.GetFileName(file3)
            &&manifest.Files[0].Sha256==sourceHash&&manifest.Files[^1].Name==Path.GetFileName(file103),
            "按集排序，三位集号与来源后缀保留原名，仅保存文件名、指纹和长度");
        Test(counts.SequenceEqual([1,2,3]),"按实际完成文件数报告进度");
        var backup=await BatchAuthor.Prepare("Orbit36",1,"FSDM",[foreign]);
        Test((await BatchAuthor.Prepare("Orbit36",1,"S01E03",[file3])).Files.Single().Episode==3,
            "来源代号与季集字样相同不误删文件名主体");
        Test(backup.Files.Single() is {Source:"FSDM",Episode:3}&&backup.Files[0].Sha256!=sourceHash,
            "同目录同集不同源分别生成");
        await Reject([],"不接受空选择");
        await Reject([file3,alternate],"标准名与同来源后缀名冲突");
        await Reject([file3,foreign],"拒绝其他来源后缀");
        await Reject([file4,duplicate],"异集内容相同须复核");
        await Reject([empty],"拒绝空样片");
        var other=Directory.CreateDirectory(Path.Combine(dir,"other")).FullName;
        var second=Path.Combine(other,Path.GetFileName(file4));
        File.Copy(file4,second);
        await Reject([file3,second],"拒绝跨目录选择");
        foreach(string bad in new[]{"Other36-S01E03","Orbit36-S02E03","Orbit36-S01E3","Orbit36-S01E003",
            "Orbit36-S01E00","Orbit36-S01E100000","Orbit36-S01E03-AniCh-x","Orbit36-S01E03 (1)"}){
            await Reject([Sample(bad+".mp4",8)],"拒绝偏离约定的名称 "+bad);
        }
        await Reject([Path.GetFileName(file3)],"拒绝相对路径");
        await Reject([Path.Combine(other,"..",Path.GetFileName(file3))],"拒绝目录回退");
        await Reject([Path.Combine(dir,"private-backup",Path.GetFileName(file3))],"拒绝私有备份目录");
        using var cancel=new CancellationTokenSource();
        int count=0;
        bool canceled=false;
        try{await Prepare([file3,file4],cancel.Token,new SyncProgress(n=>{count=n;cancel.Cancel();}));}
        catch(OperationCanceledException){canceled=true;}
        Test(canceled&&count==1,"中途取消不返回半份清单");
        canceled=false;
        try{await Prepare(["missing.mp4"],cancel.Token);}
        catch(OperationCanceledException){canceled=true;}
        Test(canceled,"预先取消不访问磁盘");
        Test(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file3)))==sourceHash&&
            !Directory.EnumerateFiles(dir,"*.json").Any(),"保持原件不变，不隐式落盘");
    }
}
