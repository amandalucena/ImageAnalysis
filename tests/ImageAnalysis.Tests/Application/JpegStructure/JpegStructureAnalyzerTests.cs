using ImageAnalysis.Application.Exceptions;
using ImageAnalysis.Application.JpegStructure;
using ImageAnalysis.Domain.Enums;
using ImageAnalysis.Domain.Interfaces;
using ImageAnalysis.Domain.ValueObjects;
using ImageAnalysis.Tests.Application.Fakes;

namespace ImageAnalysis.Tests.Application.JpegStructure;

public class JpegStructureAnalyzerTests
{
    private readonly FakeImageStorage _storage = new();

    private AnalyzerContext Store(byte[] content, string mimeType = "image/jpeg")
    {
        var image = new ImageFile("foto.jpg", $"uploads/{Guid.NewGuid()}/original.jpg", Math.Max(content.Length, 1), new string('a', 64), mimeType);
        _storage.Files[image.StoragePath] = content;
        return new AnalyzerContext(Guid.NewGuid(), image);
    }

    private static AnalyzerContext ContextFor(string storagePath, string mimeType = "image/jpeg") =>
        new(Guid.NewGuid(), new ImageFile("foto.jpg", storagePath, 1, new string('a', 64), mimeType));

    [Fact]
    public async Task JpegSemProblemas_ResultadoVazio()
    {
        var context = Store(JpegBuilder.Minimal().Eoi().Build());

        var result = await new JpegStructureAnalyzer(_storage).AnalyzeAsync(context);

        Assert.Empty(result.Findings);
    }

    [Fact]
    public async Task JpegComProblemas_AplicaAsRegras()
    {
        var bytes = JpegBuilder.Minimal().Eoi().Raw(0x01, 0x02).Build();
        var context = Store(bytes);

        var result = await new JpegStructureAnalyzer(_storage).AnalyzeAsync(context);

        Assert.Equal(
            JpegStructureFindingRules.Evaluate(JpegStructureParser.Parse(bytes)).Findings.Select(f => f.Name),
            result.Findings.Select(f => f.Name));
        Assert.Equal(JpegStructureFindingNames.TrailingData, Assert.Single(result.Findings).Name);
    }

    [Fact]
    public async Task MimeQueNaoEJpeg_ResultadoVazioSemLerOStorage()
    {
        // O caminho não existe no storage: se o analisador tentasse ler, lançaria FileNotFoundException.
        var context = ContextFor("uploads/x/original.png", "image/png");

        var result = await new JpegStructureAnalyzer(_storage).AnalyzeAsync(context);

        Assert.Same(AnalyzerResult.Empty, result);
    }

    [Fact]
    public async Task ConteudoSemSoi_ResultadoVazio()
    {
        var context = Store([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var result = await new JpegStructureAnalyzer(_storage).AnalyzeAsync(context);

        Assert.Same(AnalyzerResult.Empty, result);
    }

    [Fact]
    public async Task ImagemAusenteNoStorage_PropagaFileNotFound()
    {
        var context = ContextFor("uploads/nao-existe/original.jpg");

        await Assert.ThrowsAsync<FileNotFoundException>(() => new JpegStructureAnalyzer(_storage).AnalyzeAsync(context));
    }

    [Fact]
    public async Task ArquivoNoLimite_EhAnalisado()
    {
        var bytes = new byte[JpegStructureAnalyzer.MaxFileSizeInBytes];
        JpegBuilder.Minimal().Eoi().Build().CopyTo(bytes, 0);
        var context = Store(bytes);

        var result = await new JpegStructureAnalyzer(_storage).AnalyzeAsync(context);

        Assert.Equal(JpegStructureFindingNames.TrailingData, Assert.Single(result.Findings).Name);
    }

    [Fact]
    public async Task StreamComTamanhoAcimaDoLimite_LancaImageTooLarge()
    {
        var context = Store(new byte[JpegStructureAnalyzer.MaxFileSizeInBytes + 1]);

        var ex = await Assert.ThrowsAsync<ImageTooLargeException>(() => new JpegStructureAnalyzer(_storage).AnalyzeAsync(context));

        Assert.Equal(JpegStructureAnalyzer.MaxFileSizeInBytes, ex.MaxSizeInBytes);
    }

    [Fact]
    public async Task StreamSemTamanhoAcimaDoLimite_ParaDeLerLogoDepoisDoLimite()
    {
        var stream = new UnseekableStream(JpegStructureAnalyzer.MaxFileSizeInBytes * 4L);
        var storage = new SingleStreamStorage(stream);

        await Assert.ThrowsAsync<ImageTooLargeException>(
            () => new JpegStructureAnalyzer(storage).AnalyzeAsync(ContextFor("uploads/x/original.jpg")));

        Assert.True(stream.BytesRead <= JpegStructureAnalyzer.MaxFileSizeInBytes + 81_920);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public async Task StreamSemTamanhoDentroDoLimite_EhAnalisado()
    {
        var bytes = JpegBuilder.Minimal().Eoi().Raw(0x01).Build();
        var storage = new SingleStreamStorage(new UnseekableStream(bytes.Length, bytes));

        var result = await new JpegStructureAnalyzer(storage).AnalyzeAsync(ContextFor("uploads/x/original.jpg"));

        Assert.Equal(JpegStructureFindingNames.TrailingData, Assert.Single(result.Findings).Name);
    }

    [Fact]
    public async Task CancelamentoAntesDeComecar_LancaOperationCanceled()
    {
        var context = Store(JpegBuilder.Minimal().Eoi().Build());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new JpegStructureAnalyzer(_storage).AnalyzeAsync(context, cts.Token));
    }

    [Fact]
    public void Source_EhJpegStructure()
    {
        Assert.Equal(SourceFindingType.JpegStructure, new JpegStructureAnalyzer(_storage).Source);
    }

    [Fact]
    public async Task ContextoNulo_LancaExcecao()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => new JpegStructureAnalyzer(_storage).AnalyzeAsync(null!));
    }

    // Stream que não informa o tamanho, como o de um object storage remoto. Depois do prefixo,
    // devolve zeros até completar o tamanho, sem alocar o conteúdo.
    private sealed class UnseekableStream(long length, byte[]? prefix = null) : Stream
    {
        private readonly byte[] _prefix = prefix ?? [];

        public long BytesRead { get; private set; }
        public bool Disposed { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - BytesRead);
            for (var i = 0; i < n; i++)
            {
                var position = BytesRead + i;
                buffer[offset + i] = position < _prefix.Length ? _prefix[position] : (byte)0;
            }

            BytesRead += n;
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class SingleStreamStorage(Stream stream) : IImageStorage
    {
        public Task SaveAsync(string key, Stream content, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<Stream> OpenReadAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult(stream);
    }
}
