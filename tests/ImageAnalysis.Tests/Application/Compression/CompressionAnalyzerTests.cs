using ImageAnalysis.Application.Compression;
using ImageAnalysis.Domain.Enums;
using ImageAnalysis.Domain.ValueObjects;
using ImageAnalysis.Tests.Application.Fakes;

namespace ImageAnalysis.Tests.Application.Compression;

public class CompressionAnalyzerTests
{
    private readonly FakeImageStorage _storage = new();

    private CompressionAnalyzer Analyzer() => new(_storage);

    [Fact]
    public void Source_EhCompression()
    {
        Assert.Equal(SourceFindingType.Compression, Analyzer().Source);
    }

    [Theory]
    [InlineData("camera.jpg")]
    [InlineData("edited.jpg")]
    public async Task JpegReal_GeraPerfilDeQuantizacaoEAvaliacaoDeDuplaCompressao(string fileName)
    {
        var context = Store(Fixture(fileName), "image/jpeg");

        var result = await Analyzer().AnalyzeAsync(context);

        Assert.Equal(
            [CompressionFindingNames.QuantizationProfile, CompressionFindingNames.DoubleCompression],
            result.Findings.Select(f => f.Name));

        // As fixtures são pequenas demais para os histogramas: não avaliável, nunca detectado.
        var evidence = Assert.Single(result.Findings[1].Evidences);
        Assert.Equal(CompressionEvidenceNames.DoubleCompressionNotEvaluable, evidence.Name);
    }

    [Fact]
    public void Analyze_DuplaCompressaoSimulada_Detecta()
    {
        var data = SimulatedJpeg(firstQuality: 60, secondQuality: 90);

        var result = CompressionAnalyzer.Analyze(data);

        var evidence = Assert.Single(result.Findings.Single(f => f.Name == CompressionFindingNames.DoubleCompression).Evidences);
        Assert.Equal(CompressionEvidenceNames.DoubleCompressionDetected, evidence.Name);
        Assert.Equal(EvidenceDirection.SupportsManipulation, evidence.Direction);
    }

    [Fact]
    public void Analyze_CompressaoSimplesSimulada_NaoDetecta()
    {
        var data = SimulatedJpeg(firstQuality: null, secondQuality: 90);

        var result = CompressionAnalyzer.Analyze(data);

        var evidence = Assert.Single(result.Findings.Single(f => f.Name == CompressionFindingNames.DoubleCompression).Evidences);
        Assert.Equal(CompressionEvidenceNames.DoubleCompressionNotDetected, evidence.Name);
    }

    [Fact]
    public void Analyze_JpegProgressivo_NivelUmENivelDoisNaoAvaliavel()
    {
        var data = new TestJpegEncoder { FrameMarker = ImageAnalysis.Application.Jpeg.JpegMarker.Sof2, Blocks = (_, _, _) => new short[64] }.Encode();

        var result = CompressionAnalyzer.Analyze(data);

        var evidence = Assert.Single(result.Findings.Single(f => f.Name == CompressionFindingNames.DoubleCompression).Evidences);
        Assert.Equal(CompressionEvidenceNames.DoubleCompressionNotEvaluable, evidence.Name);
        Assert.Contains("progressive", evidence.Description);
        Assert.Contains(result.Findings, f => f.Name == CompressionFindingNames.QuantizationProfile);
    }

    [Fact]
    public void Analyze_LixoComCabecalhoJpeg_NaoLancaExcecao()
    {
        var random = new Random(7);
        for (var i = 0; i < 200; i++)
        {
            var data = new byte[random.Next(2, 2000)];
            random.NextBytes(data);
            data[0] = 0xFF;
            data[1] = 0xD8;

            var result = CompressionAnalyzer.Analyze(data);

            Assert.Contains(result.Findings, f => f.Name == CompressionFindingNames.DoubleCompression);
        }
    }

    [Fact]
    public void Analyze_JpegTruncado_AvaliaComOsBlocosLidos()
    {
        var data = SimulatedJpeg(firstQuality: 60, secondQuality: 90);

        var result = CompressionAnalyzer.Analyze(data.AsSpan(0, data.Length * 3 / 4));

        var evidence = Assert.Single(result.Findings.Single(f => f.Name == CompressionFindingNames.DoubleCompression).Evidences);
        Assert.Contains("problema(s)", evidence.Description);
    }

    [Fact]
    public async Task ImagemQueNaoEhJpeg_DevolveVazioSemAbrirOArquivo()
    {
        var result = await Analyzer().AnalyzeAsync(Context("image/png"));

        Assert.Same(AnalyzerResult.Empty, result);
    }

    [Fact]
    public async Task ArquivoAcimaDoLimite_NaoAvaliavelSemLer()
    {
        // Sem o arquivo no storage: se o analisador tentasse abrir, lançaria FileNotFoundException.
        var result = await Analyzer().AnalyzeAsync(Context("image/jpeg", CompressionAnalyzer.MaxImageBytes + 1));

        var evidence = Assert.Single(Assert.Single(result.Findings).Evidences);
        Assert.Equal(CompressionEvidenceNames.DoubleCompressionNotEvaluable, evidence.Name);
        Assert.Contains("limite", evidence.Description);
    }

    [Fact]
    public async Task ArquivoMaiorQueOTamanhoRegistrado_ParaNoLimite()
    {
        // O tamanho registrado é pequeno, mas o storage devolve mais que o limite.
        var context = Context("image/jpeg", 100);
        _storage.Files[context.Image.StoragePath] = new byte[CompressionAnalyzer.MaxImageBytes + 10];

        var result = await Analyzer().AnalyzeAsync(context);

        Assert.Contains("limite", Assert.Single(Assert.Single(result.Findings).Evidences).Description);
    }

    [Fact]
    public async Task ImagemAusenteNoStorage_LancaFileNotFoundException()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() => Analyzer().AnalyzeAsync(Context("image/jpeg")));
    }

    [Fact]
    public async Task TokenCancelado_Cancela()
    {
        var context = Store(Fixture("camera.jpg"), "image/jpeg");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Analyzer().AnalyzeAsync(context, new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task ContextoNulo_LancaExcecao()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => Analyzer().AnalyzeAsync(null!));
    }

    // JPEG em tons de cinza de 512 × 512 com a tabela libjpeg de secondQuality no DQT, e
    // coeficientes laplacianos quantizados uma vez ou duas (firstQuality).
    private static byte[] SimulatedJpeg(int? firstQuality, int secondQuality)
    {
        var second = StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, secondQuality);
        var first = firstQuality is { } q ? StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, q) : null;
        var random = new Random(3);
        var blocks = new short[64 * 64][];

        for (var b = 0; b < blocks.Length; b++)
        {
            var block = new short[64];
            for (var k = 1; k < 64; k++)
            {
                var position = TestJpegEncoder.ZigzagToNatural[k];
                var u = random.NextDouble() - 0.5;
                var value = -40.0 / (1 + 0.25 * k) * Math.Sign(u) * Math.Log(1 - 2 * Math.Abs(u));
                if (first is not null)
                    value = Math.Round(value / first[position]) * first[position] + (random.NextDouble() - 0.5);

                block[position] = (short)Math.Round(value / second[position]);
            }

            blocks[b] = block;
        }

        var data = new TestJpegEncoder { Width = 512, Height = 512, Blocks = (_, row, column) => blocks[row * 64 + column] }.Encode();

        // O codificador de teste grava passos 1 no DQT; troca a tabela 0 pela de secondQuality, em zigue-zague.
        var dqt = Enumerable.Range(0, data.Length - 1).First(i => data[i] == 0xFF && data[i + 1] == 0xDB);
        for (var k = 0; k < 64; k++)
            data[dqt + 5 + k] = (byte)second[TestJpegEncoder.ZigzagToNatural[k]];

        return data;
    }

    private AnalyzerContext Store(byte[] bytes, string mimeType)
    {
        var context = Context(mimeType, bytes.Length);
        _storage.Files[context.Image.StoragePath] = bytes;
        return context;
    }

    private static AnalyzerContext Context(string mimeType, long size = 100) =>
        new(Guid.NewGuid(), new ImageFile("foto.jpg", $"uploads/{Guid.NewGuid()}/original", size, new string('a', 64), mimeType));

    private static byte[] Fixture(string fileName) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Metadata", fileName));
}
