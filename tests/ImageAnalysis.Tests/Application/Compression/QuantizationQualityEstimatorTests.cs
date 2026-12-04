using ImageAnalysis.Application.Compression;
using ImageAnalysis.Application.Jpeg;

namespace ImageAnalysis.Tests.Application.Compression;

public class QuantizationQualityEstimatorTests
{
    private static QuantizationTable Table(byte id, IEnumerable<int> values, QuantizationPrecision precision = QuantizationPrecision.EightBit) =>
        new(id, precision, values.Select(v => (ushort)v));

    private static QuantizationTable LibjpegTable(byte id, QuantizationTableRole role, int quality) =>
        Table(id, StandardQuantizationTables.Scaled(role, quality));

    private static JpegStructure Structure(
        IEnumerable<(byte Id, byte TableId)> components,
        IEnumerable<QuantizationTable> tables,
        byte? adobeTransform = null)
    {
        var frame = new JpegFrameHeader(
            JpegMarker.Sof0, 8, 16, 16,
            components.Select(c => new JpegFrameComponent(c.Id, 1, 1, c.TableId)));

        var applicationSegments = adobeTransform is byte transform
            ?
            [
                new JpegApplicationSegment(JpegMarker.App14, 2, 16, JpegApplicationKind.Adobe, "Adobe")
                {
                    Adobe = new AdobeHeader(100, 0, 0, transform)
                }
            ]
            : Array.Empty<JpegApplicationSegment>();

        return new JpegStructure([], [frame], tables, endOfImageOffset: 100, trailingDataLength: 0, issues: [],
            applicationSegments: applicationSegments);
    }

    // ---------- StandardQuantizationTables ----------

    [Theory]
    [InlineData(1, 5000)]
    [InlineData(25, 200)]
    [InlineData(49, 102)]
    [InlineData(50, 100)]
    [InlineData(75, 50)]
    [InlineData(100, 0)]
    public void ScaleFactor_SegueAFormulaDaLibjpeg(int quality, int expected)
    {
        Assert.Equal(expected, StandardQuantizationTables.ScaleFactor(quality));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void ScaleFactor_ForaDe1A100_LancaExcecao(int quality)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => StandardQuantizationTables.ScaleFactor(quality));
    }

    [Fact]
    public void Scaled_Qualidade50_EhATabelaDoAnexoK()
    {
        Assert.Equal(StandardQuantizationTables.Luminance, StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, 50));
        Assert.Equal(StandardQuantizationTables.Chrominance, StandardQuantizationTables.Scaled(QuantizationTableRole.Chrominance, 50));
    }

    [Fact]
    public void Scaled_Qualidade75_ValoresConhecidosDaLibjpeg()
    {
        // Primeira linha da tabela de luminância que a libjpeg grava na qualidade 75 (padrão do cjpeg).
        var table = StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, 75);

        Assert.Equal([8, 6, 5, 8, 12, 20, 26, 31], table.Take(8));
    }

    [Fact]
    public void Scaled_Qualidade100_TudoUm()
    {
        Assert.All(StandardQuantizationTables.Scaled(QuantizationTableRole.Chrominance, 100), v => Assert.Equal(1, v));
    }

    [Fact]
    public void Scaled_QualidadeBaixa_LimitaA255OuAoMaximoInformado()
    {
        Assert.Equal(255, StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, 1).Max());
        Assert.Equal(
            (121 * 5000 + 50) / 100,
            StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, 1, StandardQuantizationTables.MaxExtendedValue).Max());
    }

    [Fact]
    public void Scaled_Luminancia_QualidadesDiferentesGeramTabelasDiferentes()
    {
        var tables = Enumerable.Range(1, 100).Select(q => string.Join(",", StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, q)));

        Assert.Equal(100, tables.Distinct().Count());
    }

    [Fact]
    public void Scaled_Crominancia_SoAsQualidades1A3Coincidem()
    {
        var tables = Enumerable.Range(1, 100).Select(q => string.Join(",", StandardQuantizationTables.Scaled(QuantizationTableRole.Chrominance, q))).ToList();

        // O menor valor da base de croma é 17: até a qualidade 3 (escala 1666%) tudo passa de 255.
        Assert.Equal(98, tables.Distinct().Count());
        Assert.Equal(tables[0], tables[2]);
        Assert.NotEqual(tables[2], tables[3]);
    }

    // ---------- Estimate ----------

    [Theory]
    [InlineData(4)]
    [InlineData(30)]
    [InlineData(50)]
    [InlineData(75)]
    [InlineData(90)]
    [InlineData(95)]
    [InlineData(100)]
    public void Estimate_TabelaDaLibjpeg_AcertaAQualidadeComErroZero(int quality)
    {
        foreach (var role in new[] { QuantizationTableRole.Luminance, QuantizationTableRole.Chrominance })
        {
            var estimate = QuantizationQualityEstimator.Estimate(LibjpegTable(0, role, quality), role);

            Assert.Equal(quality, estimate.Quality);
            Assert.Equal(role, estimate.ComparedWith);
            Assert.True(estimate.IsExactMatch);
            Assert.Equal(0, estimate.MeanAbsoluteError);
            Assert.Equal(quality, estimate.LowestEquivalentQuality);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Estimate_CromaDeQualidadeMuitoBaixa_InformaAFaixaEquivalente(int quality)
    {
        var estimate = QuantizationQualityEstimator.Estimate(
            LibjpegTable(1, QuantizationTableRole.Chrominance, quality), QuantizationTableRole.Chrominance);

        Assert.Equal(3, estimate.Quality);
        Assert.Equal(1, estimate.LowestEquivalentQuality);
        Assert.True(estimate.IsExactMatch);
    }

    [Fact]
    public void Estimate_LuminanciaQualidade1_SemFaixa()
    {
        var estimate = QuantizationQualityEstimator.Estimate(
            LibjpegTable(0, QuantizationTableRole.Luminance, 1), QuantizationTableRole.Luminance);

        Assert.Equal(1, estimate.Quality);
        Assert.Equal(1, estimate.LowestEquivalentQuality);
    }

    [Fact]
    public void Estimate_TabelaPropria_QualidadeMaisProximaComErro()
    {
        // Tabela da qualidade 80 com alguns valores alterados, como faria um codificador próprio.
        var values = StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, 80);
        values[10] += 3;
        values[40] -= 2;
        values[63] += 5;

        var estimate = QuantizationQualityEstimator.Estimate(Table(0, values), QuantizationTableRole.Luminance);

        Assert.Equal(80, estimate.Quality);
        Assert.False(estimate.IsExactMatch);
        Assert.Equal(5, estimate.MaxAbsoluteError);
        Assert.Equal(10.0 / 64, estimate.MeanAbsoluteError, 10);
    }

    [Fact]
    public void Estimate_TabelaPlana_ErroAlto()
    {
        // Mesma divisão em todas as frequências: nada parecido com o Anexo K.
        var estimate = QuantizationQualityEstimator.Estimate(Table(0, Enumerable.Repeat(20, 64)), QuantizationTableRole.Luminance);

        Assert.False(estimate.IsExactMatch);
        Assert.True(estimate.MeanAbsoluteError > 5);
    }

    [Fact]
    public void Estimate_PapelDesconhecido_FicaComATabelaBaseDeMenorErro()
    {
        var table = LibjpegTable(0, QuantizationTableRole.Chrominance, 60);

        var estimate = QuantizationQualityEstimator.Estimate(table, QuantizationTableRole.Unknown);

        Assert.Equal(QuantizationTableRole.Chrominance, estimate.ComparedWith);
        Assert.Equal(60, estimate.Quality);
        Assert.True(estimate.IsExactMatch);
    }

    [Fact]
    public void Estimate_TabelaDe16BitsSemLimiteDe255_AcertaAQualidade()
    {
        var values = StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, 5, StandardQuantizationTables.MaxExtendedValue);
        Assert.True(values.Max() > 255);

        var estimate = QuantizationQualityEstimator.Estimate(
            Table(0, values, QuantizationPrecision.SixteenBit), QuantizationTableRole.Luminance);

        Assert.Equal(5, estimate.Quality);
        Assert.True(estimate.IsExactMatch);
    }

    // ---------- Assess ----------

    [Fact]
    public void Assess_YCbCrComDuasTabelas_LuminanciaECroma()
    {
        var structure = Structure(
            [(1, 0), (2, 1), (3, 1)],
            [LibjpegTable(0, QuantizationTableRole.Luminance, 85), LibjpegTable(1, QuantizationTableRole.Chrominance, 85)]);

        var assessments = QuantizationQualityEstimator.Assess(structure);

        Assert.Equal(2, assessments.Count);
        Assert.Equal(QuantizationTableRole.Luminance, assessments[0].Role);
        Assert.Equal([(byte)1], assessments[0].ComponentIds);
        Assert.Equal(QuantizationTableRole.Chrominance, assessments[1].Role);
        Assert.Equal([(byte)2, (byte)3], assessments[1].ComponentIds);
        Assert.All(assessments, a => Assert.Equal(85, a.Estimate.Quality));
        Assert.All(assessments, a => Assert.True(a.Estimate.IsExactMatch));
    }

    [Fact]
    public void Assess_TonsDeCinza_SoLuminancia()
    {
        var structure = Structure([(1, 0)], [LibjpegTable(0, QuantizationTableRole.Luminance, 70)]);

        var assessment = Assert.Single(QuantizationQualityEstimator.Assess(structure));

        Assert.Equal(QuantizationTableRole.Luminance, assessment.Role);
        Assert.Equal(70, assessment.Estimate.Quality);
    }

    [Fact]
    public void Assess_TabelaCompartilhadaPorLuminanciaECroma_PapelDesconhecido()
    {
        var structure = Structure([(1, 0), (2, 0), (3, 0)], [LibjpegTable(0, QuantizationTableRole.Luminance, 90)]);

        var assessment = Assert.Single(QuantizationQualityEstimator.Assess(structure));

        Assert.Equal(QuantizationTableRole.Unknown, assessment.Role);
        Assert.Equal([(byte)1, (byte)2, (byte)3], assessment.ComponentIds);
        Assert.Equal(QuantizationTableRole.Luminance, assessment.Estimate.ComparedWith);
    }

    [Fact]
    public void Assess_RgbPeloAdobeTransform0_PapelDesconhecido()
    {
        var structure = Structure(
            [(1, 0), (2, 1), (3, 1)],
            [LibjpegTable(0, QuantizationTableRole.Luminance, 85), LibjpegTable(1, QuantizationTableRole.Chrominance, 85)],
            adobeTransform: 0);

        Assert.All(QuantizationQualityEstimator.Assess(structure), a => Assert.Equal(QuantizationTableRole.Unknown, a.Role));
    }

    [Fact]
    public void Assess_YCbCrPeloAdobeTransform1_LuminanciaECroma()
    {
        var structure = Structure(
            [(1, 0), (2, 1), (3, 1)],
            [LibjpegTable(0, QuantizationTableRole.Luminance, 85), LibjpegTable(1, QuantizationTableRole.Chrominance, 85)],
            adobeTransform: 1);

        Assert.Equal(
            [QuantizationTableRole.Luminance, QuantizationTableRole.Chrominance],
            QuantizationQualityEstimator.Assess(structure).Select(a => a.Role));
    }

    [Fact]
    public void Assess_Cmyk_PapelDesconhecido()
    {
        var structure = Structure(
            [(1, 0), (2, 0), (3, 0), (4, 0)],
            [LibjpegTable(0, QuantizationTableRole.Luminance, 85)]);

        Assert.Equal(QuantizationTableRole.Unknown, Assert.Single(QuantizationQualityEstimator.Assess(structure)).Role);
    }

    [Fact]
    public void Assess_TabelaRedefinida_UsaAUltimaDefinicao()
    {
        var structure = Structure(
            [(1, 0)],
            [LibjpegTable(0, QuantizationTableRole.Luminance, 40), LibjpegTable(0, QuantizationTableRole.Luminance, 90)]);

        Assert.Equal(90, Assert.Single(QuantizationQualityEstimator.Assess(structure)).Estimate.Quality);
    }

    [Fact]
    public void Assess_TabelaNaoDefinida_FicaDeFora()
    {
        var structure = Structure([(1, 0), (2, 1), (3, 1)], [LibjpegTable(0, QuantizationTableRole.Luminance, 85)]);

        Assert.Equal([(byte)0], QuantizationQualityEstimator.Assess(structure).Select(a => a.Table.Id));
    }

    [Fact]
    public void Assess_SemQuadro_Vazio()
    {
        var structure = new JpegStructure([], [], [LibjpegTable(0, QuantizationTableRole.Luminance, 85)], null, 0, []);

        Assert.Empty(QuantizationQualityEstimator.Assess(structure));
    }

    // ---------- Fixtures reais ----------

    [Theory]
    [InlineData("camera.jpg")]
    [InlineData("edited.jpg")]
    [InlineData("no-metadata.jpg")]
    public void Assess_JpegReal_ReconheceATabelaDaLibjpegNaQualidade90(string fileName)
    {
        // As fixtures foram geradas pela libjpeg, em tons de cinza, com qualidade 90 (inclusive a
        // "camera.jpg", que só tem EXIF de câmera). É o caso que o Aggregator vai cruzar: EXIF de
        // câmera com tabela exata da libjpeg.
        var structure = JpegStructureParser.Parse(Fixture(fileName));

        var assessment = Assert.Single(QuantizationQualityEstimator.Assess(structure));

        Assert.Equal(QuantizationTableRole.Luminance, assessment.Role);
        Assert.Equal(90, assessment.Estimate.Quality);
        Assert.True(assessment.Estimate.IsExactMatch);
    }

    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Metadata", name));
}
