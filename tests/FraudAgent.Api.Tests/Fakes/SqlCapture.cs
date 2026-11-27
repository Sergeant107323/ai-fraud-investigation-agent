using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace FraudAgent.Api.Tests.Fakes;

// Records every SQL statement Npgsql executes while it is alive, via Npgsql's built-in
// ActivitySource ("Npgsql"). This observes the REAL queries the code sends - the no-leakage
// tests assert on what actually hit Postgres, not on what the code claims to do.
// Tests run serially (see AssemblyInfo), so the process-wide listener sees only one test.
public sealed partial class SqlCapture : IDisposable
{
    private readonly ActivityListener _listener;
    private readonly ConcurrentQueue<string> _statements = new();

    public SqlCapture()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                // Tag name differs across Npgsql / OTel semantic-convention versions.
                var sql = a.GetTagItem("db.query.text") ?? a.GetTagItem("db.statement");
                if (sql is string s && s.Length > 0) _statements.Enqueue(s);
            },
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public IReadOnlyList<string> Statements => _statements.ToArray();

    /// <summary>Every table name that appears after FROM / JOIN / INTO in the captured SQL.</summary>
    public IReadOnlySet<string> Tables =>
        Statements.SelectMany(s => TableRef().Matches(s).Select(m => m.Groups[1].Value.ToLowerInvariant()))
                  .ToHashSet();

    public void Dispose() => _listener.Dispose();

    [GeneratedRegex(@"\b(?:from|join|into)\s+([a-z_][a-z0-9_]*)", RegexOptions.IgnoreCase)]
    private static partial Regex TableRef();
}
