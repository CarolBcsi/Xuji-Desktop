using Xuji.Core;

public static class ProofMediaTests {
    sealed class Inline(Action<ProofProgress> action):IProgress<ProofProgress>{
        public void Report(ProofProgress value)=>action(value);
    }
    public static async Task Run(ProofSandbox box,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"交付媒体 · "+label);
        var db=box.Db;
        var events=db.Events();
        var control=db.Control();
        var report=Path.Combine(Path.GetDirectoryName(box.Database)!,"proof-media-"+Guid.NewGuid().ToString("N")+".json");
        var item=db.Intakes().Single(x=>x.Show=="WeekA40");
        var media=new[]{box.Input,box.Output};
        var modified=media.Select(File.GetLastWriteTimeUtc).ToArray();
        var accessed=media.Select(File.GetLastAccessTimeUtc).ToArray();
        var preview=db.ReadDeliveryProof("WeekA40",1,[3]);
        // VerifyDeskClip enforces exclusive ownership, no links and the fixture's
        // input/render directories. Never mutate the original drop or the ending.
        foreach(bool rendered in new[]{false,true}){
            using var clip=await db.VerifyDeskClip("WeekA40",1,3,item.Id,rendered);
            if(clip.File!=media[rendered?1:0]||clip.Bytes<=12||clip.File==item.Source||clip.File==box.Tail)
                throw new InvalidDataException("只允许在已核验的合成副本或合成成片上演练。");
        }
        static bool Locked(string path){
            try{using var writer=File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);return false;}
            catch(IOException){return true;}
        }
        static void LastByte(string path,byte value,DateTime timestamp){
            using(var stream=File.Open(path,FileMode.Open,FileAccess.Write,FileShare.None)){
                stream.Seek(-1,SeekOrigin.End);
                stream.WriteByte(value);
                stream.Flush(true);
            }
            File.SetLastWriteTimeUtc(path,timestamp);
        }
        bool Held(ProofRow row,string stage)=>row is {Review:true,State:"需核对",Confirmed:false,Aid:0,Bvid:"",Day:"",Digest:"",Bytes:0}&&
            row.Lines.Any(x=>x.Stage==stage&&x.State=="不一致")&&!row.Lines.Any(x=>x.Stage=="独立模拟回查");
        try{
            bool pinned=false;
            var baseline=await db.VerifyDeliveryProof(preview,new Inline(p=>{
                if(p.Done==p.Total)pinned=media.All(Locked);
            }));
            Test(pinned&&baseline.Rows.Single().Confirmed&&media.All(path=>!Locked(path)),
                "独立回查结束前保持双文件只读，返回后释放副本和成片");
            for(int i=0;i<media.Length;i++){
                string path=media[i],stage=i==0?"接收副本":"成片";
                using(var exclusive=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None)){
                    var busy=await db.VerifyDeliveryProof(preview);
                    Test(Held(busy.Rows.Single(),stage)&&!Locked(media[1-i]),
                        stage+"被独占时标明失败阶段，既不沿用双号也不占用另一件媒体");
                }
                var original=File.ReadAllBytes(path);
                try{
                    LastByte(path,(byte)(original[^1]^1),modified[i]);
                    var changed=await db.VerifyDeliveryProof(baseline);
                    Test(new FileInfo(path).Length==original.Length&&File.GetLastWriteTimeUtc(path)==modified[i]&&
                        Held(changed.Rows.Single(),stage),stage+"等长替换且保留时间仍不能沿用先前受理");
                    bool denied=false;
                    try{await db.ExportDeliveryProof(report,baseline);}
                    catch(InvalidOperationException){denied=true;}
                    Test(denied&&!File.Exists(report)&&media.All(file=>!Locked(file)),
                        stage+"变化后导出复核拒绝旧结果，不留报告或媒体锁");
                }finally{
                    LastByte(path,original[^1],modified[i]);
                }
                var restored=await db.VerifyDeliveryProof(preview);
                Test(File.ReadAllBytes(path).SequenceEqual(original)&&File.GetLastWriteTimeUtc(path)==modified[i]&&
                    restored.Rows.Single() is {Confirmed:true} row&&row.Digest==box.Submission.Version&&
                    row.Aid==box.Submission.Aid&&row.Bvid==box.Submission.Bvid,
                    stage+"逐字节及时间恢复后重新核验，原受理编号和版本一致");
            }
            Test(db.Control()==control&&db.Events().SequenceEqual(events)&&db.Submissions().Single()==box.Submission,
                "媒体占用、损坏与复核不触发新任务或改写模拟受理");
        }finally{
            for(int i=0;i<media.Length;i++)File.SetLastAccessTimeUtc(media[i],accessed[i]);
        }
    }
}
