using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void VerifyLineHistory(Store db,CreatorWorkspace pane){
        var clean=new ProgrammeAdReport(ProgrammeAdState.NoEvidence,"抽检",80,[],TimeSpan.Zero);
        var original=PlaybackLineBlocklist.Read();
        db.RecordInspection("FSDM","原站","星港",1,new string('A',64),clean);
        using(var cx=new SqliteConnection("Data Source="+RuntimePaths.Database)){
            cx.Open();
            using var seed=cx.CreateCommand();
            seed.CommandText="""
                UPDATE playback_inspection SET checked=3001;
                WITH RECURSIVE rows(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM rows WHERE n<1025)
                INSERT INTO playback_inspection
                    SELECT 'AniCh','子源 测试'||n,printf('%064X',n),'历史',n,'简中','检测到广告',80,15,n FROM rows;
                WITH RECURSIVE rows(n) AS (VALUES(2) UNION ALL SELECT n+1 FROM rows WHERE n<1999)
                INSERT INTO playback_inspection
                    SELECT 'FSDM','原站',printf('%064X',n),'星港',n,'简中','抽检未见广告',80,-1,n+3000 FROM rows;
                """;
            seed.ExecuteNonQuery();
        }
        db.RecordInspection("FSDM","原站","星港",2000,new string('B',64),clean);
        CreatorReply? Read(int offset,int limit)=>pane.HandleMcpSourceControl(
            new("list_source_lines",JsonSerializer.SerializeToElement(new{offset,limit})));
        if(Read(-1,50) is not {Ok:false}||Read(0,51) is not {Ok:false}||Read(0,0) is not {Ok:false})
            throw new Exception("线路检测分页未限制无效参数");
        var episodes=new HashSet<(string,int)>();
        for(int offset=0;offset<=3050;offset+=50){
            if(Read(offset,50) is not {Ok:true,Snapshot:{} snapshot})throw new Exception("分页失败 "+offset);
            var page=JsonSerializer.SerializeToElement(snapshot,JsonSerializerOptions.Web);
            var lines=page.GetProperty("lines");
            if(page.GetProperty("total").GetInt32()!=3024||page.GetProperty("offset").GetInt32()!=offset||
                lines.GetArrayLength()!=Math.Clamp(3024-offset,0,50))throw new Exception("分页范围异常 "+offset);
            foreach(var row in lines.EnumerateArray()){
                var source=row.GetProperty("source").GetString()!;
                int ep=row.GetProperty("episode").GetInt32();
                if(!episodes.Add((source,ep))||source!=(offset<2000?"FSDM":"AniCh")||row.GetProperty("blocked").GetBoolean())
                    throw new Exception("重复、顺序错误或历史阳性误报当前封禁");
            }
        }
        if(episodes.Count!=3024||episodes.Contains(("AniCh",1))||!episodes.Contains(("AniCh",2))||
           !PlaybackLineBlocklist.Read().SequenceEqual(original))throw new Exception("线路证据留存上限或人工黑名单变化");
        Console.WriteLine("PASS 线路检测 3024 条分 61 页完整回读，越界页为空，未改黑名单");
    }
}
