using Xuji.Core;
public static class ReceiveHandoffTests {
    public static async Task Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"周分批交接 · "+label);
        using var s=new ReceiveSandbox(temp,fixture,ffmpeg);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var ct=timeout.Token;
        var db=s.Db;
        async Task Generate(string path,string color)=>await MediaEngine.Run(ffmpeg,["-v","error","-nostdin","-y",
            "-f","lavfi","-i",$"color={color}:size=1920x1080:rate=24","-f","lavfi","-i","sine=frequency=220",
            "-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",path],ct);
        await Generate(s.Tail,"navy");
        db.EnrollWeek(s.Preview(),["WeekA40"]);
        var watches=db.Inbox().OrderBy(i=>i.Id).ToArray();
        var a=watches.Single(x=>x.Bind);
        var b=watches.Single(x=>!x.Bind);
        await Generate(a.ExpectedPath,"white");
        await db.PollInbox(ct);await db.PollInbox(ct);
        await Task.Delay(2200,ct);
        await db.PollInbox(ct);
        var original=db.WeekIntakeHistory().Single();
        var first=original.Items.Single(i=>i.Id==a.Id);
        Test(original is {Handed:1,Pending:1}&&first.IntakeId>0&&db.CancelWeekIntake(original)==1&&db.Intakes().Single().Id==first.IntakeId,
            "保留先到的交接单，只撤另一番的等待");
        await Generate(b.ExpectedPath,"teal");
        Test(!await db.PollInbox(ct)&&db.Intakes().Count==1,"撤销后的迟到件不自动接收");
        var again=s.Preview();
        var line=again.Items.Single();
        Test(line.Present&&line.Row.Show==b.Gap.Id&&!line.Row.CanBind&&db.EnrollWeek(again,[]).Single()!=b.Id,
            "新预检只接续迟到的缺集，不复制其他番的模拟投稿许可");
        await db.PollInbox(ct);await Task.Delay(2200,ct);await db.PollInbox(ct);
        var final=db.WeekIntakeHistory();
        Test(final.Length==2&&final.All(x=>x.Handed==1&&x.Pending==0)&&final[0].Bound==0&&final[1].Items.Contains(first)&&
            db.Intakes().Count==2&&db.Submissions().Count==0&&db.Intakes().Select(x=>x.Digest).ToHashSet()
                .SetEquals(new[]{MediaEngine.Hash(a.ExpectedPath),MediaEngine.Hash(b.ExpectedPath)}),
            "两次登记各自只交接一次，未冒用历史授权或写入平台");
        db.Stop();
    }
}
