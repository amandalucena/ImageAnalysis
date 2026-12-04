using ImageAnalysis.Application.Compression;
using ImageAnalysis.Application.Jpeg;

namespace ImageAnalysis.Tests.Application.Compression;

public class DoubleCompressionDetectorTests
{
    // ---------- Simulação ----------

    // Coeficiente DCT não quantizado de uma frequência: laplaciana cuja escala cai com a
    // frequência, como nas fotografias. heavyTail mistura uma segunda laplaciana mais larga, para
    // que o histograma não seja geométrico (o modelo simples não pode depender disso).
    private static double Coefficient(Random random, int zigzag, bool heavyTail)
    {
        var scale = 40.0 / (1 + 0.25 * zigzag);
        if (heavyTail && random.NextDouble() < 0.3)
            scale *= 3;

        var u = random.NextDouble() - 0.5;
        return -scale * Math.Sign(u) * Math.Log(1 - 2 * Math.Abs(u));
    }

    private static double Gaussian(Random random, double sigma) =>
        sigma * Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());

    /// <summary>
    /// Blocos quantizados com a tabela libjpeg de qualidade secondQuality; se firstQuality for
    /// informada, cada coeficiente passa antes pela tabela dessa qualidade e por um ruído de
    /// arredondamento, como numa imagem descomprimida e gravada de novo.
    /// </summary>
    private static List<short[]> Blocks(int count, int secondQuality, int? firstQuality = null, int seed = 1, bool heavyTail = false)
    {
        var random = new Random(seed);
        var second = Luma(secondQuality);
        var first = firstQuality is { } q ? Luma(q) : null;

        var blocks = new List<short[]>(count);
        for (var b = 0; b < count; b++)
        {
            var block = new short[64];
            for (var k = 1; k < 64; k++)
            {
                var position = TestJpegEncoder.ZigzagToNatural[k];
                var value = Coefficient(random, k, heavyTail);

                if (first is not null)
                    value = Math.Round(value / first[position]) * first[position] + Gaussian(random, 0.4);

                block[position] = (short)Math.Round(value / second[position]);
            }

            blocks.Add(block);
        }

        return blocks;
    }

    private static int[] Luma(int quality) =>
        StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, quality);

    private static DoubleCompressionAssessment Assess(IEnumerable<short[]> blocks, int secondQuality)
    {
        var histograms = new CoefficientHistograms(0);
        foreach (var block in blocks)
            histograms.Add(block);

        return DoubleCompressionDetector.Assess(histograms, Luma(secondQuality));
    }

    // ---------- Compressão simples ----------

    [Theory]
    [InlineData(95)]
    [InlineData(90)]
    [InlineData(75)]
    [InlineData(50)]
    public void Assess_CompressaoSimples_NaoDetecta(int quality)
    {
        for (var seed = 1; seed <= 3; seed++)
        {
            var result = Assess(Blocks(20_000, quality, seed: seed), quality);

            Assert.Equal(DoubleCompressionVerdict.NotDetected, result.Verdict);
            Assert.Null(result.PrimaryQuality);
        }
    }

    [Theory]
    [InlineData(90)]
    [InlineData(75)]
    public void Assess_CompressaoSimplesComHistogramaNaoGeometrico_NaoDetecta(int quality)
    {
        var result = Assess(Blocks(20_000, quality, heavyTail: true), quality);

        Assert.Equal(DoubleCompressionVerdict.NotDetected, result.Verdict);
    }

    [Fact]
    public void Assess_MesmaQualidadeDuasVezes_NaoDetecta()
    {
        // q₁ = q₂ não deixa padrão: é uma limitação conhecida do método.
        var result = Assess(Blocks(20_000, 85, firstQuality: 85), 85);

        Assert.Equal(DoubleCompressionVerdict.NotDetected, result.Verdict);
    }

    // ---------- Dupla compressão ----------

    [Theory]
    [InlineData(70, 90)]
    [InlineData(60, 85)]
    [InlineData(50, 80)]
    public void Assess_PrimeiraCompressaoMaisForte_DetectaEEstimaAQualidade(int first, int second)
    {
        var result = Assess(Blocks(20_000, second, firstQuality: first), second);

        Assert.Equal(DoubleCompressionVerdict.Detected, result.Verdict);
        Assert.True(result.PositiveFrequencies >= DoubleCompressionDetector.MinPositiveFrequencies);
        Assert.NotNull(result.PrimaryQuality);
        Assert.InRange(result.PrimaryQuality!.Value, first - 3, first + 3);

        // Na maioria das frequências positivas, q₁ estimado é o passo da primeira tabela; nas
        // outras pode sair um múltiplo ou divisor dele, que deixa um padrão parecido.
        var table = Luma(first);
        var positives = result.Frequencies.Where(f => f.IsPositive).ToList();
        var matches = positives.Count(f => Math.Abs(f.PrimaryStep!.Value - table[f.Position]) <= 1);
        Assert.True(matches >= 0.75 * positives.Count, $"{matches} de {positives.Count} frequências com q₁ certo.");
    }

    [Fact]
    public void Assess_PrimeiraCompressaoMaisFraca_Detecta()
    {
        // q₁ < q₂: picos periódicos em vez de valores vazios.
        var result = Assess(Blocks(30_000, 50, firstQuality: 80), 50);

        Assert.Equal(DoubleCompressionVerdict.Detected, result.Verdict);
    }

    [Fact]
    public void Assess_DuplaCompressaoDecodificadaDeUmJpeg_Detecta()
    {
        // Ida e volta pelo decodificador: os blocos simulados viram um JPEG, que é lido de novo.
        var blocks = Blocks(64 * 64, 90, firstQuality: 60);
        var data = new TestJpegEncoder
        {
            Width = 512,
            Height = 512,
            Blocks = (_, row, column) => blocks[row * 64 + column]
        }.Encode();

        var histograms = new CoefficientHistograms(0);
        var decoded = JpegCoefficientDecoder.Decode(data, JpegStructureParser.Parse(data), histograms);
        var result = DoubleCompressionDetector.Assess(histograms, Luma(90));

        Assert.Equal(JpegCoefficientDecodeStatus.Complete, decoded.Status);
        Assert.Equal(4096, histograms.BlockCount);
        Assert.Equal(DoubleCompressionVerdict.Detected, result.Verdict);
    }

    // ---------- Não avaliável ----------

    [Fact]
    public void Assess_PoucosBlocos_NaoAvaliavelComMotivo()
    {
        var result = Assess(Blocks(50, 90, firstQuality: 60), 90);

        Assert.Equal(DoubleCompressionVerdict.NotEvaluable, result.Verdict);
        Assert.NotNull(result.NotEvaluableReason);
        Assert.All(result.Frequencies, f => Assert.Null(f.Score));
    }

    [Fact]
    public void Assess_TabelaComPassosUm_NaoAvaliavel()
    {
        // Qualidade 100: todos os passos são 1 e o histograma não carrega a primeira tabela.
        var result = Assess(Blocks(20_000, 100, firstQuality: 70), 100);

        Assert.Equal(DoubleCompressionVerdict.NotEvaluable, result.Verdict);
    }

    [Fact]
    public void Assess_ImagemLisa_NaoAvaliavel()
    {
        // Só zeros nos AC: nada a medir.
        var result = Assess(Enumerable.Range(0, 5_000).Select(_ => new short[64]), 90);

        Assert.Equal(DoubleCompressionVerdict.NotEvaluable, result.Verdict);
    }

    [Fact]
    public void Assess_TabelaComTamanhoErrado_LancaExcecao()
    {
        Assert.Throws<ArgumentException>(() => DoubleCompressionDetector.Assess(new CoefficientHistograms(0), new int[63]));
    }

    // ---------- Histogramas ----------

    [Fact]
    public void Histogramas_ContamValorAbsolutoPorFrequenciaEExcessoAcimaDoMaximo()
    {
        var histograms = new CoefficientHistograms(0, [1, 8]);
        var block = new short[64];
        block[1] = -3;
        block[8] = 500;

        histograms.Add(block);
        block[1] = 3;
        histograms.Add(block);

        Assert.Equal(2, histograms.BlockCount);
        Assert.Equal(2, histograms.Count(0, 3));
        Assert.Equal(0, histograms.Count(1, CoefficientHistograms.MaxMagnitude));
        Assert.Equal(2, histograms.Overflow(1));
    }

    [Fact]
    public void Histogramas_ComoVisitorIgnoramOutrosComponentes()
    {
        var histograms = new CoefficientHistograms(0);
        var block = new short[64];

        histograms.Visit(1, 0, 0, block);
        histograms.Visit(0, 0, 0, block);

        Assert.Equal(1, histograms.BlockCount);
    }

    [Fact]
    public void Histogramas_PosicoesPadraoSaoAsQuatorzePrimeirasAcEmZigueZague()
    {
        Assert.Equal([1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4], CoefficientHistograms.DefaultPositions);
    }

    [Fact]
    public void Histogramas_PosicaoInvalida_LancaExcecao()
    {
        Assert.Throws<ArgumentException>(() => new CoefficientHistograms(0, [64]));
        Assert.Throws<ArgumentException>(() => new CoefficientHistograms(0, []));
        Assert.Throws<ArgumentException>(() => new CoefficientHistograms(0).Add(new short[10]));
    }
}
