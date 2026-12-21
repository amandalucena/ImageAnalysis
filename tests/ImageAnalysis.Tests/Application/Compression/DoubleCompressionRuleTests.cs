using ImageAnalysis.Application.Compression;
using ImageAnalysis.Domain.Enums;

namespace ImageAnalysis.Tests.Application.Compression;

public class DoubleCompressionRuleTests
{
    // Avaliação montada à mão: positives frequências com score alto, o resto das usáveis com zero.
    private static DoubleCompressionAssessment Assessment(
        DoubleCompressionVerdict verdict, int positives = 0, int usable = 14, int? primaryQuality = null, string? reason = null)
    {
        var frequencies = Enumerable.Range(0, 14)
            .Select(i => new FrequencyAssessment(
                i + 1, 3, 1000, 20,
                i < usable ? (i < positives ? 100.0 : 0.0) : null,
                i < positives ? 6 : null))
            .ToList();

        return new DoubleCompressionAssessment(verdict, frequencies, primaryQuality, reason);
    }

    private static ImageAnalysis.Domain.ValueObjects.AnalyzerEvidence Evidence(CoefficientEvaluation evaluation)
    {
        var finding = CompressionFindingRules.DoubleCompression(evaluation);
        Assert.Equal(CompressionFindingNames.DoubleCompression, finding.Name);
        return Assert.Single(finding.Evidences);
    }

    [Fact]
    public void Detectada_ComPadraoForte_MediumAFavorDeManipulacaoComRessalvaDeReenvio()
    {
        var evidence = Evidence(new(Assessment(DoubleCompressionVerdict.Detected, positives: 10, primaryQuality: 70), null, 0, true));

        Assert.Equal(CompressionEvidenceNames.DoubleCompressionDetected, evidence.Name);
        Assert.Equal(EvidenceStrength.Medium, evidence.Strength);
        Assert.Equal(EvidenceDirection.SupportsManipulation, evidence.Direction);
        Assert.Contains("10 de 14", evidence.Description);
        Assert.Contains("qualidade 70", evidence.Description);
        Assert.Contains("redes sociais", evidence.Description);
    }

    [Theory]
    [InlineData(5, 14, 0)] // poucas frequências
    [InlineData(6, 14, 0)] // menos de 60% das usáveis
    [InlineData(10, 14, 2)] // decodificação com problemas
    public void Detectada_ComPadraoFracoOuParcial_Low(int positives, int usable, int problems)
    {
        var evidence = Evidence(new(Assessment(DoubleCompressionVerdict.Detected, positives, usable), null, problems, true));

        Assert.Equal(EvidenceStrength.Low, evidence.Strength);
        Assert.Equal(EvidenceDirection.SupportsManipulation, evidence.Direction);
    }

    [Fact]
    public void Detectada_ForaDaLuminancia_NaoRelataQualidadeDaPrimeiraCompressao()
    {
        var evidence = Evidence(new(Assessment(DoubleCompressionVerdict.Detected, 10, primaryQuality: 70), null, 0, false));

        Assert.DoesNotContain("qualidade 70", evidence.Description);
    }

    [Fact]
    public void Detectada_ComProblemasDeDecodificacao_ExplicaQueUsouOsBlocosLidos()
    {
        var evidence = Evidence(new(Assessment(DoubleCompressionVerdict.Detected, 10), null, 3, true));

        Assert.Contains("3 problema(s)", evidence.Description);
    }

    [Fact]
    public void NaoDetectada_NeutralSemAfirmarCompressaoSimples()
    {
        var evidence = Evidence(new(Assessment(DoubleCompressionVerdict.NotDetected, 1), null, 0, true));

        Assert.Equal(CompressionEvidenceNames.DoubleCompressionNotDetected, evidence.Name);
        Assert.Equal(EvidenceDirection.Neutral, evidence.Direction);
        Assert.Contains("não prova", evidence.Description);
    }

    [Fact]
    public void NaoAvaliavelPeloDetector_NeutralComOMotivo()
    {
        var evidence = Evidence(new(
            Assessment(DoubleCompressionVerdict.NotEvaluable, usable: 1, reason: "Só 1 frequência(s) têm coeficientes suficientes."),
            null, 0, true));

        Assert.Equal(CompressionEvidenceNames.DoubleCompressionNotEvaluable, evidence.Name);
        Assert.Equal(EvidenceDirection.Neutral, evidence.Direction);
        Assert.Contains("só 1 frequência", evidence.Description);
    }

    [Fact]
    public void CoeficientesIndisponiveis_NeutralComOMotivo()
    {
        var evidence = Evidence(CoefficientEvaluation.Unavailable("O JPEG é progressive; o decodificador lê só JPEGs sequenciais."));

        Assert.Equal(CompressionEvidenceNames.DoubleCompressionNotEvaluable, evidence.Name);
        Assert.Equal(EvidenceDirection.Neutral, evidence.Direction);
        Assert.Contains("o JPEG é progressive", evidence.Description);
    }

    [Fact]
    public void Evaluate_ComCoeficientes_AcrescentaOAchadoDepoisDosDoNivel1()
    {
        var result = CompressionFindingRules.Evaluate([], CoefficientEvaluation.Unavailable("Sem quadro."));

        Assert.Equal(CompressionFindingNames.DoubleCompression, Assert.Single(result.Findings).Name);
    }

    [Fact]
    public void Evaluate_SemCoeficientes_SoNivel1()
    {
        Assert.Empty(CompressionFindingRules.Evaluate([]).Findings);
    }
}
