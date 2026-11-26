using Microsoft.Extensions.AI;
using OpenAI.Embeddings;

namespace FraudAgent.Agent.Rag;

// OpenAI implementation of IEmbedder (text-embedding-3-small, 1536-dim), via the
// Microsoft.Extensions.AI IEmbeddingGenerator abstraction (the non-deprecated path).
public sealed class OpenAIEmbedder : IEmbedder
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _gen;

    public int Dimensions { get; }

    public OpenAIEmbedder(string apiKey, string model = "text-embedding-3-small", int dimensions = 1536)
    {
        _gen = new EmbeddingClient(model, apiKey).AsIEmbeddingGenerator();
        Dimensions = dimensions;
    }

    public async Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
    {
        var result = await _gen.GenerateAsync([text], cancellationToken: ct);
        return result[0].Vector.ToArray();
    }
}
