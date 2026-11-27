using FraudAgent.Agent.Rag;

namespace FraudAgent.Api.Tests.Fakes;

// Deterministic embedder: no OpenAI call. Returns a fixed unit vector of the real dimension,
// so PlaybookStore.SearchAsync still runs its real pgvector query against playbook_chunks.
public sealed class FakeEmbedder : IEmbedder
{
    public int Dimensions => 1536;

    public Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
    {
        var v = new float[Dimensions];
        v[0] = 1f;
        return Task.FromResult(v);
    }
}
