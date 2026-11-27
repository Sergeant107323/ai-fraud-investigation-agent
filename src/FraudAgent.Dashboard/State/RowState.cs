using FraudAgent.Dashboard.Api;

namespace FraudAgent.Dashboard.State;

/// <summary>
/// Per-row UI state for the "agent vs reality" view: the prompt verdict, the RAG verdict and
/// the truth, each loaded independently. Kept by the page keyed by transaction id, so results
/// survive paging back and forth.
/// </summary>
public sealed class RowState
{
    public AsyncSlot<InvestigationResult> Prompt { get; } = new();
    public AsyncSlot<InvestigationResult> Rag { get; } = new();
    public AsyncSlot<TruthResult> Truth { get; } = new();

    /// <summary>Whether the compare row under the transaction is open.</summary>
    public bool Expanded { get; set; }

    public bool HasAny => Prompt.Started || Rag.Started || Truth.Started;

    public AsyncSlot<InvestigationResult> For(InvestigationMode mode) =>
        mode == InvestigationMode.Rag ? Rag : Prompt;
}

/// <summary>One async call's lifecycle: idle -> loading -> value | error.</summary>
public sealed class AsyncSlot<T> where T : class
{
    public bool Loading { get; private set; }
    public T? Value { get; private set; }
    public string? Error { get; private set; }

    public bool Started => Loading || Value is not null || Error is not null;

    public async Task RunAsync(Func<Task<T>> call)
    {
        if (Loading) return;
        Loading = true;
        Error = null;
        try
        {
            Value = await call();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Value = null;
            Error = ex.Message;
        }
        finally
        {
            Loading = false;
        }
    }
}
