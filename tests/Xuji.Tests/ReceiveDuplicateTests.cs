using Xuji.Core;

public static class ReceiveDuplicateTests {
    public static async Task Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"周收件去重 · "+label);
        using var s=new ReceiveSandbox(temp,fixture,ffmpeg);
        using var timer=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=timer.Token;
        var db=s.Db;
        async Task Film(string path,string color)=>await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-y",
            "-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24","-f","lavfi","-i","sine=frequency=430",
            "-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",path],ct);
        await Film(s.Tail,"yellow");
        var tail=MediaEngine.Hash(s.Tail);
        db.EnrollWeek(s.Preview(),[]);
        var watches=db.Inbox().OrderBy(x=>x.Id).ToArray();
        var first=watches[0];
        var next=watches[1];
        await Film(first.ExpectedPath,"purple");
        File.Copy(first.ExpectedPath,next.ExpectedPath);
        File.SetLastWriteTimeUtc(next.ExpectedPath,File.GetLastWriteTimeUtc(first.ExpectedPath).AddMinutes(-1));
        var digest=MediaEngine.Hash(first.ExpectedPath);
        Test(watches.Length==2&&first.Gap.Id!=next.Gap.Id&&first.Gap.Episode==next.Gap.Episode&&
            first.Gap.Season==next.Gap.Season&&digest==MediaEngine.Hash(next.ExpectedPath)&&tail!=digest,
            "两番同季同集号，投递名不同但正片字节完全相同");
        Test(await db.PollInbox(ct)&&await db.PollInbox(ct)&&db.Inbox().All(i=>i.Status=="复检")&&
            db.Inbox().Select(i=>i.Signature).Distinct().Count()==2&&db.Intakes().Count==0,
            "不同文件时间分别等待稳定，不在初读提前判重或交接");
        await Task.Delay(2200,ct);
        Test(await db.PollInbox(ct)&&db.WeekIntakeHistory().Single() is {Handed:1,Pending:1}&&
            db.Intakes().Single().Show==first.Gap.Id,"首份稳定正片进入接收队列，另一番仍在复检");
        if(!await db.PollInbox(ct))throw new InvalidOperationException("第二份正片未复检");
        var batch=db.WeekIntakeHistory().Single();
        var duplicate=batch.Items.Single(i=>i.Id==next.Id);
        var original=batch.Items.Single(i=>i.Id==first.Id);
        Test(batch is {Handed:1,Pending:0}&&duplicate is {Status:"待核实",IntakeId:0}&&
            duplicate.Note.Contains("其他周收件已接收相同内容"),"识别同批异名重复件并给出具体核实原因，不绑定错误番集");
        var intake=db.Intakes().Single();
        Test(original.IntakeId==intake.Id&&intake.Show==original.Show&&intake.Digest==digest&&
            intake.Source==first.ExpectedPath&&intake.TailHash==tail&&db.RenderJobs().Count==0&&
            db.Deliveries().Count==0&&db.Submissions().Count==0,"回滚第二次入队，保留首件指纹与来源，不生成额外任务");
        Test(!await db.PollInbox(ct)&&db.WeekIntakeHistory().Single().Items.SequenceEqual(batch.Items),
            "后续轮询不自动重投待核实项");
        using(var split=new ReceiveSandbox(temp,fixture,ffmpeg)){
            var d=split.Db;
            File.Copy(s.Tail,split.Tail,true);
            foreach(var show in new[]{"WeekA40","WeekB40"}){
                var plan=split.Board();
                var id=d.EnrollWeek(d.PreviewWeekEnrollment(plan,plan.Filter("可投递",show),split.Folder,split.Tail),[]).Single();
                File.Copy(first.ExpectedPath,d.Inbox().Single(i=>i.Id==id).ExpectedPath);
            }
            await d.PollInbox(ct);await d.PollInbox(ct);
            await Task.Delay(2200,ct);await d.PollInbox(ct);await d.PollInbox(ct);
            var groups=d.WeekIntakeHistory();
            Test(groups.Length==2&&groups.Sum(x=>x.Handed)==1&&groups.Sum(x=>x.Pending)==0&&
                groups.SelectMany(x=>x.Items).Single(x=>x.Status=="待核实").Note.Contains("其他周收件")&&
                d.Intakes().Single().Digest==digest,"分两批登记的同内容正片也不重复交接");
            d.Stop();
        }
        using(var missing=new ReceiveSandbox(temp,fixture,ffmpeg)){
            var d=missing.Db;
            var ids=d.EnrollWeek(missing.Preview(),[]);
            using var sql=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+missing.Database+";Pooling=False");
            sql.Open();
            using var bad=sql.CreateCommand();
            bad.CommandText="DELETE FROM shelf_receipt WHERE inbox=$id; UPDATE shelf_receipt SET route='null';";
            bad.Parameters.AddWithValue("$id",ids.First());
            bad.ExecuteNonQuery();
            bool refused=false;
            try{d.WeekIntakeHistory();}catch(InvalidDataException){refused=true;}
            Test(refused&&await d.PollInbox(ct)&&await d.PollInbox(ct)&&d.Inbox().All(i=>i.Status=="待核实")&&
                !d.Intakes().Any(),"来源凭据缺行或为空时拒绝查看损坏历史，不降级到无来源收件");
            d.Stop();
        }
        db.Stop();
        using var again=new Store(s.Database);
        Test(again.Control().Intent=="stopped"&&!await again.PollInbox(ct)&&
            again.WeekIntakeHistory().Single().Items.SequenceEqual(batch.Items)&&again.Intakes().Single().Id==intake.Id&&
            watches.All(i=>MediaEngine.Hash(i.ExpectedPath)==digest)&&MediaEngine.Hash(s.Tail)==tail,
            "停机重开保留首件和冲突记录，两个投递文件及尾段原样保留");
    }
}
