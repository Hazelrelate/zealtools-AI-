using SelectionAssistant.Core.Prompting;

namespace SelectionAssistant.Core.Storage;

public sealed record HistorySession(
    Guid Id,
    DateTimeOffset CreatedAt,
    string SourceProcess,
    string SkillName,
    string ProviderDisplayName,
    string SelectionText,
    IReadOnlyList<ConversationTurn> Turns);

public sealed record HistorySessionSummary(
    Guid Id,
    DateTimeOffset CreatedAt,
    string SourceProcess,
    string SkillName,
    string ProviderDisplayName,
    string SelectionPreview);

public interface IHistoryRepository
{
    Task AddAsync(HistorySession session, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HistorySessionSummary>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default);

    Task<HistorySession?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);

    Task<int> CountAsync(CancellationToken cancellationToken = default);
}
