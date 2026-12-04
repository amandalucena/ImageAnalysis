using ImageAnalysis.Application.Compression;
using ImageAnalysis.Application.Jpeg;
using ImageAnalysis.Domain.Enums;
using ImageAnalysis.Domain.ValueObjects;

namespace ImageAnalysis.Tests.Application.Compression;

public class CompressionFindingRulesTests
{
    private static QuantizationTableAssessment Assessment(
        byte tableId, QuantizationTableRole role, int[] values, params byte[] componentIds)
    {
        var table = new QuantizationTable(tableId, QuantizationPrecision.EightBit, values.Select(v => (ushort)v));
        return new QuantizationTableAssessment(table, role, componentIds, QuantizationQualityEstimator.Estimate(table, role));
    }

    private static QuantizationTableAssessment Libjpeg(byte tableId, QuantizationTableRole role, int quality, params byte[] componentIds) =>
        Assessment(tableId, role, StandardQuantizationTables.Scaled(role, quality), componentIds);

    // Tabela da qualidade informada com alguns valores alterados, como a de um codificador próprio.
    private static QuantizationTableAssessment Custom(byte tableId, QuantizationTableRole role, int quality, params byte[] componentIds)
    {
        var values = StandardQuantizationTables.Scaled(role, quality);
        values[5] += 2;
        values[20] += 3;
        values[63] -= 1;
        return Assessment(tableId, role, values, componentIds);
    }

    private static QuantizationTableAssessment AllOnes(byte tableId, QuantizationTableRole role, params byte[] componentIds) =>
        Assessment(tableId, role, Enumerable.Repeat(1, 64).ToArray(), componentIds);

    private static AnalyzerEvidence SingleEvidence(AnalyzerFinding? finding, string findingName, string evidenceName)
    {
        Assert.NotNull(finding);
        Assert.Equal(findingName, finding.Name);
        var evidence = Assert.Single(finding.Evidences);
        Assert.Equal(evidenceName, evidence.Name);
        return evidence;
    }

    // ---------- Evaluate ----------

    [Fact]
    public void Evaluate_SemTabelasAvaliadas_ResultadoVazio()
    {
        Assert.Same(AnalyzerResult.Empty, CompressionFindingRules.Evaluate([]));
    }

    [Fact]
    public void Evaluate_TabelasDaLibjpegNaMesmaQualidade_SoOPerfil()
    {
        var result = CompressionFindingRules.Evaluate(
        [
            Libjpeg(0, QuantizationTableRole.Luminance, 85, 1),
            Libjpeg(1, QuantizationTableRole.Chrominance, 85, 2, 3)
        ]);

        var finding = Assert.Single(result.Findings);
        Assert.Equal(CompressionFindingNames.QuantizationProfile, finding.Name);
    }

    [Fact]
    public void Evaluate_ComInconsistencia_OrdemFixa()
    {
        var result = CompressionFindingRules.Evaluate(
        [
            Libjpeg(0, QuantizationTableRole.Luminance, 90, 1),
            Libjpeg(1, QuantizationTableRole.Chrominance, 50, 2, 3)
        ]);

        Assert.Equal(
            [CompressionFindingNames.QuantizationProfile, CompressionFindingNames.InconsistentQuantization],
            result.Findings.Select(f => f.Name));
    }

    [Fact]
    public void Evaluate_NenhumaEvidenciaAFavorDeAutenticidadeNemHigh()
    {
        var zero = StandardQuantizationTables.Scaled(QuantizationTableRole.Chrominance, 60);
        zero[10] = 0;

        var result = CompressionFindingRules.Evaluate(
        [
            Custom(0, QuantizationTableRole.Luminance, 90, 1),
            Assessment(1, QuantizationTableRole.Chrominance, zero, 2, 3)
        ]);

        var evidences = result.Findings.SelectMany(f => f.Evidences).ToList();
        Assert.NotEmpty(evidences);
        Assert.All(evidences, e => Assert.NotEqual(EvidenceDirection.SupportsAuthenticity, e.Direction));
        Assert.All(evidences, e => Assert.NotEqual(EvidenceStrength.High, e.Strength));
    }

    // ---------- QuantizationProfile ----------

    [Fact]
    public void QuantizationProfile_TabelaDaLibjpeg_EvidenciaNeutralComAQualidade()
    {
        var evidence = SingleEvidence(
            CompressionFindingRules.QuantizationProfile([Libjpeg(0, QuantizationTableRole.Luminance, 90, 1)]),
            CompressionFindingNames.QuantizationProfile,
            CompressionEvidenceNames.LibjpegQuantizationTable);

        Assert.Equal(EvidenceStrength.Low, evidence.Strength);
        Assert.Equal(EvidenceDirection.Neutral, evidence.Direction);
        Assert.Contains("tabela de luminância 0 (componente 1)", evidence.Description);
        Assert.Contains("na qualidade 90", evidence.Description);
        Assert.Contains("não indica edição", evidence.Description);
    }

    [Fact]
    public void QuantizationProfile_TabelaPropria_CitaAQualidadeMaisParecidaEADiferenca()
    {
        var evidence = SingleEvidence(
            CompressionFindingRules.QuantizationProfile([Custom(0, QuantizationTableRole.Luminance, 80, 1)]),
            CompressionFindingNames.QuantizationProfile,
            CompressionEvidenceNames.CustomQuantizationTable);

        Assert.Equal(EvidenceDirection.Neutral, evidence.Direction);
        Assert.Contains("qualidade 80", evidence.Description);
        Assert.Contains("diferença média de 0,1 e máxima de 3", evidence.Description);
        Assert.Contains("não indica a origem", evidence.Description);
    }

    [Fact]
    public void QuantizationProfile_TabelaTodaDeUm_NaoIdentificaALibjpeg()
    {
        var evidence = SingleEvidence(
            CompressionFindingRules.QuantizationProfile([AllOnes(0, QuantizationTableRole.Luminance, 1)]),
            CompressionFindingNames.QuantizationProfile,
            CompressionEvidenceNames.MaximumQualityTable);

        Assert.DoesNotContain("libjpeg", evidence.Description);
    }

    [Fact]
    public void QuantizationProfile_CromaDeQualidadeMuitoBaixa_CitaAFaixa()
    {
        var evidence = SingleEvidence(
            CompressionFindingRules.QuantizationProfile([Libjpeg(1, QuantizationTableRole.Chrominance, 2, 2, 3)]),
            CompressionFindingNames.QuantizationProfile,
            CompressionEvidenceNames.LibjpegQuantizationTable);

        Assert.Contains("nas qualidades 1 a 3", evidence.Description);
        Assert.Contains("componentes 2, 3", evidence.Description);
    }

    [Fact]
    public void QuantizationProfile_UmaEvidenciaPorTabelaNaOrdemDasAvaliacoes()
    {
        var finding = CompressionFindingRules.QuantizationProfile(
        [
            Libjpeg(0, QuantizationTableRole.Luminance, 75, 1),
            Custom(1, QuantizationTableRole.Chrominance, 75, 2, 3)
        ]);

        Assert.NotNull(finding);
        Assert.Equal(
            [CompressionEvidenceNames.LibjpegQuantizationTable, CompressionEvidenceNames.CustomQuantizationTable],
            finding.Evidences.Select(e => e.Name));
    }

    [Fact]
    public void QuantizationProfile_PapelDesconhecido_DescricaoSemLuminanciaNemCroma()
    {
        var evidence = SingleEvidence(
            CompressionFindingRules.QuantizationProfile(
                [Assessment(0, QuantizationTableRole.Unknown, StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, 85), 1, 2, 3)]),
            CompressionFindingNames.QuantizationProfile,
            CompressionEvidenceNames.LibjpegQuantizationTable);

        Assert.Contains("A tabela de quantização 0 (componentes 1, 2, 3)", evidence.Description);
    }

    // ---------- InconsistentQuantization ----------

    [Fact]
    public void InconsistentQuantization_LibjpegEmQualidadesDiferentes_MixedNeutral()
    {
        var evidence = SingleEvidence(
            CompressionFindingRules.InconsistentQuantization(
            [
                Libjpeg(0, QuantizationTableRole.Luminance, 90, 1),
                Libjpeg(1, QuantizationTableRole.Chrominance, 50, 2, 3)
            ]),
            CompressionFindingNames.InconsistentQuantization,
            CompressionEvidenceNames.MixedLibjpegQualities);

        Assert.Equal(EvidenceDirection.Neutral, evidence.Direction);
        Assert.Contains("na qualidade 90", evidence.Description);
        Assert.Contains("na qualidade 50", evidence.Description);
    }

    [Fact]
    public void InconsistentQuantization_CromaNaFaixaDeQualidadesQueIncluiALuminancia_SemAchado()
    {
        // Croma nas qualidades 1 a 3 (mesma tabela) e luminância na 2: compatíveis.
        Assert.Null(CompressionFindingRules.InconsistentQuantization(
        [
            Libjpeg(0, QuantizationTableRole.Luminance, 2, 1),
            Libjpeg(1, QuantizationTableRole.Chrominance, 2, 2, 3)
        ]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InconsistentQuantization_UmaDaLibjpegEOutraPropria_PartialNeutral(bool lumaIsLibjpeg)
    {
        var luma = lumaIsLibjpeg ? Libjpeg(0, QuantizationTableRole.Luminance, 85, 1) : Custom(0, QuantizationTableRole.Luminance, 85, 1);
        var chroma = lumaIsLibjpeg ? Custom(1, QuantizationTableRole.Chrominance, 85, 2, 3) : Libjpeg(1, QuantizationTableRole.Chrominance, 85, 2, 3);

        var evidence = SingleEvidence(
            CompressionFindingRules.InconsistentQuantization([luma, chroma]),
            CompressionFindingNames.InconsistentQuantization,
            CompressionEvidenceNames.PartialLibjpegTables);

        Assert.Equal(EvidenceDirection.Neutral, evidence.Direction);
        Assert.Contains(lumaIsLibjpeg ? "A tabela de luminância é exatamente" : "A tabela de croma é exatamente", evidence.Description);
    }

    [Fact]
    public void InconsistentQuantization_DuasTabelasProprias_SemAchado()
    {
        Assert.Null(CompressionFindingRules.InconsistentQuantization(
        [
            Custom(0, QuantizationTableRole.Luminance, 92, 1),
            Custom(1, QuantizationTableRole.Chrominance, 88, 2, 3)
        ]));
    }

    [Fact]
    public void InconsistentQuantization_TabelaTodaDeUmComOutraPropria_SemAchado()
    {
        // Luminância na qualidade máxima de qualquer codificador: não identifica a libjpeg.
        Assert.Null(CompressionFindingRules.InconsistentQuantization(
        [
            AllOnes(0, QuantizationTableRole.Luminance, 1),
            Custom(1, QuantizationTableRole.Chrominance, 95, 2, 3)
        ]));
    }

    [Fact]
    public void InconsistentQuantization_PapelDesconhecido_NaoComparaQualidades()
    {
        Assert.Null(CompressionFindingRules.InconsistentQuantization(
        [
            Assessment(0, QuantizationTableRole.Unknown, StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, 90), 1),
            Assessment(1, QuantizationTableRole.Unknown, StandardQuantizationTables.Scaled(QuantizationTableRole.Chrominance, 40), 2, 3)
        ]));
    }

    [Fact]
    public void InconsistentQuantization_PassoZero_LowAFavorDeManipulacao()
    {
        var values = StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, 85);
        values[0] = 0;
        values[9] = 0;

        var evidence = SingleEvidence(
            CompressionFindingRules.InconsistentQuantization([Assessment(0, QuantizationTableRole.Luminance, values, 1)]),
            CompressionFindingNames.InconsistentQuantization,
            CompressionEvidenceNames.ZeroQuantizationStep);

        Assert.Equal(EvidenceStrength.Low, evidence.Strength);
        Assert.Equal(EvidenceDirection.SupportsManipulation, evidence.Direction);
        Assert.Contains("passo zero em 2 posição(ões)", evidence.Description);
    }

    [Fact]
    public void InconsistentQuantization_MesmaQualidadeNaLibjpeg_SemAchado()
    {
        Assert.Null(CompressionFindingRules.InconsistentQuantization(
        [
            Libjpeg(0, QuantizationTableRole.Luminance, 75, 1),
            Libjpeg(1, QuantizationTableRole.Chrominance, 75, 2, 3)
        ]));
    }

    // ---------- Fixtures reais ----------

    [Fact]
    public void Evaluate_FotoDeTeste_PerfilDaLibjpegNaQualidade90()
    {
        var structure = JpegStructureParser.Parse(
            File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Metadata", "camera.jpg")));

        var result = CompressionFindingRules.Evaluate(QuantizationQualityEstimator.Assess(structure));

        var evidence = SingleEvidence(
            Assert.Single(result.Findings),
            CompressionFindingNames.QuantizationProfile,
            CompressionEvidenceNames.LibjpegQuantizationTable);
        Assert.Contains("na qualidade 90", evidence.Description);
    }
}
