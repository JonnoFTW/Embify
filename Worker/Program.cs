using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MathNet.Numerics.LinearAlgebra;

if (args.Length != 1 || args[0] is not ("index" or "rank" or "map"))
{
    Console.Error.WriteLine("Usage: Embify.Worker <index|rank|map> (JSON array on standard input).");
    Console.Error.WriteLine("Emby normally starts this worker. For a manual run, use a working directory containing vector and audio_model.onnx.");
    Environment.ExitCode = 1;
    return;
}

var extension = OperatingSystem.IsWindows() ? "vector.dll" : OperatingSystem.IsMacOS() ? "vector.dylib" : "vector.so";
var extensionPath = Path.GetFullPath(extension);
if (!File.Exists(extensionPath))
{
    Console.Error.WriteLine($"Missing SQLite vector extension: {extensionPath}. Stage the runtime assets as described in README.md and rebuild, or run from the installed data/embify directory.");
    Environment.ExitCode = 1;
    return;
}

var json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
using var db = new SqliteConnection("Data Source=embify-v1.db");
db.Open();
db.LoadExtension(extensionPath, "sqlite3_vector_init");
using var setup = Cmd("""
    PRAGMA journal_mode=WAL;
    CREATE TABLE IF NOT EXISTS tracks(id INTEGER PRIMARY KEY, fingerprint TEXT NOT NULL, embedding BLOB NOT NULL);
    SELECT vector_init('tracks','embedding','type=FLOAT32,dimension=512,distance=COSINE');
    """);
setup.ExecuteNonQuery();

var input = Console.In.ReadToEnd();
object response = args.Single() switch
{
    "index" => Index(JsonSerializer.Deserialize<Track[]>(input, json)!),
    "rank" => Rank(JsonSerializer.Deserialize<long[]>(input)!),
    "map" => Map(JsonSerializer.Deserialize<long[]>(input)!.ToHashSet()),
    _ => throw new ArgumentException("Unknown operation.")
};
Console.WriteLine(JsonSerializer.Serialize(response));

SqliteCommand Cmd(string sql, params (string, object)[] parameters)
{
    var command = db.CreateCommand();
    command.CommandText = sql;
    foreach (var (key, value) in parameters) command.Parameters.AddWithValue(key, value);
    return command;
}

object Index(Track[] tracks)
{
    using var graph = File.OpenRead("audio_model.onnx");
    if (Convert.ToHexString(SHA256.HashData(graph)) != "A1C2B43C44F71E0FA841A4B86700886C199BF87699EA45632C4D831BC6C88957")
        throw new InvalidDataException("Unexpected audio model. Install the pinned graph.");
    var old = new Dictionary<long, string>();
    using (var cmd = Cmd("SELECT id,fingerprint FROM tracks"))
    using (var rows = cmd.ExecuteReader())
        while (rows.Read()) old.Add(rows.GetInt64(0), rows.GetString(1));
    Encoder? encoder = null;
    int updated = 0, failed = 0;
    try
    {
        foreach (var track in tracks)
        {
            old.Remove(track.Id, out var previous);
            try
            {
                var file = new FileInfo(track.Path);
                var stamp = $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{track.Seconds:R}";
                if (stamp == previous) continue;
                encoder ??= new Encoder();
                var vector = encoder.Encode(track);
                using var cmd = Cmd("INSERT OR REPLACE INTO tracks VALUES($id,$stamp,$v)",
                    ("$id", track.Id), ("$stamp", stamp), ("$v", Blob(vector)));
                cmd.ExecuteNonQuery();
                updated++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
            {
                Console.Error.WriteLine($"Item {track.Id}: {e.Message}");
                Delete(track.Id);
                failed++;
            }
        }
        foreach (var id in old.Keys) Delete(id);
    }
    finally { encoder?.Dispose(); }
    return new { Updated = updated, Failed = failed, Removed = old.Count };
}

void Delete(long id)
{
    using var cmd = Cmd("DELETE FROM tracks WHERE id=$id", ("$id", id));
    cmd.ExecuteNonQuery();
}

object Rank(long[] seeds)
{
    var center = new float[512];
    var scores = new Dictionary<long, double>();
    foreach (long id in seeds)
    {
        using var cmd = Cmd("SELECT embedding FROM tracks WHERE id=$id", ("$id", id));
        if (cmd.ExecuteScalar() is not byte[] blob) continue;
        var v = Floats(blob);
        for (int i = 0; i < center.Length; i++) center[i] += v[i];
    }
    if (center.All(x => x == 0)) return scores;
    using var scan = Cmd("SELECT rowid,distance FROM vector_full_scan('tracks','embedding',$v)", ("$v", Blob(center)));
    using var rows = scan.ExecuteReader();
    while (rows.Read()) scores.Add(rows.GetInt64(0), 1 - rows.GetDouble(1));
    return scores;
}

object Map(HashSet<long> visible)
{
    var points = new List<(long Id, float[] Vector)>();
    using var cmd = Cmd("SELECT id,embedding FROM tracks ORDER BY id");
    using var rows = cmd.ExecuteReader();
    while (rows.Read())
        if (visible.Contains(rows.GetInt64(0))) points.Add((rows.GetInt64(0), Floats((byte[])rows[1])));
    if (points.Count == 0) return Array.Empty<object>();
    // Fit on a reproducible, evenly spaced sample and project the complete visible collection.
    var n = Math.Min(256, points.Count);
    var training = Matrix<double>.Build.Dense(n, 512, (i, j) => points[(int)((long)i * points.Count / n)].Vector[j]);
    var mean = training.ColumnSums() / n;
    for (int i = 0; i < n; i++) training.SetRow(i, training.Row(i) - mean);
    var svd = training.Svd(true);
    var x = svd.VT.Row(0);
    var y = svd.VT.Row(1);
    return points.Select(p =>
    {
        var v = Vector<double>.Build.Dense(512, i => p.Vector[i]) - mean;
        return new { p.Id, X = x.DotProduct(v), Y = y.DotProduct(v) };
    }).ToArray();
}

static byte[] Blob(float[] v)
{
    var bytes = new byte[v.Length * sizeof(float)];
    Buffer.BlockCopy(v, 0, bytes, 0, bytes.Length);
    return bytes;
}

static float[] Floats(byte[] blob)
{
    var v = new float[blob.Length / sizeof(float)];
    Buffer.BlockCopy(blob, 0, v, 0, blob.Length);
    return v;
}

internal record Track(long Id, string Path, double Seconds);
