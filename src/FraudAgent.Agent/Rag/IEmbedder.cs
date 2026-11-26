namespace FraudAgent.Agent.Rag;

// Embeddings behind an interface so the vendor is swappable (OpenAI now -> Voyage later),
// mirroring the IChatCompletionService design for the chat model.
public interface IEmbedder
{
    int Dimensions { get; }
    Task<float[]> EmbedAsync(string text, CancellationToken ct = default);
}
