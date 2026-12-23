# src/Xuji.Core/BusinessRules.cs

- Permissions · class · L2-L14 — public sealed record Permissions(bool Tracking=false, bool Download=false, bool Upload=false, bool Excluded=false)
- CanDownload · variable · L4-L4 — public bool CanDownload => Tracking && Download && !Excluded;
- CanUpload · variable · L5-L5 — public bool CanUpload => CanDownload && Upload;
- SetTracking · method · L8-L8 — public Permissions SetTracking(bool value) => this with { Tracking=value, Upload=value && CanUpload };
- SetDownload · method · L9-L11 — public Permissions SetDownload(bool value) => value && (!Tracking || Excluded)
- SetUpload · method · L12-L13 — public Permissions SetUpload(bool value) => value && !CanDownload
- EpisodeDiff · class · L15-L23 — public sealed record EpisodeDiff(bool Executable, int[] Missing)
- Compare · method · L17-L22 — public static EpisodeDiff Compare(IEnumerable<int> remote, IEnumerable<int> local, bool complete)
