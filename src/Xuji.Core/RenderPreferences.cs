namespace Xuji.Core;

public enum RenderSpeed { Balanced=0, Fast=1, Quality=2 }

public sealed record RenderPreferences(bool PreferCopy=true,int Factor=26){
    // Missing Route in an older snapshot always means Standard. New work opts in here.
    public static RenderPreferences Default {get;}=new(){Route=RenderRoute.Nvenc};
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public TimelineRecipe Timeline {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public RenderRoute Route {get;init;}
    // A missing speed is the original P4 setting. Keep old serialized receipts stable.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public RenderSpeed Speed {get;init;}=RenderSpeed.Balanced;
}

public sealed partial class Store {
    void InitRenderPreferences(){
        Exec("""
        CREATE TABLE IF NOT EXISTS render_preferences(
            id INTEGER PRIMARY KEY CHECK(id=1),
            prefer_copy INTEGER NOT NULL CHECK(prefer_copy IN (0,1)),
            factor INTEGER NOT NULL CHECK(factor BETWEEN 1 AND 51));
        CREATE TABLE IF NOT EXISTS render_job_preferences(
            job_id INTEGER PRIMARY KEY CHECK(job_id>0),
            prefer_copy INTEGER NOT NULL CHECK(prefer_copy IN (0,1)),
            factor INTEGER NOT NULL CHECK(factor BETWEEN 1 AND 51));
        CREATE TABLE IF NOT EXISTS render_speeds(
            job_id INTEGER PRIMARY KEY CHECK(job_id>=0),
            speed INTEGER NOT NULL CHECK(speed BETWEEN 0 AND 2));
        """);
        // v1 constrains routes to 0..2. Leave it intact and copy only once, including
        // the old jobs. Only the global Standard preference (id 0) becomes NVENC.
        if(MigrationTable("render_routes_v2"))return;
        Exec("SAVEPOINT render_routes_upgrade");
        try{
            Exec("""
                CREATE TABLE IF NOT EXISTS render_routes_v2(
                    job_id INTEGER PRIMARY KEY CHECK(job_id>=0),
                    route INTEGER NOT NULL CHECK(route BETWEEN 0 AND 3));
                """);
            if(MigrationTable("render_routes"))
                Exec("""
                    INSERT OR IGNORE INTO render_routes_v2(job_id,route)
                    SELECT job_id,CASE WHEN job_id=0 AND route=0 THEN 3 ELSE route END FROM render_routes
                    """);
            Exec("RELEASE render_routes_upgrade");
        }catch{
            Exec("ROLLBACK TO render_routes_upgrade; RELEASE render_routes_upgrade");
            throw;
        }
    }

    static RenderPreferences ValidatePreferences(RenderPreferences value){
        ArgumentNullException.ThrowIfNull(value);
        if(!Enum.IsDefined(value.Route))throw new InvalidDataException("出片处理方式未知。");
        if(!Enum.IsDefined(value.Speed))throw new InvalidDataException("未知显卡编码速度。");
        if(!Enum.IsDefined(value.Timeline))throw new InvalidDataException("未知配方。");
        if(value.Factor is <1 or >51)
            throw new ArgumentOutOfRangeException(nameof(value.Factor),"编码质量参数只接受 1 到 51 的整数。");
        return value;
    }

    RenderPreferences ReadRenderPreferences(long? jobId){
        InitRenderPreferences();
        // Each job looks up its own immutable record. Never inherit the current
        // global speed when an older job has no speed row.
        using var routeQuery=Cmd("""
            SELECT (SELECT route FROM render_routes_v2 WHERE job_id=$0),
                   (SELECT speed FROM render_speeds WHERE job_id=$0)
            """,jobId??0);
        RenderRoute route;
        RenderSpeed speed;
        using(var config=routeQuery.ExecuteReader()){
            config.Read();
            route=config.IsDBNull(0)?(jobId.HasValue?RenderRoute.Standard:RenderPreferences.Default.Route)
                :(RenderRoute)config.GetInt32(0);
            speed=config.IsDBNull(1)?RenderSpeed.Balanced:(RenderSpeed)config.GetInt32(1);
        }
        using var cmd=jobId is long id?
            Cmd("SELECT prefer_copy,factor FROM render_job_preferences WHERE job_id=$0",id):
            Cmd("SELECT prefer_copy,factor FROM render_preferences WHERE id=1");
        using var row=cmd.ExecuteReader();
        // An unversioned job predates fast mode: never apply newer defaults retroactively.
        if(!row.Read())return jobId.HasValue?new(false,26):ValidatePreferences(RenderPreferences.Default with{Route=route,Speed=speed});
        var flag=row.GetInt32(0);
        if(flag is not (0 or 1))throw new InvalidDataException("出片模式异常，需核对设置。");
        return ValidatePreferences(new(flag==1,row.GetInt32(1)){Route=route,Speed=speed});
    }
    public RenderPreferences GetRenderPreferences()=>ReadRenderPreferences(null);

    public void SetRenderPreferences(RenderPreferences value){
        ValidatePreferences(value);
        if(value.Timeline!=TimelineRecipe.Short)throw new InvalidOperationException("长版与历史配方只能逐批确认，不能设为默认。");
        Atomic(()=>{
            if(Control().Intent!="stopped")throw new InvalidOperationException("请先全部停止，再修改出片设置。");
            var before=GetRenderPreferences();
            if(before==value)return false;
            Exec("""
                INSERT INTO render_preferences VALUES(1,$0,$1)
                ON CONFLICT(id) DO UPDATE SET prefer_copy=excluded.prefer_copy,factor=excluded.factor
                """,value.PreferCopy,value.Factor);
            Exec("INSERT OR REPLACE INTO render_routes_v2 VALUES(0,$0)",(int)value.Route);
            Exec("INSERT OR REPLACE INTO render_speeds VALUES(0,$0)",(int)value.Speed);
            Event("RENDER_PREFERENCES",$"新任务出片设置：{before.Description()} → {value.Description()}");
            return true;
        });
    }

    // Called inside the transaction which inserts render_jobs. Never replace a prior recipe on retry.
    internal void FreezeRenderPreferences(long jobId,RenderPreferences value){
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(jobId);
        ValidatePreferences(value);
        InitRenderPreferences();
        using var c=Cmd("""
            INSERT INTO render_job_preferences(job_id,prefer_copy,factor)
                SELECT id,$1,$2 FROM render_jobs WHERE id=$0
            ON CONFLICT(job_id) DO NOTHING
            """,jobId,value.PreferCopy,value.Factor);
        if(c.ExecuteNonQuery()==1){
            Exec("INSERT INTO render_routes_v2 VALUES($0,$1)",jobId,(int)value.Route);
            Exec("INSERT INTO render_speeds VALUES($0,$1)",jobId,(int)value.Speed);
            return;
        }
        using var exists=Cmd("SELECT 1 FROM render_job_preferences WHERE job_id=$0",jobId);
        if(exists.ExecuteScalar()==null)throw new InvalidOperationException("出片任务不存在，无法保存任务设置。");
        if(PreferencesForRender(jobId)!=value)throw new InvalidOperationException("任务出片设置已经锁定，禁止改写。");
    }

    public RenderPreferences PreferencesForRender(long jobId){
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(jobId);
        return ReadRenderPreferences(jobId) with{Timeline=BatchTimeline(jobId)};
    }
}
