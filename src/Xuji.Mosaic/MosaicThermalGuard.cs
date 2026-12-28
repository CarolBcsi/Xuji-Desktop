namespace Xuji.Mosaic;

internal sealed class MosaicGpuException(string message):Exception(message);
internal readonly record struct GpuReading(int Temperature,int? Margin);

// Per helper, single synchronous frame loop. Pace individual submissions,
// including warm-ups, without changing clocks or other programs' settings.
internal sealed class MosaicThermalGuard(Func<GpuReading> read,Action<int> delay,Func<long> clock,Action<string> progress) {
    long next;
    int temperature,rise;
    long windowStart;
    int baseline;
    bool sampled;
    internal void Check(bool force=false){
        if(!force&&sampled&&clock()<next)return;
        int waits=0;
        while(true){
            var sample=read();
            temperature=sample.Temperature;
            long now=clock();
            if(!sampled||now-windowStart>=2000){
                baseline=temperature;
                windowStart=now;
            }
            rise=Math.Max(0,temperature-baseline);
            baseline=Math.Min(temperature,baseline);
            if(temperature is <1 or >120||sample.Margin is < -50 or >120)
                throw new MosaicGpuException("显卡温度读数无效，本次打码已停止。");
            if(temperature>=80||sample.Margin<=6)
                throw new MosaicGpuException($"显卡温度 {temperature}°C 或温度余量过低，本次打码已停止。");
            bool hot=temperature>=74||sample.Margin<=12;
            bool cool=temperature<=68&&(sample.Margin==null||sample.Margin>=16);
            if(waits==0?!hot:cool)break;
            if(waits>=120)
                throw new MosaicGpuException("等待两分钟后显卡仍未冷却，本次打码已停止。");
            if(waits++%10==0)progress($"显卡 {temperature}°C · 等待降温，保留当前帧");
            delay(1000);
        }
        if(waits!=0)progress($"显卡已降至 {temperature}°C · 继续打码");
        sampled=true;
        next=clock()+100;
    }
    internal static int Gap(long elapsed,bool heavy,int temp,int rise=0){
        // Ramp gradually before the cooling threshold, even while the
        // absolute temperature is moderate but climbing quickly.
        int pressure=Math.Clamp(temp-64,0,10)+Math.Clamp(rise,0,6)*2;
        int multiplier=(heavy?4:2)+pressure;
        return (int)Math.Clamp(Math.Clamp(elapsed,1,1000)*multiplier,(heavy?12:3)+pressure,1000);
    }
    internal void Infer(bool heavy,Action dispatch){
        Check();
        long start=clock();
        dispatch();
        long elapsed=clock()-start;
        Check(heavy);
        delay(Gap(elapsed,heavy,temperature,rise));
    }
}
