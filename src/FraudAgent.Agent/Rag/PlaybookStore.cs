using System.Globalization;
using Npgsql;

namespace FraudAgent.Agent.Rag;

// Vector store over the fraud-pattern playbook (pgvector). Holds ONLY curated knowledge
// chunks - NEVER transaction rows (design rule 3). Ingest embeds the playbook markdown;
// Search returns the nearest chunks for a query.
public sealed class PlaybookStore(string connString, IEmbedder embedder)
{
    public readonly record struct Hit(string Source, string Content, double Score);

    // Re-embed the whole playbook folder (one chunk per .md file - the entries are small and
    // self-contained). Idempotent: clears and reloads.
    public async Task<int> IngestAsync(string playbookDir)
    {
        var files = Directory.GetFiles(playbookDir, "*.md").OrderBy(f => f).ToArray();
        if (files.Length == 0) throw new InvalidOperationException($"No .md files in {playbookDir}");

        await using var conn = new NpgsqlConnection(connString);
        await conn.OpenAsync();
        await using (var truncate = new NpgsqlCommand("TRUNCATE playbook_chunks RESTART IDENTITY", conn))
            await truncate.ExecuteNonQueryAsync();

        var n = 0;
        foreach (var file in files)
        {
            var content = (await File.ReadAllTextAsync(file)).Trim();
            if (content.Length == 0) continue;
            var vec = await embedder.EmbedAsync(content);
            if (vec.Length != embedder.Dimensions)
                throw new InvalidOperationException($"Embedding dim {vec.Length} != expected {embedder.Dimensions}");

            await using var cmd = new NpgsqlCommand(
                "INSERT INTO playbook_chunks (source, content, embedding) VALUES (@s, @c, @e::vector)", conn);
            cmd.Parameters.AddWithValue("s", Path.GetFileName(file));
            cmd.Parameters.AddWithValue("c", content);
            cmd.Parameters.AddWithValue("e", ToVectorLiteral(vec));
            await cmd.ExecuteNonQueryAsync();
            n++;
        }
        return n;
    }

    // Nearest chunks by cosine distance (<=>). Score = cosine similarity (1 - distance).
    public async Task<IReadOnlyList<Hit>> SearchAsync(string query, int k = 3)
    {
        var vec = await embedder.EmbedAsync(query);
        await using var conn = new NpgsqlConnection(connString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT source, content, 1 - (embedding <=> @q::vector) AS score
            FROM playbook_chunks
            ORDER BY embedding <=> @q::vector
            LIMIT @k
            """, conn);
        cmd.Parameters.AddWithValue("q", ToVectorLiteral(vec));
        cmd.Parameters.AddWithValue("k", k);

        var hits = new List<Hit>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            hits.Add(new Hit(r.GetString(0), r.GetString(1), r.GetDouble(2)));
        return hits;
    }

    // pgvector text literal: [f1,f2,...] (round-trip format, invariant culture).
    private static string ToVectorLiteral(float[] vec) =>
        "[" + string.Join(",", vec.Select(f => f.ToString("R", CultureInfo.InvariantCulture))) + "]";
}
