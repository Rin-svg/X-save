namespace HyperFetch.Core.AI;

public interface ILocalAiService
{
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default);

    Task<string> CompleteAsync(
        string prompt,
        string? systemPrompt = null,
        CancellationToken cancellationToken = default);
}
