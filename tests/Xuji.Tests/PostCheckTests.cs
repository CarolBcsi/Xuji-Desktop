using Xuji.Core;
using Microsoft.Data.Sqlite;
static class PostCheckTests {
 public static async Task Run(string root,string ffmpeg,string ffprobe,string main,string tail,Action<bool,string> check){
    var state=Path.Combine(root,"post.db");
    using var store=new Store(state);
    store.ConfigureEncoder(ffmpeg);
    store.SetRenderPreferences(new(){Route=RenderRoute.Standard});
    const string id="Test1";
    store.UpsertLibraryShow(id,"样片","样片",[],"128");
    foreach(var key in new[]{"tracking","download","upload"})store.SetPermission(id,key,true);
    var dst=Path.Combine(root,"release","片'一.mp4");
    var job=store.EnqueueRender(id,main,tail,dst,ffmpeg,ffprobe);
    store.SetRenderPreferences(new(false,18));
    store.StartDrill();
    await RenderQueueRunner.RunOne(state,default);
    var render=store.RenderJobs().Single();
    check(render.State=="completed"&&System.Text.Json.JsonSerializer.Deserialize<RenderEvidence>(render.Evidence) is {Recipe:"快速拼接（正片流拷贝）",Factor:26},"04-24 queue actually consumes original recipe after settings change");
    store.Stop();
    store.BindDelivery(job,2,3);
    var png=Path.Combine(root,"frame.png");
    await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-i",dst,"-frames:v","1",png]);
    var draft=new PostDraft(job,2,3,"演练","42","简介","样片，测试","自制",png,"128","1000",true);
    var events=store.Events().Count;
    var valid=await store.CheckPost(draft);
    check(valid.Count>=14&&!valid.Any(x=>x.Status=="阻止")&&valid.Any(x=>x.Status=="未接通")&&valid.Single(x=>x.Field=="目标合集").Status=="待核实","06-33 local form valid never implies platform approval");
    check(valid.Single(x=>x.Field=="简介").Status=="通过"&&valid.Single(x=>x.Field=="简介").Reason.Contains("已填写"),
        "06-33 单集简介已填写");
    var blank=await store.CheckPost(draft with{Description=""});
    check(blank.Single(x=>x.Field=="简介").Status=="通过"&&blank.Single(x=>x.Field=="简介").Reason.Contains("可留空")&&
        !blank.Any(x=>x.Status=="阻止"),"06-33 无单集简介允许空白");
    var bad=await store.CheckPost(draft with{Episode=9,Account="login",Category="0",Collection="129",Tags="重复,重复",Rights=false,Declaration="",Title="",Description=new string('字',BangumiSynopsis.EpisodeLimit+1),Cover=""});
    check(new[]{"季集","账号格式","分区","目标合集","标签","发布权利","作品声明","简介","封面"}.All(k=>bad.Any(x=>x.Field==k&&x.Status=="阻止"))&&bad.Any(x=>x.Field=="标题"&&x.Status=="提醒"),"06-33 identity form rights cover and metadata fail independently; title warning only");
    check(store.Events().Count==events&&store.Control().Intent=="stopped"&&store.Submissions().Count==0&&store.Transfers().Count==0,"06-33 preflight does not post or start a queue");
    using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=state}.ToString())){
       db.Open();using var cmd=db.CreateCommand();
       cmd.CommandText="CREATE TABLE migration_history(idx INTEGER PRIMARY KEY,show_id TEXT,episode TEXT,render TEXT,upload TEXT,state TEXT); INSERT INTO migration_history VALUES(1,'Test1','3','done','submitted','待核实');";
       cmd.ExecuteNonQuery();
    }
    store.SetPermission(id,"download",false);File.AppendAllText(dst,"changed");
    var blocked=await store.CheckPost(draft);
    check(new[]{"三项权限","成片","历史回执"}.All(k=>blocked.Any(x=>x.Field==k&&x.Status=="阻止")),"06-33 conflict with old submission, file tamper, revoked permission");
    using var cts=new CancellationTokenSource();cts.Cancel();
    var cancelled=false;
    try{await store.CheckPost(draft,cts.Token);}catch(OperationCanceledException){cancelled=true;}
    check(cancelled&&!store.Submissions().Any(),"06-33 cancelled check produces no approval or submission");
 }
}