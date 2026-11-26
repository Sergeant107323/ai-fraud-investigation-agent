using System.Text.Json;
using FraudAgent.Agent.Domain;
using FraudAgent.Agent.Rag;
using FraudAgent.Agent.Scoring;
using Npgsql;

namespace FraudAgent.Agent.Eval;

// Step 6 baseline eval. EVAL-SIDE code: it IS allowed to read transaction_labels, but ONLY
// to build and score the set. Labels are NEVER passed to the agent - the Investigator and its
// tools read `transactions` only, so the no-leakage rule still holds for the agent.
public static class EvalHarness
{
    private const string Seed = "fraud-eval-v1";   // fixed => the same exam every run

    public static async Task<int> RunAsync(string model, string apiKey, string connString, int perClass, string tag, string? extraGuidance = null, PlaybookStore? playbook = null)
    {
        var dir = Path.Combine(Directory.GetCurrentDirectory(), "evals");
        Directory.CreateDirectory(dir);
        var setPath = Path.Combine(dir, "eval_set.json");
        var resultsPath = Path.Combine(dir, $"eval_results_{tag}.json");
        Console.WriteLine($"Run tag: {tag}   (system prompt: {(extraGuidance is null ? "baseline, no hint" : "baseline + experiment hint")})");

        // 1. Fixed, balanced eval set (labels used ONLY to balance + freeze it).
        var set = await BuildOrLoadSetAsync(connString, perClass, setPath);
        var fraudIds = set.FraudIds.ToHashSet();
        var ids = set.FraudIds.Concat(set.LegitIds).OrderBy(x => x).ToList();
        Console.WriteLine($"Eval set: {set.FraudIds.Count} fraud + {set.LegitIds.Count} legit = {ids.Count} cases (seed={set.Seed})\n");

        // 2. Run the agent on each case (no labels passed in). extraGuidance selects the experiment;
        //    playbook enables RAG (the SearchPlaybook tool).
        var investigator = new Investigator(model, apiKey, connString, verbose: false, extraGuidance: extraGuidance, playbook: playbook);
        var cases = new List<EvalCaseResult>();
        var n = 0;
        foreach (var id in ids)
        {
            n++;
            var actualFraud = fraudIds.Contains(id);
            try
            {
                var res = await investigator.InvestigateAsync(id);
                var (verdict, detail) = Describe(res.Report.Verdict);
                var predictedFraud = res.Report.Verdict is Escalate;   // Escalate => predicted fraud
                var correct = predictedFraud == actualFraud;
                cases.Add(new EvalCaseResult(id, verdict, detail, res.Report.Reasoning, actualFraud, predictedFraud, correct));
                Console.WriteLine($"[{n,2}/{ids.Count}] id={id,-7} {verdict,-13} label={(actualFraud ? "fraud" : "legit"),-5} {(correct ? "OK" : "** MISS")}");
            }
            catch (Exception ex)
            {
                // A failed investigation counts as "could not decide" => predicted not-fraud.
                cases.Add(new EvalCaseResult(id, "Error", ex.Message, "", actualFraud, false, !actualFraud));
                Console.WriteLine($"[{n,2}/{ids.Count}] id={id,-7} ERROR: {ex.Message}");
            }
        }

        // 3. Score: Escalate => predicted fraud; Clear/NeedsMoreInfo/Error => predicted not-fraud.
        var metrics = Score(cases);
        var misses = cases.Where(c => !c.Correct).OrderBy(c => c.ActualFraud ? 0 : 1).ToList();

        // 4. Save per-case results + misses (tagged), then print the summary.
        var report = new EvalReport(tag, model, DateTime.UtcNow.ToString("O"), ids.Count, metrics, cases, misses);
        await File.WriteAllTextAsync(resultsPath,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

        PrintSummary(metrics, ids.Count, misses, resultsPath, setPath);

        // 5. If this is not the baseline, show the delta against the saved baseline.
        if (tag != "baseline")
            await PrintBaselineComparisonAsync(Path.Combine(dir, "eval_results_baseline.json"), tag, metrics);

        return 0;
    }

    private static async Task PrintBaselineComparisonAsync(string baselinePath, string tag, EvalMetrics now)
    {
        if (!File.Exists(baselinePath))
        {
            Console.WriteLine($"\n(no baseline at {baselinePath} - skipping comparison)");
            return;
        }
        var baseReport = JsonSerializer.Deserialize<EvalReport>(await File.ReadAllTextAsync(baselinePath));
        if (baseReport is null) { Console.WriteLine("\n(could not read baseline - skipping comparison)"); return; }
        var b = baseReport.Metrics;

        Console.WriteLine($"\n============ {tag}  vs  baseline ============");
        Console.WriteLine($"  {"metric",-14} {"baseline",10} {"now",10} {"delta",12}");
        RowPct("precision", b.Precision, now.Precision);
        RowPct("recall", b.Recall, now.Recall);
        RowPct("accuracy", b.Accuracy, now.Accuracy);
        RowNum("F1", b.F1, now.F1);
        RowInt("TP", b.Tp, now.Tp);
        RowInt("FP", b.Fp, now.Fp);
        RowInt("FN", b.Fn, now.Fn);
        RowInt("TN", b.Tn, now.Tn);
        RowInt("NeedsMoreInfo", b.NeedsMoreInfo, now.NeedsMoreInfo);
        Console.WriteLine("=============================================");

        static void RowPct(string name, double bv, double nv) =>
            Console.WriteLine($"  {name,-14} {bv,9:P1} {nv,9:P1} {(nv - bv >= 0 ? "+" : "")}{nv - bv,10:P1}");
        static void RowNum(string name, double bv, double nv) =>
            Console.WriteLine($"  {name,-14} {bv,10:F3} {nv,10:F3} {(nv - bv >= 0 ? "+" : "")}{nv - bv,11:F3}");
        static void RowInt(string name, int bv, int nv) =>
            Console.WriteLine($"  {name,-14} {bv,10} {nv,10} {(nv - bv >= 0 ? "+" : "")}{nv - bv,11}");
    }

    private static EvalMetrics Score(List<EvalCaseResult> cases)
    {
        int tp = cases.Count(c => c.PredictedFraud && c.ActualFraud);
        int fp = cases.Count(c => c.PredictedFraud && !c.ActualFraud);
        int fn = cases.Count(c => !c.PredictedFraud && c.ActualFraud);
        int tn = cases.Count(c => !c.PredictedFraud && !c.ActualFraud);
        int nmi = cases.Count(c => c.Verdict == "NeedsMoreInfo");
        int total = cases.Count;

        static double Div(int a, int b) => b == 0 ? 0.0 : (double)a / b;
        double precision = Div(tp, tp + fp);
        double recall = Div(tp, tp + fn);
        double accuracy = Div(tp + tn, total);
        double f1 = (precision + recall) == 0 ? 0.0 : 2 * precision * recall / (precision + recall);
        return new EvalMetrics(tp, fp, fn, tn, nmi, precision, recall, accuracy, f1);
    }

    private static (string verdict, string detail) Describe(Verdict v) => v switch
    {
        Clear => ("Clear", ""),
        Escalate e => ("Escalate", e.Reason),
        NeedsMoreInfo m => ("NeedsMoreInfo", m.Missing),
        _ => ("Unknown", ""),
    };

    private static void PrintSummary(EvalMetrics m, int total, List<EvalCaseResult> misses, string resultsPath, string setPath)
    {
        Console.WriteLine("\n================= BASELINE EVAL =================");
        Console.WriteLine($"Cases: {total}   (predicted fraud = Escalate; Clear/NeedsMoreInfo = not fraud)");
        Console.WriteLine();
        Console.WriteLine("Confusion matrix:");
        Console.WriteLine($"                 actual fraud   actual legit");
        Console.WriteLine($"  pred fraud   |     TP {m.Tp,3}        FP {m.Fp,3}");
        Console.WriteLine($"  pred legit   |     FN {m.Fn,3}        TN {m.Tn,3}");
        Console.WriteLine();
        Console.WriteLine($"  Precision      : {m.Precision:P1}   (TP / (TP+FP))");
        Console.WriteLine($"  Recall         : {m.Recall:P1}   (TP / (TP+FN))");
        Console.WriteLine($"  Accuracy       : {m.Accuracy:P1}   ((TP+TN) / N)");
        Console.WriteLine($"  F1             : {m.F1:F3}");
        Console.WriteLine($"  NeedsMoreInfo  : {m.NeedsMoreInfo}   (agent punted)");
        Console.WriteLine();
        Console.WriteLine($"Misses ({misses.Count}):  [FN = missed fraud, FP = false alarm]");
        foreach (var c in misses)
        {
            var kind = c.ActualFraud ? "FN" : "FP";
            var reason = Trim(c.Verdict == "Escalate" ? c.Detail : c.Reasoning, 160);
            Console.WriteLine($"  {kind} id={c.Id,-7} verdict={c.Verdict,-13} why: {reason}");
        }
        Console.WriteLine("================================================");
        Console.WriteLine($"\nSaved per-case results -> {resultsPath}");
        Console.WriteLine($"Fixed eval set         -> {setPath}");
    }

    private static string Trim(string s, int max)
    {
        s = s.Replace('\n', ' ').Replace('\r', ' ').Trim();
        return s.Length <= max ? s : s[..max] + "...";
    }

    // --- fixed eval set build / load ---

    private static async Task<EvalSetFile> BuildOrLoadSetAsync(string connString, int perClass, string path)
    {
        if (File.Exists(path))
        {
            var loaded = JsonSerializer.Deserialize<EvalSetFile>(await File.ReadAllTextAsync(path))
                         ?? throw new InvalidOperationException($"Could not read {path}");
            Console.WriteLine($"Loaded fixed eval set from {path}");
            return loaded;
        }
        var fraud = await SampleFlaggedAsync(connString, isFraud: true, perClass);
        var legit = await SampleFlaggedAsync(connString, isFraud: false, perClass);
        var set = new EvalSetFile(Seed, perClass, fraud, legit);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(set, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Built fixed eval set -> {path}");
        return set;
    }

    // Deterministic pseudo-random sample of FLAGGED transactions of one label class.
    // Uses the SAME flag predicate as the scoring layer; md5(id || seed) gives a fixed,
    // spread-out order. This is the ONLY place labels touch the eval - to balance the set.
    private static async Task<List<long>> SampleFlaggedAsync(string connString, bool isFraud, int n)
    {
        var sql = $"""
            SELECT t.id
            FROM transactions t
            JOIN transaction_labels l ON l.transaction_id = t.id
            WHERE {ScoringService.FlagPredicateSql}
              AND l.is_fraud = @f
            ORDER BY md5(t.id::text || @seed)
            LIMIT @n
            """;

        await using var conn = new NpgsqlConnection(connString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("f", isFraud);
        cmd.Parameters.AddWithValue("seed", Seed);
        cmd.Parameters.AddWithValue("n", n);
        var ids = new List<long>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) ids.Add(r.GetInt64(0));
        return ids;
    }
}

// Persisted so every run uses the SAME cases (frozen exam).
internal sealed record EvalSetFile(string Seed, int PerClass, List<long> FraudIds, List<long> LegitIds);

internal sealed record EvalCaseResult(
    long Id, string Verdict, string Detail, string Reasoning,
    bool ActualFraud, bool PredictedFraud, bool Correct);

internal sealed record EvalMetrics(
    int Tp, int Fp, int Fn, int Tn, int NeedsMoreInfo,
    double Precision, double Recall, double Accuracy, double F1);

internal sealed record EvalReport(
    string Tag, string Model, string TimestampUtc, int EvalSetSize,
    EvalMetrics Metrics, IReadOnlyList<EvalCaseResult> Cases, IReadOnlyList<EvalCaseResult> Misses);
