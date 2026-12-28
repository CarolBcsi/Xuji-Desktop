using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Xuji.Core;

internal readonly record struct ProgrammeAdLine(string Text, float Left, float Top, float Right, float Bottom);

internal interface IProgrammeAdOcr : IDisposable
{
    ProgrammeAdLine[] Read(byte[] gray, int width, int height, CancellationToken stop);
}

// The portable net10.0 Core is shared by Desktop and Worker. Use Windows' local OCR
// language pack over its documented WinRT ABI without carrying a second runtime,
// a WinMD reference or an external script. All COM references stay on one MTA thread.
[SupportedOSPlatform("windows")]
internal sealed class ProgrammeAdOcr : IProgrammeAdOcr
{
    [DllImport("combase.dll")] static extern int RoInitialize(uint apartment);
    [DllImport("combase.dll")] static extern void RoUninitialize();
    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int WindowsCreateString(string value, int length, out nint handle);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(nint value);
    [DllImport("combase.dll")] static extern nint WindowsGetStringRawBuffer(nint value, out int length);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(nint name, ref Guid iid, out nint factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Get(nint self, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetInt(nint self, out int value);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public float X, Y, Width, Height; }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Bounds(nint self, out Rect value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Call(nint self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Create(nint self, nint arg, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int MakeBuffer(nint self, uint size, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetLength(nint self, uint size);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CopyBitmap(nint self, nint buffer,
        int pixelFormat, int width, int height, out nint value);

    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr, -1);
    static nint Valid(nint p) => p != 0 ? p : throw new InvalidDataException("OCR 未返回有效对象");
    // Slots 0..2 belong to IUnknown and 3..5 to IInspectable. IBufferByteAccess
    // derives directly from IUnknown, so its Buffer method starts at slot 3.
    static T Method<T>(nint p, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(Valid(p)), index * IntPtr.Size));

    readonly struct Local(nint pointer) : IDisposable
    {
        internal readonly nint P = Valid(pointer);
        public void Dispose() => Marshal.Release(P);
    }

    static nint Factory(string name, string iid)
    {
        Check(WindowsCreateString(name, name.Length, out var key));
        try
        {
            var guid = Guid.Parse(iid);
            Check(RoGetActivationFactory(key, ref guid, out var factory));
            return Valid(factory);
        }
        finally { WindowsDeleteString(key); }
    }

    static Local As(nint p, string iid)
    {
        var guid = Guid.Parse(iid);
        Check(Marshal.QueryInterface(p, in guid, out var obj));
        return new(obj);
    }

    static nint ChineseEngine()
    {
        using var languages = new Local(Factory("Windows.Globalization.Language", "9b0252ac-0c27-44f8-b792-9793fb66c63e"));
        using var ocr = new Local(Factory("Windows.Media.Ocr.OcrEngine", "5bffa85a-3384-3540-9940-699120d428a8"));
        foreach (var lang in new[] { "zh-Hans-CN", "zh-Hant-TW", "zh-Hant-HK" })
        {
            Check(WindowsCreateString(lang, lang.Length, out var key));
            try
            {
                Check(Method<Create>(languages.P, 6)(languages.P, key, out var lp));
                using var language = new Local(lp);
                Check(Method<Create>(ocr.P, 9)(ocr.P, language.P, out var engine));
                if (engine != 0) return engine;
            }
            finally { WindowsDeleteString(key); }
        }
        throw new NotSupportedException("本机未安装中文 OCR 语言包");
    }

    nint engine, pixels, buffer, bitmaps, access;
    readonly int capacity;
    bool initialized;

    public ProgrammeAdOcr(int capacity)
    {
        this.capacity = capacity;
        Check(RoInitialize(1)); // RO_INIT_MULTITHREADED
        initialized = true;
        try
        {
            engine = ChineseEngine();
            bitmaps = Factory("Windows.Graphics.Imaging.SoftwareBitmap", "df0385db-672f-4a9d-806e-c2442f343e86");
            using var buffers = new Local(Factory("Windows.Storage.Streams.Buffer", "71af914d-c10f-484b-bc50-14bc623b3a27"));
            Check(Method<MakeBuffer>(buffers.P, 6)(buffers.P, checked((uint)capacity), out buffer));
            var iid = Guid.Parse("905a0fef-bc53-11df-8c49-001e4fc686da");
            Check(Marshal.QueryInterface(buffer, in iid, out access));
            Check(Method<Get>(access, 3)(access, out pixels));
            Valid(pixels);
        }
        catch { Dispose(); throw; }
    }

    public ProgrammeAdLine[] Read(byte[] gray, int width, int height, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var count = checked(width * height);
        if (width < 1 || height < 1 || count > capacity || count > gray.Length) throw new ArgumentOutOfRangeException();
        Check(Method<SetLength>(buffer, 8)(buffer, (uint)count));
        Marshal.Copy(gray, 0, pixels, count);
        Check(Method<CopyBitmap>(bitmaps, 9)(bitmaps, buffer, 62 /* Gray8 */, width, height, out var bmp));
        using var bitmap = new Local(bmp);
        Check(Method<Create>(engine, 6)(engine, bitmap.P, out var operation));
        using var asyncOp = new Local(operation);
        using var info = As(asyncOp.P, "00000036-0000-0000-c000-000000000046"); // IAsyncInfo
        var status = Method<GetInt>(info.P, 7);
        var timer = Stopwatch.StartNew();
        while (true)
        {
            Check(status(info.P, out var state));
            if (state != 0) break; // GetResults propagates the precise failure.
            if (timer.Elapsed >= TimeSpan.FromSeconds(7) || stop.WaitHandle.WaitOne(5))
            {
                _ = Method<Call>(info.P, 9)(info.P);
                stop.ThrowIfCancellationRequested();
                throw new TimeoutException("单帧 OCR 超时");
            }
        }
        Check(Method<Get>(asyncOp.P, 8)(asyncOp.P, out var value));
        using var result = new Local(value);
        return Lines(result.P, stop);
    }

    // Keep geometry from this same recognition pass. Flattening IOcrResult.Text
    // would mix an unrelated corner logo with subtitles on the opposite edge.
    static ProgrammeAdLine[] Lines(nint result, CancellationToken stop)
    {
        Check(Method<Get>(result, 6)(result, out var source));
        using var lines = new Local(source);
        Check(Method<GetInt>(lines.P, 7)(lines.P, out var count));
        if (count is < 0 or > 512) throw new InvalidDataException();
        var output = new List<ProgrammeAdLine>(count);
        var getLine = Method<MakeBuffer>(lines.P, 6); // IVectorView<T>.GetAt
        for (uint i = 0; i < count; i++)
        {
            stop.ThrowIfCancellationRequested();
            Check(getLine(lines.P, i, out var linePtr));
            using var line = new Local(linePtr);
            Check(Method<Get>(line.P, 6)(line.P, out var wordPtr));
            using var words = new Local(wordPtr);
            Check(Method<GetInt>(words.P, 7)(words.P, out var length));
            if (length is < 0 or > 2048) throw new InvalidDataException();
            if (length == 0) continue;
            var getWord = Method<MakeBuffer>(words.P, 6);
            float x = float.MaxValue, y = float.MaxValue, right = 0, bottom = 0;
            for (uint j = 0; j < length; j++)
            {
                Check(getWord(words.P, j, out var wp));
                using var word = new Local(wp);
                Check(Method<Bounds>(word.P, 6)(word.P, out var rect));
                x = Math.Min(x, rect.X);
                y = Math.Min(y, rect.Y);
                right = Math.Max(right, rect.X + rect.Width);
                bottom = Math.Max(bottom, rect.Y + rect.Height);
            }
            Check(Method<Get>(line.P, 7)(line.P, out var text));
            if (text != 0) output.Add(new(TakeText(text), x, y, right, bottom));
        }
        return output.ToArray();
    }

    static string TakeText(nint text)
    {
        try
        {
            var chars = WindowsGetStringRawBuffer(text, out var length);
            return Marshal.PtrToStringUni(chars, length) ?? string.Empty;
        }
        finally { WindowsDeleteString(text); }
    }

    public void Dispose()
    {
        if (!initialized) return;
        initialized = false;
        if (access != 0) Marshal.Release(access);
        if (buffer != 0) Marshal.Release(buffer);
        if (bitmaps != 0) Marshal.Release(bitmaps);
        if (engine != 0) Marshal.Release(engine);
        RoUninitialize();
    }
}
