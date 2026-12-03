using ImageAnalysis.Application.JpegStructure;
using ImageAnalysis.Domain.Enums;
using ImageAnalysis.Domain.ValueObjects;

namespace ImageAnalysis.Tests.Application.JpegStructure;

public class JpegStructureFindingRulesTests
{
    private static JpegFileStructure Parse(JpegBuilder builder) => JpegStructureParser.Parse(builder.Build());

    // Dados comprimidos com os restarts informados: um byte qualquer antes de cada RSTn e no fim.
    private static byte[] EntropyWithRestarts(params int[] restartNumbers) =>
    [
        .. restartNumbers.SelectMany(n => new byte[] { 0x12, 0xFF, (byte)(JpegMarkers.Rst0 + n) }),
        0x34
    ];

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
    public void Evaluate_JpegMinimo_SemAchados()
    {
        var result = JpegStructureFindingRules.Evaluate(Parse(JpegBuilder.Minimal().Eoi()));

        Assert.Same(AnalyzerResult.Empty, result);
    }

    [Fact]
    public void Evaluate_ArquivoSemSoi_ResultadoVazio()
    {
        var structure = JpegStructureParser.Parse([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        Assert.Same(AnalyzerResult.Empty, JpegStructureFindingRules.Evaluate(structure));
    }

    [Fact]
    public void Evaluate_VariosAchados_OrdemFixa()
    {
        // Sem DHT, sem EOI no lugar e com dados depois dele: estrutura, tabelas e dados finais.
        var builder = new JpegBuilder().Soi().Raw(0x00).Dqt().Sof0().Sos(0x12, 0x34).Eoi().Raw(0x01, 0x02);

        var result = JpegStructureFindingRules.Evaluate(Parse(builder));

        Assert.Equal(
            [JpegStructureFindingNames.MalformedStructure, JpegStructureFindingNames.MissingTables, JpegStructureFindingNames.TrailingData],
            result.Findings.Select(f => f.Name));
    }

    [Fact]
    public void Evaluate_NenhumaEvidenciaHigh()
    {
        // Arquivo com problemas de quase todas as regras.
        var builder = new JpegBuilder().Soi().Sof0().App(1, "Exif").App(0, "JFIF").Sof0()
            .SosWith([(0x02, 0, 0)], 0x12).Dqt().Dht().Eoi().Raw(0x55);

        var result = JpegStructureFindingRules.Evaluate(Parse(builder));

        Assert.NotEmpty(result.Findings);
        Assert.All(result.Findings.SelectMany(f => f.Evidences), e => Assert.NotEqual(EvidenceStrength.High, e.Strength));
    }

    // ---------- MalformedStructure ----------

    [Fact]
    public void MalformedStructure_SemEoi_EvidenciaNeutral()
    {
        var evidence = SingleEvidence(
            JpegStructureFindingRules.MalformedStructure(Parse(JpegBuilder.Minimal())),
            JpegStructureFindingNames.MalformedStructure,
            JpegStructureEvidenceNames.MissingEoi);

        Assert.Equal(EvidenceStrength.Low, evidence.Strength);
        Assert.Equal(EvidenceDirection.Neutral, evidence.Direction);
    }

    [Fact]
    public void MalformedStructure_SoiRepetido_EvidenciaMediumAFavorDeManipulacao()
    {
        var builder = new JpegBuilder().Soi().Dqt().Soi().Sof0().Dht().Sos(0x12).Eoi();

        var evidence = SingleEvidence(
            JpegStructureFindingRules.MalformedStructure(Parse(builder)),
            JpegStructureFindingNames.MalformedStructure,
            JpegStructureEvidenceNames.UnexpectedMarker);

        Assert.Equal(EvidenceStrength.Medium, evidence.Strength);
        Assert.Equal(EvidenceDirection.SupportsManipulation, evidence.Direction);
    }

    [Fact]
    public void MalformedStructure_ProblemasDoMesmoTipo_UmaEvidenciaComAsPosicoes()
    {
        var builder = new JpegBuilder().Soi();
        var first = builder.Position;
        builder.Raw(0x00).Dqt();
        var second = builder.Position;
        builder.Raw(0x00).Sof0().Dht().Sos(0x12).Eoi();

        var evidence = SingleEvidence(
            JpegStructureFindingRules.MalformedStructure(Parse(builder)),
            JpegStructureFindingNames.MalformedStructure,
            JpegStructureEvidenceNames.UnexpectedData);

        Assert.Contains($"posição {first}", evidence.Description);
        Assert.Contains($"posição {second}", evidence.Description);
    }

    [Fact]
    public void MalformedStructure_MuitasOcorrencias_CitaAsPrimeirasEContaAsDemais()
    {
        var builder = new JpegBuilder().Soi();
        for (var i = 0; i < JpegStructureFindingRules.MaxListedOccurrences + 3; i++)
            builder.Raw(0x00).Dqt();
        builder.Sof0().Dht().Sos(0x12).Eoi();

        var evidence = SingleEvidence(
            JpegStructureFindingRules.MalformedStructure(Parse(builder)),
            JpegStructureFindingNames.MalformedStructure,
            JpegStructureEvidenceNames.UnexpectedData);

        Assert.Contains("e mais 3 ocorrência(s)", evidence.Description);
    }

    [Fact]
    public void MalformedStructure_TiposDiferentes_UmaEvidenciaPorTipo()
    {
        var builder = new JpegBuilder().Soi().Raw(0x00).Dqt().Marker(JpegMarkers.Rst0).Sof0().Dht().Sos(0x12);

        var finding = JpegStructureFindingRules.MalformedStructure(Parse(builder));

        Assert.NotNull(finding);
        Assert.Equal(
            [JpegStructureEvidenceNames.MissingEoi, JpegStructureEvidenceNames.UnexpectedData, JpegStructureEvidenceNames.UnexpectedMarker],
            finding.Evidences.Select(e => e.Name));
    }

    [Fact]
    public void MalformedStructure_SemProblemas_RetornaNull()
    {
        Assert.Null(JpegStructureFindingRules.MalformedStructure(Parse(JpegBuilder.Minimal().Eoi())));
    }

    // ---------- InconsistentFrame ----------

    [Fact]
    public void InconsistentFrame_DoisSof_EvidenciaMedium()
    {
        var builder = new JpegBuilder().Soi().Dqt().Sof0().Sof0().Dht().Sos(0x12).Eoi();

        var evidence = SingleEvidence(
            JpegStructureFindingRules.InconsistentFrame(Parse(builder)),
            JpegStructureFindingNames.InconsistentFrame,
            JpegStructureEvidenceNames.MultipleFrames);

        Assert.Equal(EvidenceStrength.Medium, evidence.Strength);
        Assert.Equal(EvidenceDirection.SupportsManipulation, evidence.Direction);
    }

    [Fact]
    public void InconsistentFrame_VariosSofHierarquico_RetornaNull()
    {
        var builder = new JpegBuilder().Soi().Dqt()
            .Segment(JpegMarkers.Dhp, JpegBuilder.SofPayload(8, 16, 16, (1, 1, 1, 0)))
            .Sof(0xC5, 8, 16, 16, (1, 1, 1, 0)).Dht().Sos(0x12)
            .Sof(0xC5, 8, 16, 16, (1, 1, 1, 0)).Sos(0x34).Eoi();

        Assert.Null(JpegStructureFindingRules.InconsistentFrame(Parse(builder)));
    }

    [Fact]
    public void InconsistentFrame_ScanSemSofAntes_FrameMissing()
    {
        var builder = new JpegBuilder().Soi().Dqt().Dht().Sos(0x12).Eoi();

        SingleEvidence(
            JpegStructureFindingRules.InconsistentFrame(Parse(builder)),
            JpegStructureFindingNames.InconsistentFrame,
            JpegStructureEvidenceNames.FrameMissing);
    }

    [Fact]
    public void InconsistentFrame_ArquivoCompletoSemScan_ScanMissing()
    {
        var builder = new JpegBuilder().Soi().Dqt().Sof0().Dht().Eoi();

        SingleEvidence(
            JpegStructureFindingRules.InconsistentFrame(Parse(builder)),
            JpegStructureFindingNames.InconsistentFrame,
            JpegStructureEvidenceNames.ScanMissing);
    }

    [Fact]
    public void InconsistentFrame_ArquivoTruncadoAntesDoScan_RetornaNull()
    {
        var builder = new JpegBuilder().Soi().Dqt().Sof0();

        Assert.Null(JpegStructureFindingRules.InconsistentFrame(Parse(builder)));
    }

    [Fact]
    public void InconsistentFrame_ScanComComponenteForaDoQuadro_CitaOComponente()
    {
        var builder = new JpegBuilder().Soi().Dqt().Sof0().Dht().SosWith([(0x07, 0, 0)], 0x12).Eoi();

        var evidence = SingleEvidence(
            JpegStructureFindingRules.InconsistentFrame(Parse(builder)),
            JpegStructureFindingNames.InconsistentFrame,
            JpegStructureEvidenceNames.ScanComponentNotInFrame);

        Assert.Contains("componente(s) 7", evidence.Description);
    }

    [Fact]
    public void InconsistentFrame_JpegMinimo_RetornaNull()
    {
        Assert.Null(JpegStructureFindingRules.InconsistentFrame(Parse(JpegBuilder.Minimal().Eoi())));
    }

    // ---------- UnusualFrameType ----------

    [Theory]
    [InlineData(0xC9, JpegStructureEvidenceNames.ArithmeticCoding)]
    [InlineData(0xC3, JpegStructureEvidenceNames.LosslessProcess)]
    [InlineData(0xC5, JpegStructureEvidenceNames.HierarchicalFrame)]
    public void UnusualFrameType_ProcessoIncomum_EvidenciaNeutral(byte marker, string evidenceName)
    {
        var builder = new JpegBuilder().Soi().Dqt().Sof(marker, 8, 16, 16, (1, 1, 1, 0)).Dht().Sos(0x12).Eoi();

        var evidence = SingleEvidence(
            JpegStructureFindingRules.UnusualFrameType(Parse(builder)),
            JpegStructureFindingNames.UnusualFrameType,
            evidenceName);

        Assert.Equal(EvidenceStrength.Low, evidence.Strength);
        Assert.Equal(EvidenceDirection.Neutral, evidence.Direction);
    }

    [Theory]
    [InlineData(JpegMarkers.Sof0)]
    [InlineData(0xC1)]
    [InlineData(JpegMarkers.Sof2)]
    public void UnusualFrameType_BaselineEstendidoOuProgressivo_RetornaNull(byte marker)
    {
        var builder = new JpegBuilder().Soi().Dqt().Sof(marker, 8, 16, 16, (1, 1, 1, 0)).Dht().Sos(0x12).Eoi();

        Assert.Null(JpegStructureFindingRules.UnusualFrameType(Parse(builder)));
    }

    // ---------- MissingTables ----------

    [Fact]
    public void MissingTables_SemDqt_EvidenciaAFavorDeManipulacao()
    {
        var builder = new JpegBuilder().Soi().Sof0().Dht().Sos(0x12).Eoi();

        var evidence = SingleEvidence(
            JpegStructureFindingRules.MissingTables(Parse(builder)),
            JpegStructureFindingNames.MissingTables,
            JpegStructureEvidenceNames.QuantizationTablesMissing);

        Assert.Equal(EvidenceDirection.SupportsManipulation, evidence.Direction);
    }

    [Fact]
    public void MissingTables_SemDht_EvidenciaNeutral()
    {
        var builder = new JpegBuilder().Soi().Dqt().Sof0().Sos(0x12).Eoi();

        var evidence = SingleEvidence(
            JpegStructureFindingRules.MissingTables(Parse(builder)),
            JpegStructureFindingNames.MissingTables,
            JpegStructureEvidenceNames.HuffmanTablesMissing);

        Assert.Equal(EvidenceDirection.Neutral, evidence.Direction);
    }

    [Fact]
    public void MissingTables_AritmeticoSemDht_RetornaNull()
    {
        var builder = new JpegBuilder().Soi().Dqt().Sof(0xC9, 8, 16, 16, (1, 1, 1, 0)).Sos(0x12).Eoi();

        Assert.Null(JpegStructureFindingRules.MissingTables(Parse(builder)));
    }

    [Fact]
    public void MissingTables_LosslessSemDqt_RetornaNull()
    {
        var builder = new JpegBuilder().Soi().Sof(0xC3, 8, 16, 16, (1, 1, 1, 0)).Dht().Sos(0x12).Eoi();

        Assert.Null(JpegStructureFindingRules.MissingTables(Parse(builder)));
    }

    [Fact]
    public void MissingTables_SemScan_RetornaNull()
    {
        var builder = new JpegBuilder().Soi().Sof0().Eoi();

        Assert.Null(JpegStructureFindingRules.MissingTables(Parse(builder)));
    }

    // ---------- UnusualSegmentOrder ----------

    [Fact]
    public void UnusualSegmentOrder_DhtSoDepoisDoScan_TablesAfterScan()
    {
        var builder = new JpegBuilder().Soi().Dqt().Sof0().Sos(0x12).Dht().Sos(0x34).Eoi();

        var evidence = SingleEvidence(
            JpegStructureFindingRules.UnusualSegmentOrder(Parse(builder)),
            JpegStructureFindingNames.UnusualSegmentOrder,
            JpegStructureEvidenceNames.TablesAfterScan);

        Assert.Contains("DHT", evidence.Description);
        Assert.DoesNotContain("DQT", evidence.Description);
    }

    [Fact]
    public void UnusualSegmentOrder_ProgressivoComDhtEntreScans_RetornaNull()
    {
        var builder = new JpegBuilder().Soi().Dqt().Sof(JpegMarkers.Sof2, 8, 16, 16, (1, 1, 1, 0))
            .Dht().Sos(0x12).Dht().Sos(0x34).Eoi();

        Assert.Null(JpegStructureFindingRules.UnusualSegmentOrder(Parse(builder)));
    }

    [Fact]
    public void UnusualSegmentOrder_AppDepoisDoSof_AppAfterFrame()
    {
        var builder = new JpegBuilder().Soi().App(0, "JFIF").Dqt().Sof0().App(1, "Exif").Dht().Sos(0x12).Eoi();

        var evidence = SingleEvidence(
            JpegStructureFindingRules.UnusualSegmentOrder(Parse(builder)),
            JpegStructureFindingNames.UnusualSegmentOrder,
            JpegStructureEvidenceNames.AppAfterFrame);

        Assert.Contains("APP1 (Exif)", evidence.Description);
    }

    [Fact]
    public void UnusualSegmentOrder_JfifDepoisDoExif_JfifNotFirst()
    {
        var builder = new JpegBuilder().Soi().App(1, "Exif").App(0, "JFIF").Dqt().Sof0().Dht().Sos(0x12).Eoi();

        SingleEvidence(
            JpegStructureFindingRules.UnusualSegmentOrder(Parse(builder)),
            JpegStructureFindingNames.UnusualSegmentOrder,
            JpegStructureEvidenceNames.JfifNotFirst);
    }

    [Fact]
    public void UnusualSegmentOrder_JfifEExifNaOrdemHabitual_RetornaNull()
    {
        var builder = new JpegBuilder().Soi().App(0, "JFIF").App(1, "Exif").Dqt().Sof0().Dht().Sos(0x12).Eoi();

        Assert.Null(JpegStructureFindingRules.UnusualSegmentOrder(Parse(builder)));
    }

    // ---------- RestartMarkersMismatch ----------

    // SOF0 do builder: 16 × 16, um componente 1×1, ou seja, 2 × 2 = 4 MCUs.
    private static JpegBuilder WithRestarts(int interval, byte[] entropyData) =>
        new JpegBuilder().Soi().Dqt().Sof0().Dht().Dri(interval).Sos(entropyData);

    [Fact]
    public void RestartMarkersMismatch_ContagemCorreta_RetornaNull()
    {
        // Intervalo 1 com 4 MCUs: 3 restarts.
        var builder = WithRestarts(1, EntropyWithRestarts(0, 1, 2)).Eoi();

        Assert.Null(JpegStructureFindingRules.RestartMarkersMismatch(Parse(builder)));
    }

    [Fact]
    public void RestartMarkersMismatch_IntervaloQueNaoDivideOsMcus_ArredondaParaCima()
    {
        // Intervalo 3 com 4 MCUs: dois intervalos, 1 restart.
        var builder = WithRestarts(3, EntropyWithRestarts(0)).Eoi();

        Assert.Null(JpegStructureFindingRules.RestartMarkersMismatch(Parse(builder)));
    }

    [Fact]
    public void RestartMarkersMismatch_FaltaUmRestart_CitaEsperadoEEncontrado()
    {
        var builder = WithRestarts(1, EntropyWithRestarts(0, 1)).Eoi();

        var evidence = SingleEvidence(
            JpegStructureFindingRules.RestartMarkersMismatch(Parse(builder)),
            JpegStructureFindingNames.RestartMarkersMismatch,
            JpegStructureEvidenceNames.RestartCountMismatch);

        Assert.Contains("tem 2 e deveria ter 3", evidence.Description);
        Assert.Equal(EvidenceStrength.Low, evidence.Strength);
    }

    [Fact]
    public void RestartMarkersMismatch_ScanNaoIntercaladoDoProgressivo_UsaAGradeDoComponente()
    {
        // 32 × 16 em 4:2:0 (Y 2×2, Cb e Cr 1×1). Um scan só do Y tem 4 × 2 = 8 unidades de dados:
        // com intervalo 1, 7 restarts. Pelos MCUs do quadro (16 × 16, ou seja, 2 × 1) seriam 1.
        var builder = new JpegBuilder().Soi().Dqt()
            .Sof(JpegMarkers.Sof2, 8, 16, 32, (1, 2, 2, 0), (2, 1, 1, 0), (3, 1, 1, 0))
            .Dht().Dri(1).SosWith([(1, 0, 0)], EntropyWithRestarts(0, 1, 2, 3, 4, 5, 6)).Eoi();

        Assert.Null(JpegStructureFindingRules.RestartMarkersMismatch(Parse(builder)));
    }

    [Fact]
    public void RestartMarkersMismatch_SequenciaQuebrada_RestartSequenceBreak()
    {
        var builder = WithRestarts(1, EntropyWithRestarts(0, 2, 3)).Eoi();

        SingleEvidence(
            JpegStructureFindingRules.RestartMarkersMismatch(Parse(builder)),
            JpegStructureFindingNames.RestartMarkersMismatch,
            JpegStructureEvidenceNames.RestartSequenceBreak);
    }

    [Fact]
    public void RestartMarkersMismatch_RestartsSemDri_RestartMarkersWithoutInterval()
    {
        var builder = JpegBuilder.Minimal(EntropyWithRestarts(0)).Eoi();

        SingleEvidence(
            JpegStructureFindingRules.RestartMarkersMismatch(Parse(builder)),
            JpegStructureFindingNames.RestartMarkersMismatch,
            JpegStructureEvidenceNames.RestartMarkersWithoutInterval);
    }

    [Fact]
    public void RestartMarkersMismatch_UltimoScanDeArquivoSemEoi_NaoContaOsRestarts()
    {
        var builder = WithRestarts(1, EntropyWithRestarts(0));

        Assert.Null(JpegStructureFindingRules.RestartMarkersMismatch(Parse(builder)));
    }

    // ---------- EmbeddedJpegAfterEoi / TrailingData ----------

    [Fact]
    public void EmbeddedJpegAfterEoi_OutroJpegDepoisDoEoi_EvidenciaNeutral()
    {
        var embedded = JpegBuilder.Minimal().Eoi().Build();
        var main = JpegBuilder.Minimal().Eoi();
        var offset = main.Position;
        var structure = Parse(main.Raw(embedded));

        var evidence = SingleEvidence(
            JpegStructureFindingRules.EmbeddedJpegAfterEoi(structure),
            JpegStructureFindingNames.EmbeddedJpegAfterEoi,
            JpegStructureEvidenceNames.EmbeddedJpeg);

        Assert.Equal(EvidenceDirection.Neutral, evidence.Direction);
        Assert.Contains($"{embedded.Length} byte(s)", evidence.Description);
        Assert.Contains($"posição {offset}", evidence.Description);
        Assert.Null(JpegStructureFindingRules.TrailingData(structure));
    }

    [Fact]
    public void TrailingData_BytesDesconhecidosDepoisDoEoi_EvidenciaLow()
    {
        var structure = Parse(JpegBuilder.Minimal().Eoi().Raw(0x01, 0x02, 0x03));

        var evidence = SingleEvidence(
            JpegStructureFindingRules.TrailingData(structure),
            JpegStructureFindingNames.TrailingData,
            JpegStructureEvidenceNames.UnknownTrailingData);

        Assert.Equal(EvidenceStrength.Low, evidence.Strength);
        Assert.Equal(EvidenceDirection.SupportsManipulation, evidence.Direction);
        Assert.Contains("3 byte(s)", evidence.Description);
        Assert.Null(JpegStructureFindingRules.EmbeddedJpegAfterEoi(structure));
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0xFF)]
    public void TrailingData_SoEnchimento_EvidenciaNeutral(byte fill)
    {
        var structure = Parse(JpegBuilder.Minimal().Eoi().Raw(Enumerable.Repeat(fill, 300).ToArray()));

        var evidence = SingleEvidence(
            JpegStructureFindingRules.TrailingData(structure),
            JpegStructureFindingNames.TrailingData,
            JpegStructureEvidenceNames.TrailingPadding);

        Assert.Equal(EvidenceDirection.Neutral, evidence.Direction);
        Assert.Contains("300 byte(s)", evidence.Description);
    }

    [Fact]
    public void TrailingData_EnchimentoMisturado_ContinuaDesconhecido()
    {
        var structure = Parse(JpegBuilder.Minimal().Eoi().Raw(0x00, 0x00, 0xFF, 0xFF));

        SingleEvidence(
            JpegStructureFindingRules.TrailingData(structure),
            JpegStructureFindingNames.TrailingData,
            JpegStructureEvidenceNames.UnknownTrailingData);
    }

    [Fact]
    public void MalformedStructure_TamanhoInvalido_NaoAcusaFaltaDeEoi()
    {
        var builder = new JpegBuilder().Soi().Raw(0xFF, JpegMarkers.App0, 0x00, 0x01).Dqt().Sof0().Dht().Sos(0x12).Eoi();

        SingleEvidence(
            JpegStructureFindingRules.MalformedStructure(Parse(builder)),
            JpegStructureFindingNames.MalformedStructure,
            JpegStructureEvidenceNames.InvalidSegmentLength);
    }

    [Fact]
    public void TrailingData_SemDadosDepoisDoEoi_RetornaNull()
    {
        var structure = Parse(JpegBuilder.Minimal().Eoi());

        Assert.Null(JpegStructureFindingRules.TrailingData(structure));
        Assert.Null(JpegStructureFindingRules.EmbeddedJpegAfterEoi(structure));
    }
}
