namespace Xuji.Core;
public sealed record Permissions(bool Tracking=false, bool Download=false, bool Upload=false, bool Excluded=false)
{
 public bool CanDownload => Tracking && Download && !Excluded;
 public bool CanUpload => CanDownload && Upload;
 // Download is the remembered preference. CanDownload is the effective gate.
 // Do not resurrect an invalid historical upload bit when restoring a prerequisite.
 public Permissions SetTracking(bool value) => this with { Tracking=value, Upload=value && CanUpload };
 public Permissions SetDownload(bool value) => value && (!Tracking || Excluded)
   ? throw new InvalidOperationException("请先开启追踪并解除剔除，再开启下载。")
   : this with { Download=value, Upload=value && CanUpload };
 public Permissions SetUpload(bool value) => value && !CanDownload
   ? throw new InvalidOperationException("请先开启追踪和下载，并解除剔除") : this with { Upload=value };
}
public sealed record EpisodeDiff(bool Executable, int[] Missing)
{
 public static EpisodeDiff Compare(IEnumerable<int> remote, IEnumerable<int> local, bool complete)
 {
  var r=remote.ToArray(); var l=local.ToArray();
  if(r.Concat(l).Any(x=>x<1)) throw new ArgumentOutOfRangeException(nameof(remote));
  return new(complete, r.Except(l).Order().ToArray());
 }
}
