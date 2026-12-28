using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

internal static partial class CollectionMembersEdgeChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        string? previous = RuntimePaths.TestDirectory;
        string temp = Environment.GetEnvironmentVariable("TEMP") ?? "";
        string tmp = Environment.GetEnvironmentVariable("TMP") ?? "";
        if (!Path.IsPathFullyQualified(temp) || !Path.IsPathFullyQualified(tmp) ||
            !string.Equals(Path.GetPathRoot(temp), @"E:\", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetPathRoot(tmp), @"E:\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Collection member tests require isolated E drive TEMP and TMP.");
        string root = Directory.CreateTempSubdirectory("Xuji-CollectionMembers-").FullName;
        Console.WriteLine("MEMBER_FIX_ROOT " + root);
        var failures = new List<Exception>();
        async Task Case(string name, Func<Fixture, Task> run)
        {
            RuntimePaths.TestDirectory = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            try
            {
                using var fixture = new Fixture();
                await run(fixture);
                check(fixture.Remote.Requests == 0 && fixture.Remote.Writes == 0,
                    name + ": no remote requests or account writes");
            }
            catch (Exception error)
            {
                failures.Add(new Exception(name, error));
                Console.Error.WriteLine("FAIL " + name + ": " + error.GetType().Name + " · " + error.Message);
            }
        }
        try
        {
            await Case("member-titles",fixture=>MemberTitleChecks(fixture,check));
            await Case("matching-receipt", async fixture =>
            {
                fixture.Save(fixture.Receipt);
                var reply = await fixture.Members();
                var snapshot = Snapshot(reply);
                var row = snapshot.GetProperty("items")[0];
                check(reply.Ok && row.GetProperty("episode").GetInt32() == 1 &&
                    row.GetProperty("episodeSource").GetString() == "local_receipt" &&
                    snapshot.GetProperty("orderState").GetString() == "ascending",
                    "exact collection AID BVID and title receipt identifies an unlabeled episode");
            });
            foreach (string field in new[] { "collection", "aid", "bvid", "title" })
                await Case("mismatched-" + field, async fixture =>
                {
                    var receipt = field switch
                    {
                        "collection" => fixture.Receipt with { Collection = 999 },
                        "aid" => fixture.Receipt with { Aid = 999 },
                        "bvid" => fixture.Receipt with { Bvid = "BV1xx4110999" },
                        _ => fixture.Receipt with { Title = "old episode title" }
                    };
                    fixture.Save(receipt);
                    var reply = await fixture.Members();
                    var snapshot = Snapshot(reply);
                    var row = snapshot.GetProperty("items")[0];
                    check(reply.Ok && row.GetProperty("identityState").GetString() == "unknown_episode" &&
                        row.GetProperty("episode").ValueKind == JsonValueKind.Null &&
                        row.GetProperty("episodeSource").ValueKind == JsonValueKind.Null &&
                        snapshot.GetProperty("unknownIdentityCount").GetInt32() == 1 &&
                        snapshot.GetProperty("orderState").GetString() == "unverified",
                        "mismatched " + field + " cannot identify an unknown episode through command dispatch");
                });
            await Case("matching-and-stale-receipts", async fixture =>
            {
                fixture.Save(fixture.Receipt);
                fixture.Save(fixture.Receipt with { Episode = 8, Title = "old receipt title", Sha256 = "other-fixture" });
                var snapshot = Snapshot(await fixture.Members());
                check(snapshot.GetProperty("items")[0].GetProperty("episode").GetInt32() == 1 &&
                    snapshot.GetProperty("orderState").GetString() == "ascending",
                    "stale receipt does not conflict with a fully matched receipt");
            });
            await Case("current-title-fallback", async fixture =>
            {
                fixture.Use(fixture.Directory with
                {
                    Videos = [fixture.Directory.Videos[0] with { Title = "作品 第1话" }, fixture.Directory.Videos[1]]
                });
                fixture.Save(fixture.Receipt with { Episode = 8, Title = "old receipt title" });
                var snapshot = Snapshot(await fixture.Members());
                check(snapshot.GetProperty("items")[0].GetProperty("episodeSource").GetString() == "title" &&
                    snapshot.GetProperty("items")[0].GetProperty("episode").GetInt32() == 1 &&
                    snapshot.GetProperty("orderState").GetString() == "ascending",
                    "current parsable title remains usable when an old receipt identity mismatches");
            });
            await Case("matching-receipt-title-conflict", async fixture =>
            {
                fixture.Use(fixture.Directory with
                {
                    Videos = [fixture.Directory.Videos[0] with { Title = "作品 第1话" }, fixture.Directory.Videos[1]]
                });
                fixture.Save(fixture.Receipt with { Episode = 8, Title = "作品 第1话" });
                var snapshot = Snapshot(await fixture.Members());
                check(snapshot.GetProperty("items")[0].GetProperty("identityState").GetString() == "ambiguous" &&
                    snapshot.GetProperty("orderState").GetString() == "unverified",
                    "fully matching receipt still conflicts with a different parsed episode");
            });
            await Case("multiple-matching-receipts", fixture =>
            {
                var snapshot = Snapshot(CreatorWorkspace.CollectionMembersSnapshot(99, fixture.Directory,
                    fixture.Directory.Seasons[0], [fixture.Receipt, fixture.Receipt with { Episode = 8 }], 0, 50));
                check(snapshot.GetProperty("items")[0].GetProperty("identityState").GetString() == "ambiguous" &&
                    snapshot.GetProperty("orderState").GetString() == "unverified",
                    "multiple matched receipt episodes remain ambiguous");
                return Task.CompletedTask;
            });
            await Case("duplicate-episodes", async fixture =>
            {
                fixture.Use(fixture.Directory with
                {
                    Videos = [fixture.Directory.Videos[0], fixture.Directory.Videos[1] with { Title = "second unlabeled clip" }]
                });
                fixture.Save(fixture.Receipt);
                fixture.Save(fixture.Receipt with
                {
                    Aid = 302, Episode = 2, Title = "second unlabeled clip", Bvid = "BV1xx4110302", Sha256 = "second-fixture"
                });
                var snapshot = Snapshot(CreatorWorkspace.CollectionMembersSnapshot(99, fixture.Directory,
                    fixture.Directory.Seasons[0], [fixture.Receipt, fixture.Receipt with
                    {
                        Aid = 302, Title = "second unlabeled clip", Bvid = "BV1xx4110302"
                    }], 0, 50));
                check(snapshot.GetProperty("orderState").GetString() == "duplicate_episodes" &&
                    snapshot.GetProperty("duplicateEpisodeCount").GetInt32() == 1,
                    "matched receipt duplicate episode detection is retained");
                check((await fixture.Members()).Ok, "valid persisted receipts remain readable after duplicate snapshot checks");
            });
            await Case("duplicate-member", async fixture =>
            {
                fixture.Use(fixture.Directory with
                {
                    Seasons = [fixture.Directory.Seasons[0] with { Members = [301, 301] }]
                });
                fixture.Save(fixture.Receipt);
                var snapshot = Snapshot(await fixture.Members());
                check(snapshot.GetProperty("duplicateMemberCount").GetInt32() == 1 &&
                    snapshot.GetProperty("orderState").GetString() == "unverified",
                    "duplicate member detection remains unverified");
            });
            foreach (long collection in new[] { 72L, 999L })
            {
                await Case("bad-date-direct-" + collection, async fixture =>
                {
                    fixture.Save(fixture.Receipt with { Collection = collection });
                    fixture.Sql("UPDATE native_posts SET updated='invalid-fixture-date'");
                    RequireUnavailable(await fixture.Members(), check, "bad date in collection " + collection);
                    check((await fixture.Pane.HandleCommandAsync("status")).Ok,
                        "direct status still responds after bad date in collection " + collection);
                    fixture.Sql("UPDATE native_posts SET updated=$0", DateTimeOffset.UtcNow.ToString("O"));
                    check((await fixture.Members()).Ok, "repaired date is readable in a subsequent direct request");
                });
                await Case("bad-date-pipe-" + collection, async fixture =>
                {
                    fixture.Save(fixture.Receipt with { Collection = collection });
                    fixture.Sql("UPDATE native_posts SET updated='invalid-fixture-date'");
                    await PipeChecks(fixture, check, "bad date in collection " + collection,
                        () => fixture.Sql("UPDATE native_posts SET updated=$0", DateTimeOffset.UtcNow.ToString("O")));
                });
            }
            await Case("sqlite-read-error-direct", async fixture =>
            {
                fixture.Sql("ALTER TABLE native_posts RENAME COLUMN updated TO fixture_updated");
                try
                {
                    RequireUnavailable(await fixture.Members(), check, "SQLite receipt read error");
                    check((await fixture.Pane.HandleCommandAsync("status")).Ok,
                        "direct status still responds after SQLite receipt error");
                }
                finally { fixture.Sql("ALTER TABLE native_posts RENAME COLUMN fixture_updated TO updated"); }
                check((await fixture.Members()).Ok, "repaired SQLite schema is readable in a subsequent request");
            });
            await Case("sqlite-read-error-pipe", async fixture =>
            {
                fixture.Sql("ALTER TABLE native_posts RENAME COLUMN updated TO fixture_updated");
                try
                {
                    await PipeChecks(fixture, check, "SQLite receipt read error",
                        () => fixture.Sql("ALTER TABLE native_posts RENAME COLUMN fixture_updated TO updated"));
                }
                finally
                {
                    // Repair only if an assertion or the pre-fix request failed first.
                    using var sql = fixture.Open();
                    using var query = sql.CreateCommand();
                    query.CommandText = "SELECT name FROM pragma_table_info('native_posts') WHERE name='fixture_updated'";
                    if (query.ExecuteScalar() is not null)
                        fixture.Sql("ALTER TABLE native_posts RENAME COLUMN fixture_updated TO updated");
                }
            });
        }
        finally { RuntimePaths.TestDirectory = previous; }
        if (failures.Count > 0) throw new AggregateException("Collection member edge checks failed.", failures);
    }

    static JsonElement Snapshot(CreatorReply reply) => Snapshot(reply.Snapshot!);
    static JsonElement Snapshot(object snapshot) => JsonSerializer.SerializeToElement(snapshot, JsonSerializerOptions.Web);
    static void RequireUnavailable(CreatorReply reply, Action<bool, string> check, string label) =>
        check(!reply.Ok && reply.State == "unavailable" && reply.Snapshot is null,
            label + " returns unavailable without user-argument blame or an empty-member success");

    static async Task PipeChecks(Fixture fixture, Action<bool, string> check, string label, Action repair)
    {
        using var server = new CreatorCommandServer(Dispatcher.CurrentDispatcher, fixture.Pane.HandleCommandAsync);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        async Task<JsonElement> Send(string command)
        {
            using var json = JsonDocument.Parse(await CreatorCommandClient.Send(command, timeout.Token));
            return json.RootElement.Clone();
        }
        try
        {
            var failed = await Send(fixture.Command);
            check(!failed.GetProperty("ok").GetBoolean() && failed.GetProperty("state").GetString() == "unavailable" &&
                failed.GetProperty("snapshot").ValueKind == JsonValueKind.Null,
                label + " returns an explicit unavailable reply through the actual command pipe");
            var status = await Send("status");
            check(status.GetProperty("ok").GetBoolean() && !server.Completion.IsCompleted,
                "command listener still serves a subsequent status request after " + label);
            repair();
            var recovered = await Send(fixture.Command);
            check(recovered.GetProperty("ok").GetBoolean() && !server.Completion.IsCompleted,
                "same command listener serves members after repair of " + label);
        }
        finally
        {
            server.Dispose();
            await server.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    sealed class Fixture : IDisposable
    {
        internal readonly CreatorWorkspace Pane;
        internal readonly NoNetwork Remote = new();
        readonly NativeCreator creator;
        internal CreatorDirectory Directory { get; private set; } = new(DateTimeOffset.UtcNow,
            [new(301, "BV1xx4110301", "unlabeled current clip", 0, ""),
             new(302, "BV1xx4110302", "作品 第2话", 0, "")], [new(72, "作品", 0, 2, [301, 302], true)], 1);
        internal NativePost Receipt => new(99, 72, 1, "unlabeled current clip", "fixture-only", 301,
            "BV1xx4110301", "已受理", DateTimeOffset.UtcNow);
        internal string Command => CreatorControlProtocol.Encode("list_creator_collection_members",
            JsonSerializer.SerializeToElement(new { collection_id = 72, offset = 0, limit = 20 }));
        internal Fixture()
        {
            using (var db = new Store(RuntimePaths.Database)) { db.Stop(); db.NativePosts(99); }
            Pane = new CreatorWorkspace();
            creator = new NativeCreator(Remote, Remote);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator, new NativeIdentity(99, "fixture"));
            Use(Directory);
            typeof(CreatorWorkspace).GetField("client", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(Pane, creator);
        }
        internal void Use(CreatorDirectory value)
        {
            Directory = value;
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(creator, value);
        }
        internal Task<CreatorReply> Members() => Pane.HandleCommandAsync(Command);
        internal void Save(NativePost post) => Sql("INSERT INTO native_posts VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)",
            post.Uid, post.Collection, post.Episode, post.Title, post.Sha256, post.Aid, post.Bvid, post.Stage, post.Updated.ToString("O"));
        internal SqliteConnection Open()
        {
            var sql = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = RuntimePaths.Database, Pooling = false }.ToString());
            sql.Open();
            return sql;
        }
        internal void Sql(string text, params object[] values)
        {
            using var sql = Open();
            using var command = sql.CreateCommand();
            command.CommandText = text;
            for (int i = 0; i < values.Length; i++) command.Parameters.AddWithValue("$" + i, values[i]);
            command.ExecuteNonQuery();
        }
        public void Dispose() { Pane.EndSession(); creator.Dispose(); Remote.Dispose(); }
    }

    sealed class NoNetwork : HttpMessageHandler
    {
        internal int Requests, Writes;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            if (request.Method != HttpMethod.Get) Writes++;
            throw new InvalidOperationException("Collection member checks must not contact the platform.");
        }
    }
}
