using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // Each manifest is pinned separately, including its search and detail
    // snapshots. Hold all the pins until the whole batch commits or rolls back.
    sealed class WeekPins:IDisposable {
        readonly List<SweepFiles> sets=[];
        public SweepFiles Add(string folder,CancellationToken token){
            var files=new SweepFiles(folder,token);
            sets.Add(files);
            return files;
        }
        public void CheckLimit(){
            if(sets.Sum(x=>x.Length)>64L*1024*1024||sets.Sum(x=>x.Count)>384)
                throw new InvalidDataException("整周联搜超过 64 MiB 或 384 个输入，请分批预检。");
        }
        public void Dispose(){foreach(var set in sets)set.Dispose();}
    }

    public WeekPreview PreviewWeek(WeekSheet sheet,WeekRow[] selected,string folder,CancellationToken token=default){
        var picks=selected.ToArray();
        using var pins=new WeekPins();
        WeekPreview? preview=null;
        ReadHome(()=>preview=InspectWeek(sheet,picks,folder,pins,[],token));
        return preview!;
    }
    WeekPreview InspectWeek(WeekSheet sheet,WeekRow[] picks,string directory,WeekPins pins,
                            Dictionary<string,Dictionary<string,SweepStep>> steps,CancellationToken token){
        var selection=CheckWeek(sheet,picks,16,token);
        if(selection.Any(row=>!row.CanSearch))
            throw new InvalidOperationException("请只选择已核准关联、季度相符并开启追踪的条目。");
        var folder=ShelfFiles.Folder(directory);
        var results=new List<WeekItem>();
        var works=new Dictionary<(string,string),string>();
        var conflicts=new HashSet<string>();
        int episodeCount=0;
        foreach(var row in selection){
            token.ThrowIfCancellationRequested();
            var files=pins.Add(folder,token);
            SweepPreview current;
            try{
                var file=ShelfFiles.Manifest(folder,row.Subject.ToString(CultureInfo.InvariantCulture)+".json");
                var perShow=new Dictionary<string,SweepStep>();
                current=InspectSweep(row.Show,sheet.Season,file,files,perShow,token);
                steps.Add(row.Show,perShow);
            }catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException
                                      or JsonException or ArgumentException or FormatException){
                results.Add(new(row,null,ex is FileNotFoundException?"缺少条目清单":"清单、身份或文件异常，整批未放行"));
                pins.CheckLimit();
                continue;
            }
            pins.CheckLimit();
            episodeCount+=current.Rows.Sum(x=>x.Episodes.Length);
            if(episodeCount>100000)throw new InvalidDataException("整周联搜超过十万条映射，请分批。");
            foreach(var mapping in current.Rows.Where(r=>r.Work!=""&&r.Episodes.Length!=0)){
                var key=(mapping.Source,Work:mapping.Work.TrimEnd('/'));
                if(works.TryGetValue(key,out var other)&&other!=row.Show){
                    conflicts.Add(other);
                    conflicts.Add(row.Show);
                }
                works[key]=row.Show;
                using var q=Cmd("SELECT 1 FROM source_page WHERE provider=$0 AND chosen<>'' AND rtrim(chosen,'/')=$1 AND show<>$2 LIMIT 1",
                    mapping.Source,key.Work,row.Show);
                if(q.ExecuteScalar()!=null)conflicts.Add(row.Show);
            }
            string status=current.Rows.Any(r=>r.Status=="绑定待核")?"原线路待核":
                current.Routes.Length==0&&!current.Rows.Any(r=>r.Episodes.Length>0)?"没有确认线路":
                current.CanApply?"可写入":current.Rows.Any(r=>r.Write)?"请停止后更新映射":
                row.Weekday==0?"已映射，更新日未定":
                current.CanArm?"可按更新日观察":sheet.Intent=="stopped"?"已映射":
                current.Rows.Where(r=>r.Episodes.Length>0).All(r=>r.Note=="已有等待计划")?"已排期":"请核对模式与权限";
            if(current.Routes.Length==0&&current.Rows.Any(r=>r.Episodes.Length>0)&&status!="原线路待核")
                status+=" · 仅观察，版本已排除";
            results.Add(new(row,current,status));
        }
        token.ThrowIfCancellationRequested();
        var items=results.Select(x=>conflicts.Contains(x.Row.Show)?x with{Status="同源作品被多番占用"}:x).ToArray();
        bool valid=conflicts.Count==0&&items.All(x=>x.Sweep is {} s&&s.Rows.Any(r=>r.Episodes.Length>0)&&
            !s.Rows.Any(r=>r.Status=="绑定待核"));
        bool apply=valid&&sheet.Intent=="stopped"&&items.Any(x=>x.Sweep!.CanApply)&&
            items.All(x=>x.Updates==0||x.Sweep!.CanApply);
        bool arm=valid&&sheet.Intent=="simulation"&&items.Any(x=>x.Sweep!.CanArm)&&
            items.All(x=>x.Row.Weekday>0&&x.Updates==0&&(x.Sweep!.CanArm||x.Status.StartsWith("已排期",StringComparison.Ordinal)));
        var stamp=SweepHash(new{sheet.Stamp,folder,items,apply,arm});
        return new(sheet,folder,items,apply,arm,stamp);
    }
    public int ApplyWeek(WeekPreview preview,CancellationToken token=default)=>
        CommitWeek(preview,false,0,0,token).Writes;

    public long[] ArmWeek(WeekPreview preview,int hour,int minute,CancellationToken token=default)=>
        CommitWeek(preview,true,hour,minute,token).Plans;

    (int Writes,long[] Plans) CommitWeek(WeekPreview preview,bool schedule,int hour,int minute,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var picks=preview.Items.Select(i=>i.Row).ToArray();
        if(schedule)UpdateWindow.Next(DateTimeOffset.UtcNow,1,hour,minute);
        var steps=new Dictionary<string,Dictionary<string,SweepStep>>();
        using var pins=new WeekPins();
        return Atomic(()=>{
            var next=InspectWeek(preview.Sheet,picks,preview.Folder,pins,steps,token);
            if((schedule?!next.CanArm:!next.CanApply)||next.Stamp!=preview.Stamp||
                SweepHash(next.Items)!=SweepHash(preview.Items))
                throw new InvalidOperationException("预检不可执行，或选项、文件及权限已变化，请重新整周联搜。");
            var ids=new List<long>();
            int writes=0;
            foreach(var item in next.Items){
                token.ThrowIfCancellationRequested();
                var sweep=item.Sweep!;
                var stepsForShow=steps[item.Row.Show];
                if(schedule&&sweep.CanArm)
                    ids.AddRange(ScheduleSweep(sweep,stepsForShow,next.Folder,item.Row.Weekday,hour,minute,token));
                if(!schedule&&sweep.CanApply)
                    writes+=WriteSweep(sweep,stepsForShow,token);
            }
            token.ThrowIfCancellationRequested();
            Event(schedule?"WEEK_ARM":"WEEK_APPLY",$"第 {next.Sheet.Season} 季 · {next.Items.Length} 部 · 写入 {writes} 源 · 观察 {ids.Count} 条");
            return (writes,ids.ToArray());
        });
    }
}
