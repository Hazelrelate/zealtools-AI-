using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace SelectionAssistant.App.Shell;

public enum SingleInstanceCommand
{
    ShowSettings,
    Exit,
}

public sealed class SingleInstanceService : IAsyncDisposable
{
    private const int PipeConnectTimeoutMilliseconds = 2_000;
    private const int MaximumCommandBytes = 64;

    private readonly CancellationTokenSource _shutdown = new();
    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private Task? _listener;
    private bool _disposed;

    public SingleInstanceService()
        : this(GetCurrentUserSid())
    {
    }

    internal SingleInstanceService(string userSid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userSid);

        var safeSid = SanitizeNamePart(userSid);
        MutexName = $@"Local\SelectionAssistant-{safeSid}";
        _pipeName = $"SelectionAssistant.Activate-{safeSid}";
        // The named object's lifetime, rather than thread-affine mutex ownership,
        // marks the primary process. This keeps async shutdown safe on any thread.
        _mutex = new Mutex(initiallyOwned: false, MutexName, out var createdNew);
        IsPrimary = createdNew;
    }

    public bool IsPrimary { get; }

    public string MutexName { get; }

    public event EventHandler<SingleInstanceCommand>? CommandReceived;

    public void StartListening()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsPrimary)
        {
            throw new InvalidOperationException("只有主实例可以监听激活命令。");
        }

        _listener ??= ListenAsync(_shutdown.Token);
    }

    public async Task SendAsync(
        SingleInstanceCommand command,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsPrimary)
        {
            throw new InvalidOperationException("主实例不能向自身发送激活命令。");
        }

        await using var client = new NamedPipeClientStream(
            ".",
            _pipeName,
            PipeDirection.Out,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(PipeConnectTimeoutMilliseconds);
        await client.ConnectAsync(timeout.Token).ConfigureAwait(false);

        var payload = Encoding.UTF8.GetBytes(command.ToString());
        await client.WriteAsync(payload, timeout.Token).ConfigureAwait(false);
        await client.FlushAsync(timeout.Token).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _shutdown.CancelAsync().ConfigureAwait(false);
        if (_listener is not null)
        {
            try
            {
                await _listener.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected while shutting down the pipe listener.
            }
        }

        _shutdown.Dispose();
        _mutex.Dispose();
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var server = new NamedPipeServerStream(
                _pipeName,
                PipeDirection.In,
                maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

            var buffer = new byte[MaximumCommandBytes];
            var count = 0;
            while (count < buffer.Length)
            {
                var read = await server.ReadAsync(
                    buffer.AsMemory(count, buffer.Length - count),
                    cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                count += read;
            }

            if (count == 0)
            {
                continue;
            }

            var text = Encoding.UTF8.GetString(buffer, 0, count);
            if (Enum.TryParse<SingleInstanceCommand>(text, ignoreCase: false, out var command) &&
                string.Equals(text, command.ToString(), StringComparison.Ordinal))
            {
                CommandReceived?.Invoke(this, command);
            }
        }
    }

    private static string GetCurrentUserSid() =>
        WindowsIdentity.GetCurrent().User?.Value ??
        throw new InvalidOperationException("无法确定当前 Windows 用户。");

    private static string SanitizeNamePart(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(char.IsAsciiLetterOrDigit(character) || character is '-' or '_'
                ? character
                : '-');
        }

        return builder.ToString();
    }
}
