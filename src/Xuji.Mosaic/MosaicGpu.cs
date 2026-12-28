using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace Xuji.Mosaic;

// DirectML numbers DXGI adapters, CUDA and NVENC number NVIDIA devices.
// Require a single NVIDIA device so all three use the same physical card.
internal static class MosaicGpu {
    internal const string NoFallbackKey="session.disable_cpu_ep_fallback",NoFallbackValue="1";
    // No global start threshold. Each session competes for space only when needed.
    internal static string[] Encode=>["-c:v","h264_nvenc","-gpu","0","-preset","p4","-rc","vbr","-cq","17","-b:v","0"];
    internal static string[] Decode=>["-hwaccel","cuda","-hwaccel_device","0"];
    internal static void RequireGpu(bool enabled){
        if(!enabled)throw new InvalidDataException("打码仅支持显卡推理，已禁用 CPU 回退。");
    }
    internal static int Select(IReadOnlyList<(uint Vendor,long Luid)> adapters,long cuda){
        int result=-1;
        for(int i=0;i<adapters.Count;i++)if(adapters[i]==(0x10de,cuda)&&cuda!=0){
            if(result!=-1)return -1;
            result=i;
        }
        return result;
    }
    internal static bool Ready(long freeMiB,long requestedMiB)=>freeMiB>=requestedMiB+Math.Clamp(requestedMiB/4,128,256);

    [DllImport("dxgi.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int CreateDXGIFactory(in Guid iid,out IntPtr factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int EnumAdapters(IntPtr factory,uint index,out IntPtr adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetDesc(IntPtr adapter,IntPtr desc);
    static T Method<T>(IntPtr obj,int slot) where T:Delegate=>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj),slot*IntPtr.Size));
    [DllImport("nvcuda.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int cuInit(uint flags);
    [DllImport("nvcuda.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int cuDeviceGet(out int device,int ordinal);
    [DllImport("nvcuda.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int cuDeviceGetLuid(out long luid,out uint mask,int device);
    static int FindAdapter(){
        if(cuInit(0)!=0||cuDeviceGet(out int device,0)!=0||cuDeviceGetLuid(out long luid,out _,device)!=0)
            throw new MosaicGpuException("无法核对 CUDA 与 DirectML 使用的显卡。");
        Guid iid=new("7b7166ec-21c7-44ae-b21a-c9ae321ae369");
        Marshal.ThrowExceptionForHR(CreateDXGIFactory(in iid,out var factory));
        try{
            var enumerate=Method<EnumAdapters>(factory,7);
            List<(uint Vendor,long Luid)> ids=[];
            for(uint i=0;;i++){
                int result=enumerate(factory,i,out var adapter);
                if(result==unchecked((int)0x887A0002))break; // DXGI_ERROR_NOT_FOUND
                Marshal.ThrowExceptionForHR(result);
                try{
                    var desc=Marshal.AllocHGlobal(512);
                    try{
                        Marshal.ThrowExceptionForHR(Method<GetDesc>(adapter,8)(adapter,desc));
                        // DXGI_ADAPTER_DESC on win-x64: WCHAR[128], 4 UINT,
                        // 3 SIZE_T, LUID. A virtual display can copy VendorId.
                        ids.Add(((uint)Marshal.ReadInt32(desc,256),Marshal.ReadInt64(desc,296)));
                    }finally{Marshal.FreeHGlobal(desc);}
                }finally{Marshal.Release(adapter);}
            }
            int index=Select(ids,luid);
            if(index<0)throw new MosaicGpuException("无法唯一定位 CUDA 对应的 DirectML 显卡。");
            return index;
        }finally{Marshal.Release(factory);}
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Memory {public ulong Total,Free,Used;}
    [DllImport("nvml.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int nvmlInit_v2();
    [DllImport("nvml.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport("nvml.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int nvmlDeviceGetHandleByIndex_v2(uint index,out IntPtr handle);
    [DllImport("nvml.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int nvmlDeviceGetMemoryInfo(IntPtr handle,out Memory memory);
    [StructLayout(LayoutKind.Sequential)]
    struct Margin {public uint Version;public int Degrees;}
    [DllImport("nvml.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int nvmlDeviceGetTemperature(IntPtr handle,uint sensor,out uint value);
    [DllImport("nvml.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int nvmlDeviceGetMarginTemperature(IntPtr handle,ref Margin margin);

    internal static readonly MosaicThermalGuard Thermal=new(ReadTemperature,Thread.Sleep,()=>Environment.TickCount64,Console.WriteLine);
    internal static GpuReading ReadTemperature(){
        var device=Card.Value.Handle;
        if(nvmlDeviceGetTemperature(device,0,out var temp)!=0)
            throw new MosaicGpuException("无法读取显卡温度，已停止本次打码。");
        var margin=new Margin{Version=(1U<<24)|(uint)Marshal.SizeOf<Margin>()};
        try{
            int result=nvmlDeviceGetMarginTemperature(device,ref margin);
            if(result==0)return new((int)temp,margin.Degrees);
            if(result!=3)throw new MosaicGpuException("读取显卡温度余量失败，已停止本次打码。");
        }catch(EntryPointNotFoundException){ /* Older NVML only has the absolute sensor. */ }
        return new((int)temp,null);
    }

    static readonly Lazy<(int Index,IntPtr Handle)> Card=new(()=>{
        int index=FindAdapter();
        static void Require(int result,string op){
            if(result!=0)throw new MosaicGpuException($"显卡监测{op}失败 (NVML {result})。");
        }
        Require(nvmlInit_v2(),"初始化");
        Require(nvmlDeviceGetCount_v2(out uint count),"设备计数");
        if(count!=1)throw new MosaicGpuException("未识别到唯一的 NVIDIA 显卡，打码未启动。");
        Require(nvmlDeviceGetHandleByIndex_v2(0,out var device),"获取设备");
        return (index,device);
    });
    internal static long FreeMiB(){
        try{
            if(nvmlDeviceGetMemoryInfo(Card.Value.Handle,out var info)==0&&info.Total>0&&info.Free<=info.Total)
                return (long)(info.Free>>20);
        }catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException or COMException){
            throw new MosaicGpuException("显卡驱动或显存监测不可用，打码未启动。");
        }
        throw new MosaicGpuException("无法确认显卡剩余显存，已停止本集打码。");
    }
    internal static SessionOptions CreateOptions(int width,int height){
        Thermal.Check(true);
        var settings=new SessionOptions{
            ExecutionMode=ExecutionMode.ORT_SEQUENTIAL,EnableMemoryPattern=false,IntraOpNumThreads=1
        };
        try{
            settings.AddFreeDimensionOverrideByName("batch",1);
            settings.AddFreeDimensionOverrideByName("height",height);
            settings.AddFreeDimensionOverrideByName("width",width);
            settings.AddSessionConfigEntry(NoFallbackKey,NoFallbackValue);
            settings.AppendExecutionProvider_DML(Card.Value.Index);
            return settings;
        }catch{settings.Dispose();throw;}
    }
}

// All inference callbacks in a single video are synchronous. Only unload
// between calls, never while DirectML is using an input or output tensor.
internal sealed class ModelPool(Func<long> available,Action<string> progress,Action<int> delay) {
    readonly List<Action> coldestFirst=[];
    long nextCheck;
    internal void Prepare(Action? release,long cost){
        bool resident=release!=null&&coldestFirst.Remove(release);
        if(resident&&Environment.TickCount64<nextCheck){
            coldestFirst.Add(release!);
            return;
        }
        long free=available();
        int attempts=0;
        while(!MosaicGpu.Ready(free,resident?0:cost)){
            if(coldestFirst.Count>0){
                coldestFirst[0]();
                coldestFirst.RemoveAt(0);
            }else if(resident){
                release!();
                resident=false;
            }else{
                if(attempts++%6==0)progress($"显存波动 · 当前可用 {free} MiB，等待本步所需空间，自动续做");
                delay(2000);
            }
            free=available();
        }
        if(attempts>0)progress($"显存恢复 · 当前可用 {free} MiB，继续处理本帧");
        if(release!=null)coldestFirst.Add(release);
        nextCheck=Environment.TickCount64+500;
    }
    internal void Forget(Action release)=>coldestFirst.Remove(release);
}

// Replaying a verified trace skips the base graphs entirely. Under pressure
// reload evicted graphs only if a later frame actually needs them.
internal sealed class OnDemand<T>(ModelPool pool,long cost,Func<T> factory):IDisposable where T:class,IDisposable {
    T? item;
    bool disposed;
    void Unload(){item?.Dispose();item=null;}
    internal T Value{
        get{
            ObjectDisposedException.ThrowIf(disposed,this);
            pool.Prepare(Unload,cost);
            try{return item??=factory();}
            catch{pool.Forget(Unload);throw;}
        }
    }
    public void Dispose(){
        pool.Forget(Unload);
        Unload();
        disposed=true;
    }
}
