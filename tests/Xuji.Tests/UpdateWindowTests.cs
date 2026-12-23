using Xuji.Core;

static class UpdateWindowTests {
    public static Task Run(string temp,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"追番更新时间 · "+label);
        var sh=TimeSpan.FromHours(8);
        var monday=new DateTimeOffset(2026,12,14,0,0,0,sh);
        var utc=monday.ToUniversalTime();
        Test(UpdateWindow.Next(utc.AddTicks(-1),1,0,0).EqualsExact(monday),"上海跨周午夜前一刻，下一次为周一零点");
        Test(UpdateWindow.Next(utc,1,0,0)==monday.AddDays(7),"周计划整点严格取下周");
        Test(UpdateWindow.Next(utc,0,0,0)==monday.AddDays(1),"每日计划整点严格取明天");
        Test(UpdateWindow.Next(utc,7,23,59)==monday.AddDays(7).AddMinutes(-1),"周日编号 7 及最后一分钟");
        Test(UpdateWindow.Due(utc,null,1,0,0)?.EqualsExact(monday)==true,"使用上海日期判定到期，返回 +08:00");
        Test(UpdateWindow.Due(utc,null,7,23,59)==null&&UpdateWindow.Due(utc,null,0,23,59)==null,"不补前日计划");
        Test(UpdateWindow.Due(utc.AddDays(1).AddTicks(-1),utc.AddTicks(-1),1,0,0)==monday,"当日稍晚仍可执行一次");
        Test(UpdateWindow.Due(utc.AddHours(10),utc,1,0,0)==null,"同一时点跨时区不重放");
        Test(UpdateWindow.Due(utc.AddHours(10),utc.AddMinutes(1),0,0,0)==null,"错过整点但执行过的当日计划不重放");
        Test(UpdateWindow.Due(utc,utc.AddDays(7),1,0,0)==null,"时钟回拨不重放高水位之前的计划");
        Test(UpdateWindow.Due(utc.AddDays(1),utc,0,0,0)==monday.AddDays(1),"次日更新不被前一天阻塞");
        Test(UpdateWindow.Next(new DateTimeOffset(2024,2,28,23,59,59,sh),4,0,0)==
            new DateTimeOffset(2024,2,29,0,0,0,sh),"跨闰日按实际周四计算");
        static bool Invalid(Action action){
            try{action();return false;}catch(ArgumentOutOfRangeException){return true;}
        }
        foreach(var (day,hour,minute) in new[]{(-1,0,0),(8,0,0),(0,-1,0),(0,24,0),(0,0,-1),(0,0,60)})
            Test(Invalid(()=>UpdateWindow.Next(utc,day,hour,minute))&&Invalid(()=>UpdateWindow.Due(utc,null,day,hour,minute)),
                $"拒绝越界 {day}/{hour}/{minute}");
        return Task.CompletedTask;
    }
}
