using System.Diagnostics;
using System.Reflection;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed record CreatorProcessIdentity(string AppVersion,string BuildKind,int ProcessId,
    string InstanceId,DateTimeOffset StartedAt,string PipeProtocolVersion) {
    internal static CreatorProcessIdentity Current {get;}=Create();
    static CreatorProcessIdentity Create(){
        var assembly=typeof(CreatorProcessIdentity).Assembly;
        string version=Store.InstalledVersion??assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ??assembly.GetName().Version?.ToString()??"unknown";
        version=version.Split('+')[0];
        using var process=Process.GetCurrentProcess();
        return new(version,RuntimePaths.IsInstalled?"installed":"development",Environment.ProcessId,
            Guid.NewGuid().ToString("N"),new DateTimeOffset(process.StartTime.ToUniversalTime()),"creator-pipe-v1");
    }
}
