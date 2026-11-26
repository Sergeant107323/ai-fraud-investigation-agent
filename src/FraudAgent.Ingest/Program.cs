// PaySim ingest: load features + labels into two SEPARATE tables
// (transactions / transaction_labels) via Npgsql binary COPY.
//
// Usage:
//   dotnet run --project src/FraudAgent.Ingest -- <path-to-paysim.csv> [options]
// Options:
//   --mode M        "all": load the FULL CSV, no sampling (streamed, constant memory);
//                   "enriched" (default): keep ALL fraud rows, fill the rest with a
//                   uniform random sample of legit rows;
//                   "random": plain uniform random sample (true ~0.13% fraud rate)
//   --rows N        sample size for enriched/random (default 100000; ignored for "all")
//   --seed S        RNG seed for reproducible samples (default 42)
//   --conn CS       Postgres connection string (or env FRAUD_DB; default = docker-compose dev DB)
//
// The load is idempotent: both tables are truncated and refilled in one DB transaction.
// Ids follow the CSV order (= PaySim timeline): id 1 is the first data row (of the sample).

using System.Globalization;
using Npgsql;
using NpgsqlTypes;

var opts = Options.Parse(args);
if (opts is null)
{
    Console.Error.WriteLine("Usage: FraudAgent.Ingest <paysim.csv> [--mode all|enriched|random] [--rows N] [--seed S] [--conn CS]");
    return 1;
}

var sw = System.Diagnostics.Stopwatch.StartNew();

// Rows to load. For "all" this is a lazy stream re-read from disk on each pass,
// so 6M+ rows never sit in memory at once.
Func<IEnumerable<Row>> source;
if (opts.Mode == "all")
{
    source = () => Csv.Read(opts.CsvPath);
}
else
{
    var sample = Sampler.Sample(opts.CsvPath, opts.Rows, opts.Mode, opts.Seed, out var totalRead, out var totalFraud);
    Console.WriteLine($"Read {totalRead:N0} rows ({totalFraud:N0} fraud) in {sw.Elapsed.TotalSeconds:F1}s");
    // Keep the sample in original time order so ids follow the PaySim timeline.
    sample.Sort((a, b) => a.SourceRow.CompareTo(b.SourceRow));
    var sampledFraud = sample.Count(r => r.IsFraud);
    Console.WriteLine($"Sample: {sample.Count:N0} rows, {sampledFraud:N0} fraud ({100.0 * sampledFraud / Math.Max(1, sample.Count):F2}%), mode={opts.Mode}, seed={opts.Seed}");
    source = () => sample;
}

// Bulk load: COPY completion (FK checks on millions of label rows) can easily exceed
// Npgsql's default 30s command timeout, so disable it for this tool only.
var csb = new NpgsqlConnectionStringBuilder(opts.ConnectionString) { CommandTimeout = 0 };
await using var conn = new NpgsqlConnection(csb.ConnectionString);
await conn.OpenAsync();
await using var tx = await conn.BeginTransactionAsync();

await using (var cmd = new NpgsqlCommand("TRUNCATE transaction_labels, transactions RESTART IDENTITY", conn, tx))
    await cmd.ExecuteNonQueryAsync();

// Pass 1 - features only, no label column here.
ulong loaded;
await using (var writer = await conn.BeginBinaryImportAsync(
    "COPY transactions (id, step, type, amount, name_orig, oldbalance_org, newbalance_org, name_dest, oldbalance_dest, newbalance_dest) FROM STDIN (FORMAT BINARY)"))
{
    long id = 0;
    foreach (var r in source())
    {
        id++;
        await writer.StartRowAsync();
        await writer.WriteAsync(id, NpgsqlDbType.Bigint);
        await writer.WriteAsync(r.Step, NpgsqlDbType.Integer);
        await writer.WriteAsync(r.Type, NpgsqlDbType.Text);
        await writer.WriteAsync(r.Amount, NpgsqlDbType.Numeric);
        await writer.WriteAsync(r.NameOrig, NpgsqlDbType.Text);
        await writer.WriteAsync(r.OldBalanceOrg, NpgsqlDbType.Numeric);
        await writer.WriteAsync(r.NewBalanceOrg, NpgsqlDbType.Numeric);
        await writer.WriteAsync(r.NameDest, NpgsqlDbType.Text);
        await writer.WriteAsync(r.OldBalanceDest, NpgsqlDbType.Numeric);
        await writer.WriteAsync(r.NewBalanceDest, NpgsqlDbType.Numeric);
        if (id % 1_000_000 == 0) Console.WriteLine($"  transactions: {id:N0} rows ({sw.Elapsed.TotalSeconds:F0}s)");
    }
    loaded = await writer.CompleteAsync();
}
Console.WriteLine($"transactions: {loaded:N0} rows");

// Pass 2 - ground truth goes to its own table (eval only). Same order => same ids.
await using (var writer = await conn.BeginBinaryImportAsync(
    "COPY transaction_labels (transaction_id, is_fraud) FROM STDIN (FORMAT BINARY)"))
{
    long id = 0;
    foreach (var r in source())
    {
        id++;
        await writer.StartRowAsync();
        await writer.WriteAsync(id, NpgsqlDbType.Bigint);
        await writer.WriteAsync(r.IsFraud, NpgsqlDbType.Boolean);
    }
    var labels = await writer.CompleteAsync();
    Console.WriteLine($"transaction_labels: {labels:N0} rows");
    if (labels != loaded) throw new InvalidOperationException("Label count does not match transaction count - aborting (rolled back).");
}

// We inserted explicit ids, so move the BIGSERIAL sequence past them.
await using (var cmd = new NpgsqlCommand(
    "SELECT setval(pg_get_serial_sequence('transactions','id'), GREATEST((SELECT MAX(id) FROM transactions), 1))", conn, tx))
    await cmd.ExecuteNonQueryAsync();

await tx.CommitAsync();
Console.WriteLine($"Committed in {sw.Elapsed.TotalSeconds:F1}s total");
return 0;

sealed class Row
{
    public long SourceRow;
    public int Step;
    public string Type = "";
    public decimal Amount;
    public string NameOrig = "";
    public decimal OldBalanceOrg, NewBalanceOrg;
    public string NameDest = "";
    public decimal OldBalanceDest, NewBalanceDest;
    public bool IsFraud;
}

static class Csv
{
    // Streams PaySim rows (no quoted fields in this dataset). Columns are mapped by header name.
    // Note: PaySim's "isFlaggedFraud" column is deliberately NOT loaded - our own
    // scoring layer (Step 4) does the flagging.
    public static IEnumerable<Row> Read(string path)
    {
        using var reader = new StreamReader(path, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 20);
        var header = reader.ReadLine() ?? throw new InvalidDataException("Empty CSV");
        var col = header.Split(',').Select((name, i) => (name.Trim(), i)).ToDictionary(x => x.Item1, x => x.i);
        int C(string name) => col.TryGetValue(name, out var i) ? i : throw new InvalidDataException($"Missing column '{name}'");
        int iStep = C("step"), iType = C("type"), iAmount = C("amount"), iOrig = C("nameOrig"),
            iOldOrg = C("oldbalanceOrg"), iNewOrg = C("newbalanceOrig"), iDest = C("nameDest"),
            iOldDest = C("oldbalanceDest"), iNewDest = C("newbalanceDest"), iFraud = C("isFraud");

        long n = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0) continue;
            var f = line.Split(',');
            yield return new Row
            {
                SourceRow = n++,
                Step = int.Parse(f[iStep], CultureInfo.InvariantCulture),
                Type = f[iType],
                Amount = Dec(f[iAmount]),
                NameOrig = f[iOrig],
                OldBalanceOrg = Dec(f[iOldOrg]),
                NewBalanceOrg = Dec(f[iNewOrg]),
                NameDest = f[iDest],
                OldBalanceDest = Dec(f[iOldDest]),
                NewBalanceDest = Dec(f[iNewDest]),
                IsFraud = f[iFraud] == "1",
            };
        }
    }

    // PaySim amounts have up to 2 decimals; round defensively to fit NUMERIC(18,2).
    static decimal Dec(string s) => Math.Round(decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture), 2);
}

static class Sampler
{
    // Single pass; legit rows go through reservoir sampling (Algorithm R).
    // In "enriched" mode fraud rows are all kept.
    public static List<Row> Sample(string path, int rows, string mode, int seed,
        out long totalRead, out long totalFraud)
    {
        var rng = new Random(seed);
        var enriched = mode == "enriched";
        var fraud = new List<Row>();
        var reservoir = new List<Row>(rows);
        long seenForReservoir = 0;
        totalRead = 0;
        totalFraud = 0;

        foreach (var r in Csv.Read(path))
        {
            totalRead++;
            if (r.IsFraud) totalFraud++;

            if (enriched && r.IsFraud) { fraud.Add(r); continue; }

            seenForReservoir++;
            if (reservoir.Count < rows) reservoir.Add(r);
            else
            {
                var j = rng.NextInt64(seenForReservoir);
                if (j < rows) reservoir[(int)j] = r;
            }
        }

        if (!enriched) return reservoir;

        if (fraud.Count >= rows)
            throw new InvalidOperationException($"--rows {rows} is not larger than the fraud count {fraud.Count}");
        // A uniform random subset of a uniform reservoir is still uniform.
        var legitNeeded = Math.Min(rows - fraud.Count, reservoir.Count);
        rng.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(reservoir));
        fraud.AddRange(reservoir.Take(legitNeeded));
        return fraud;
    }
}

sealed record Options(string CsvPath, int Rows, string Mode, int Seed, string ConnectionString)
{
    const string DefaultConn = "Host=localhost;Port=5432;Username=fraud;Password=fraud;Database=fraud";

    public static Options? Parse(string[] args)
    {
        if (args.Length == 0 || args[0].StartsWith("--")) return null;
        int rows = 100_000, seed = 42;
        string mode = "enriched";
        string conn = Environment.GetEnvironmentVariable("FRAUD_DB") ?? DefaultConn;
        for (var i = 1; i < args.Length - 1; i += 2)
        {
            switch (args[i])
            {
                case "--rows": rows = int.Parse(args[i + 1]); break;
                case "--mode": mode = args[i + 1]; break;
                case "--seed": seed = int.Parse(args[i + 1]); break;
                case "--conn": conn = args[i + 1]; break;
                default: return null;
            }
        }
        if (mode is not ("all" or "enriched" or "random") || rows <= 0) return null;
        if (!File.Exists(args[0])) { Console.Error.WriteLine($"File not found: {args[0]}"); return null; }
        return new Options(args[0], rows, mode, seed, conn);
    }
}
