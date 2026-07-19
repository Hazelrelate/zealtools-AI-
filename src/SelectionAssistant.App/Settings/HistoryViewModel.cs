using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SelectionAssistant.Core.Storage;
using System.Collections.ObjectModel;

namespace SelectionAssistant.App.Settings;

public sealed partial class HistoryViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(200);
    private readonly IHistoryRepository _repository;
    private readonly ISettingsConfirmationService _confirmationService;
    private readonly IHistorySessionOpener _opener;
    private readonly ISettingsDelay _delay;
    private CancellationTokenSource? _searchCancellation;
    private string _searchQuery = string.Empty;
    private int _searchVersion;
    private bool _disposed;

    internal HistoryViewModel(
        IHistoryRepository repository,
        ISettingsConfirmationService confirmationService,
        IHistorySessionOpener opener,
        ISettingsDelay delay)
    {
        _repository = repository;
        _confirmationService = confirmationService;
        _opener = opener;
        _delay = delay;
        Items = [];
    }

    public ObservableCollection<HistorySessionSummary> Items { get; }

    public string SearchQuery
    {
        get => _searchQuery;
        set => SetProperty(ref _searchQuery, value);
    }

    public async Task SetSearchQueryAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(query);
        SearchQuery = query;
        var version = Interlocked.Increment(ref _searchVersion);

        var current = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var currentToken = current.Token;
        var previous = Interlocked.Exchange(ref _searchCancellation, current);
        if (previous is not null)
        {
            await previous.CancelAsync();
            previous.Dispose();
        }

        try
        {
            await _delay.DelayAsync(SearchDebounce, currentToken);
            var rows = await _repository.SearchAsync(query, currentToken);
            currentToken.ThrowIfCancellationRequested();
            if (version == Volatile.Read(ref _searchVersion))
            {
                ReplaceItems(rows);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // A newer query superseded this one.
        }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var rows = await _repository.SearchAsync(SearchQuery, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        ReplaceItems(rows);
    }

    public async Task ReopenAsync(Guid id, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var session = await _repository.GetAsync(id, cancellationToken);
        if (session is not null)
        {
            _opener.Open(session);
        }
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _repository.DeleteAsync(id, cancellationToken);
        await RefreshAsync(cancellationToken);
    }

    public async Task<bool> ClearAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!await _confirmationService.ConfirmAsync(
                SettingsConfirmationKind.ClearHistory,
                cancellationToken))
        {
            return false;
        }

        await _repository.ClearAsync(cancellationToken);
        Items.Clear();
        return true;
    }

    [RelayCommand]
    private Task<bool> Clear() => ClearAsync();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _ = Interlocked.Increment(ref _searchVersion);
        var cancellation = Interlocked.Exchange(ref _searchCancellation, null);
        if (cancellation is not null)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
    }

    private static string TruncatePreview(string value) =>
        value.Length <= 80 ? value : value[..80];

    private void ReplaceItems(IReadOnlyList<HistorySessionSummary> rows)
    {
        Items.Clear();
        foreach (var row in rows)
        {
            Items.Add(row with { SelectionPreview = TruncatePreview(row.SelectionPreview) });
        }
    }
}
