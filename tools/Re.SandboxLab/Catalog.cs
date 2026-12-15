using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Re.SandboxLab;

// Experimental projection only. Never open the product store or a real package.
internal static class Catalog
{
    private sealed record Descriptor(string Owner, string Revision, bool Enabled, string[] Routes);

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static Descriptor Inspect(byte[] bytes, byte[] signature, ECDsa verifier)
    {
        if (!verifier.VerifyData(bytes, signature, HashAlgorithmName.SHA256))
            throw new InvalidDataException("Invalid fixture signature.");
        return JsonSerializer.Deserialize<Descriptor>(bytes) ?? throw new InvalidDataException();
    }

    public static void Publish(string path, int count)
    {
        if (count is < 0 or > 1000 || File.Exists(path))
            throw new InvalidDataException();
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var verifier = ECDsa.Create(signer.ExportParameters(false));
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var db = Open(path, SqliteOpenMode.ReadWriteCreate);
        using var transaction = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            CREATE TABLE cards(route TEXT PRIMARY KEY, owner TEXT, revision TEXT,
                               title TEXT, enabled INTEGER) WITHOUT ROWID;
            CREATE INDEX visible ON cards(enabled, route);
            PRAGMA user_version=1;
            """;
        cmd.ExecuteNonQuery();
        cmd.CommandText = "INSERT INTO cards VALUES ($route, $owner, $revision, $title, $enabled)";
        var route = cmd.Parameters.Add("$route", SqliteType.Text);
        var owner = cmd.Parameters.Add("$owner", SqliteType.Text);
        var revision = cmd.Parameters.Add("$revision", SqliteType.Text);
        var title = cmd.Parameters.Add("$title", SqliteType.Text);
        var enabled = cmd.Parameters.Add("$enabled", SqliteType.Integer);
        cmd.Prepare();
        string[] bundled = ["accounts", "library", "library.local", "sharing"];
        for (var i = 0; i < bundled.Length + count; i++)
        {
            var id = i < bundled.Length ? bundled[i] : $"vendor-{i:D4}";
            var routes = Enumerable.Range(0, 16).Select(n => $"{id}/item-{n:D2}").ToArray();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(
                new Descriptor(id, "r1", i < bundled.Length || i % 7 != 0, routes));
            digest.AppendData(bytes);
            var signature = signer.SignData(bytes, HashAlgorithmName.SHA256);
            if (i == 0)
            {
                var invalid = (byte[])signature.Clone();
                invalid[0] ^= 1;
                try
                {
                    Inspect(bytes, invalid, verifier);
                    throw new InvalidOperationException("Accepted changed signature.");
                }
                catch (InvalidDataException)
                {
                    // Negative control for the same inspector that populates the index.
                }
            }
            var descriptor = Inspect(bytes, signature, verifier);
            owner.Value = descriptor.Owner;
            revision.Value = descriptor.Revision;
            enabled.Value = descriptor.Enabled;
            foreach (var key in descriptor.Routes)
            {
                route.Value = key;
                title.Value = $"Card {key}";
                cmd.ExecuteNonQuery();
            }
        }
        transaction.Commit();
        Console.WriteLine(Convert.ToHexString(digest.GetHashAndReset()));
    }

    public static void Read(string path, bool once)
    {
        using var db = Open(path, SqliteOpenMode.ReadOnly);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        if ((long)cmd.ExecuteScalar()! != 1)
            throw new InvalidDataException("Unknown generation.");
        const string page = """
            SELECT route, owner, revision, title FROM cards
            WHERE enabled=1 AND route >= $start ORDER BY route LIMIT 50
            """;
        var start = cmd.Parameters.AddWithValue("$start", "");
        do
        {
            string? request = once ? "page" : Console.ReadLine();
            if (request is null)
                return;
            start.Value = request switch
            {
                "tail" => "vendor-1003/",
                "disabled" => "vendor-0007/",
                _ => "",
            };
            cmd.CommandText = request switch
            {
                "page" or "tail" or "disabled" => page,
                "explain" => "EXPLAIN QUERY PLAN " + page,
                // Same output with a forced full sort, as a sensitivity control.
                "scan" => page.Replace("ORDER BY route", "ORDER BY route || ''", StringComparison.Ordinal),
                _ => throw new InvalidDataException(),
            };
            using var reader = cmd.ExecuteReader();
            var rows = new List<string[]>();
            while (reader.Read())
            {
                rows.Add(request == "explain" ? [reader.GetString(3)] :
                    [reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)]);
            }
            if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "Re.GameKit"))
                throw new InvalidOperationException("Passive read loaded the active fixture.");
            Console.WriteLine(JsonSerializer.Serialize(rows));
        } while (!once);
    }
}
