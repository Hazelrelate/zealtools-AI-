using System.Text;
using SelectionAssistant.Infrastructure.Providers;
using SelectionAssistant.Infrastructure.Providers.Streaming;

namespace SelectionAssistant.Infrastructure.Tests.Providers;

[TestClass]
public sealed class StreamingReaderTests
{
    [TestMethod]
    public async Task SseReader_JoinsMultilineData_AndStopsAtDone()
    {
        const string input =
            "event: delta\ndata: {\"a\":1}\ndata: {\"b\":2}\n\ndata: [DONE]\n\ndata: ignored\n\n";

        var events = await SseReader.ReadAsync(
                new StringReader(input),
                CancellationToken.None)
            .ToListAsync();

        Assert.HasCount(1, events);
        Assert.AreEqual("delta", events[0].EventName);
        Assert.AreEqual("{\"a\":1}\n{\"b\":2}", events[0].Data);
    }

    [TestMethod]
    public async Task SseReader_YieldsPendingEventAtEof()
    {
        const string input = "event: final\ndata: eof-value";

        var events = await SseReader.ReadAsync(
                new StringReader(input),
                CancellationToken.None)
            .ToListAsync();

        Assert.HasCount(1, events);
        Assert.AreEqual("final", events[0].EventName);
        Assert.AreEqual("eof-value", events[0].Data);
    }

    [TestMethod]
    public async Task SseReader_ReadsUtf8SplitAcrossByteChunks()
    {
        await using var stream = new FragmentedReadStream(
            Encoding.UTF8.GetBytes("data: 你好\n\n"),
            maximumChunkSize: 1);
        using var reader = new StreamReader(
            stream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 128,
            leaveOpen: true);

        var events = await SseReader.ReadAsync(reader, CancellationToken.None).ToListAsync();

        Assert.HasCount(1, events);
        Assert.AreEqual("你好", events[0].Data);
    }

    [TestMethod]
    public async Task SseReader_PreCancelledToken_StopsBeforeReading()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var reader = new ThrowIfReadTextReader();

        var error = await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
            await SseReader.ReadAsync(reader, cancellation.Token).ToListAsync());

        Assert.AreEqual(cancellation.Token, error.CancellationToken);
        Assert.IsFalse(reader.ReadAttempted);
    }

    [TestMethod]
    public async Task NdjsonReader_IgnoresBlankLines_AndRejectsMalformedJsonWithoutPayloadLeak()
    {
        const string secretPayload = "not-json-secret-payload";
        const string input = "{\"message\":{\"content\":\"你\"}}\n\n" + secretPayload + "\n";

        var error = await Assert.ThrowsExactlyAsync<ProviderProtocolException>(async () =>
            await NdjsonReader.ReadAsync(
                    new StringReader(input),
                    CancellationToken.None)
                .ToListAsync());

        Assert.AreEqual("模型返回了无法解析的数据", error.Message);
        Assert.DoesNotContain(secretPayload, error.ToString(), StringComparison.Ordinal);
        Assert.IsNull(error.InnerException);
    }

    [TestMethod]
    public async Task NdjsonReader_YieldsFinalLineAtEof_AndElementOutlivesDocument()
    {
        const string input = "{\"message\":{\"content\":\"你好\"}}";

        var elements = await NdjsonReader.ReadAsync(
                new StringReader(input),
                CancellationToken.None)
            .ToListAsync();

        Assert.HasCount(1, elements);
        Assert.AreEqual(
            "你好",
            elements[0].GetProperty("message").GetProperty("content").GetString());
        Assert.AreEqual(input, elements[0].GetRawText());
    }

    [TestMethod]
    public async Task NdjsonReader_ReadsUtf8SplitAcrossByteChunks()
    {
        await using var stream = new FragmentedReadStream(
            Encoding.UTF8.GetBytes("{\"text\":\"你好\"}\n"),
            maximumChunkSize: 1);
        using var reader = new StreamReader(
            stream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 128,
            leaveOpen: true);

        var elements = await NdjsonReader.ReadAsync(reader, CancellationToken.None).ToListAsync();

        Assert.HasCount(1, elements);
        Assert.AreEqual("你好", elements[0].GetProperty("text").GetString());
    }

    [TestMethod]
    public async Task NdjsonReader_PreCancelledToken_StopsBeforeReading()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var reader = new ThrowIfReadTextReader();

        var error = await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
            await NdjsonReader.ReadAsync(reader, cancellation.Token).ToListAsync());

        Assert.AreEqual(cancellation.Token, error.CancellationToken);
        Assert.IsFalse(reader.ReadAttempted);
    }

    private sealed class ThrowIfReadTextReader : StringReader
    {
        public ThrowIfReadTextReader()
            : base(string.Empty)
        {
        }

        public bool ReadAttempted { get; private set; }

        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            ReadAttempted = true;
            throw new InvalidOperationException("The reader must not be accessed after cancellation.");
        }
    }

    private sealed class FragmentedReadStream(byte[] bytes, int maximumChunkSize) : Stream
    {
        private readonly MemoryStream _inner = new(bytes, writable: false);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _inner.Length;

        public override long Position
        {
            get => _inner.Position;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            _inner.Read(buffer, offset, Math.Min(count, maximumChunkSize));

        public override int Read(Span<byte> buffer) =>
            _inner.Read(buffer[..Math.Min(buffer.Length, maximumChunkSize)]);

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _inner.ReadAsync(
                buffer[..Math.Min(buffer.Length, maximumChunkSize)],
                cancellationToken);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }

    }
}
