using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Xuji.Core;

public sealed partial class Store
{
    // Enter through Store so the same winsqlite3 provider is initialized. An
    // expendable file cache must neither lock nor change the account database.
    internal static SqliteConnection OpenProgrammeCache(string folder)
    {
        var file = Path.Combine(folder, "programme-analysis.db");
        MediaEngine.RejectLinks(file);
        Directory.CreateDirectory(folder);
        MediaEngine.RejectLinks(file);
        foreach (var suffix in new[] { "-journal", "-wal", "-shm" }) MediaEngine.RejectLinks(file + suffix);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = file, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 2
        }.ToString());
        try
        {
            db.Open();
            using var init = db.CreateCommand();
            init.CommandText = """
                CREATE TABLE IF NOT EXISTS programme_ad_cache(
                  fingerprint TEXT PRIMARY KEY, result TEXT NOT NULL, checksum TEXT NOT NULL, updated INTEGER NOT NULL)
                """;
            init.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }
}

internal readonly record struct ProgrammeAdCache(string Folder, string Fingerprint, string Previous)
{
    // Version the detector independently of the application. A new desktop or
    // different filename is not a reason to rescan the same verified bytes.
    internal static ProgrammeAdCache For(string digest, long bytes, MediaInfo media)
    {
        string material = FormattableString.Invariant($"{digest}/{bytes}/{media.Width}/{media.Height}/{media.Duration:0.000}");
        string Key(string version) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version + "/" + material)));
        return new(RuntimePaths.Data, Key("ad-v2"), Key("ad-v1"));
    }

    static string Checksum(string key, string result) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key + "/" + result)));

    static bool CacheFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SqliteException or JsonException or InvalidDataException;

    internal ProgrammeAdReport? Get(MediaInfo media)
    {
        try
        {
            using var db = Store.OpenProgrammeCache(Folder);
            using var query = db.CreateCommand();
            query.CommandText = """
                SELECT result, checksum, fingerprint FROM programme_ad_cache
                WHERE fingerprint IN ($key,$old) AND length(result) BETWEEN 20 AND 32000 AND length(checksum)=64
                ORDER BY (fingerprint=$key) DESC LIMIT 1
                """;
            query.Parameters.AddWithValue("$key", Fingerprint);
            query.Parameters.AddWithValue("$old", Previous);
            using var row = query.ExecuteReader();
            if (!row.Read()) return null;
            var data = row.GetString(0);
            string key = row.GetString(2);
            if (Checksum(key, data) != row.GetString(1)) return null;
            var report = JsonSerializer.Deserialize<ProgrammeAdReport>(data);
            if (report is null || report.State is not (ProgrammeAdState.NoEvidence or ProgrammeAdState.Detected or ProgrammeAdState.Suspected)
                || report.Samples <= 0 || report.Samples * (double)ProgrammeAd.Step < media.Duration - .6 ||
                report.Samples > Math.Ceiling(media.Duration / ProgrammeAd.Step) + 1 ||
                report.Hits is not { Length: <= 16 } || (report.State == ProgrammeAdState.NoEvidence) != (report.Hits.Length == 0)
                || report.State == ProgrammeAdState.Detected && report.ConfirmedHit == null
                || report.Hits.Any(h => h == null || h.Seconds < 0 || h.Seconds > media.Duration || string.IsNullOrWhiteSpace(h.Kind)
                    || string.IsNullOrWhiteSpace(h.Reason)) || string.IsNullOrWhiteSpace(report.Reason)
                || report.Caption is not ("简中" or "繁中" or "未知")) return null;
            // v1 sometimes attributed a positive report to an earlier suspicious
            // frame. Clean reports have no hit positions and remain reusable.
            if (key != Fingerprint && report.State != ProgrammeAdState.NoEvidence) return null;
            return report with { Cached = true, Elapsed = TimeSpan.Zero };
        }
        catch (Exception ex) when (CacheFailure(ex)) { return null; }
    }

    internal void Put(ProgrammeAdReport report)
    {
        if (report.State == ProgrammeAdState.Unknown || report.Samples <= 0) return;
        try
        {
            var data = JsonSerializer.Serialize(report with { Cached = false });
            if (data.Length > 32000) return;
            using var db = Store.OpenProgrammeCache(Folder);
            using var command = db.CreateCommand();
            command.CommandText = """
                INSERT OR REPLACE INTO programme_ad_cache(fingerprint,result,checksum,updated)
                VALUES($key,$result,$checksum,$now);
                DELETE FROM programme_ad_cache WHERE rowid IN (
                    SELECT rowid FROM programme_ad_cache ORDER BY updated DESC, rowid DESC LIMIT -1 OFFSET 8192
                );
                """;
            command.Parameters.AddWithValue("$key", Fingerprint);
            command.Parameters.AddWithValue("$result", data);
            command.Parameters.AddWithValue("$checksum", Checksum(Fingerprint, data));
            command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();
        }
        catch (Exception ex) when (CacheFailure(ex)) { /* Fresh evidence remains valid for the pinned bytes. */ }
    }

    // A second process must re-read the report after the owner releases this
    // per-digest lease. Windows deletes the lease even if the process terminates.
    internal async Task<FileStream?> Lease(CancellationToken ct)
    {
        string file = Path.Combine(Folder, ".programme-" + Fingerprint + ".lock");
        long limit = Environment.TickCount64 + 610000;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                MediaEngine.RejectLinks(file);
                return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && Environment.TickCount64 < limit)
            { await Task.Delay(300, ct).ConfigureAwait(false); }
            catch (Exception ex) when (CacheFailure(ex)) { return null; }
        }
    }
}
