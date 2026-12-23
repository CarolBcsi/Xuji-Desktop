namespace Xuji.Core;

// Schedule in Shanghai civil time, independent of the current Windows time zone.
public static class UpdateWindow {
    static readonly TimeSpan Shanghai=TimeSpan.FromHours(8);

    static DateTimeOffset Slot(DateTimeOffset now,int weekday,int hour,int minute){
        if(weekday is <0 or >7)throw new ArgumentOutOfRangeException(nameof(weekday));
        if(hour is <0 or >23)throw new ArgumentOutOfRangeException(nameof(hour));
        if(minute is <0 or >59)throw new ArgumentOutOfRangeException(nameof(minute));
        var local=now.ToOffset(Shanghai);
        return new DateTimeOffset(local.Year,local.Month,local.Day,hour,minute,0,Shanghai);
    }

    // 0 = daily, 1..7 = Monday..Sunday. Next is strictly later than now.
    public static DateTimeOffset Next(DateTimeOffset now,int weekday,int hour,int minute){
        var today=Slot(now,weekday,hour,minute);
        int days=weekday==0?0:(weekday-(int)today.DayOfWeek+7)%7;
        if(days==0&&today<=now)days=weekday==0?1:7;
        return today.AddDays(days);
    }

    // Persist the returned slot as the high-water mark, not a local date string.
    public static DateTimeOffset? Due(DateTimeOffset now,DateTimeOffset? last,int weekday,int hour,int minute){
        var today=Slot(now,weekday,hour,minute);
        if(weekday!=0&&weekday%7!=(int)today.DayOfWeek)return null;
        if(now<today||last>=today)return null;
        return today;
    }
}
