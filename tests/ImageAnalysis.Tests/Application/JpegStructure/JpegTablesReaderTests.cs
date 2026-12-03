using ImageAnalysis.Application.JpegStructure;

namespace ImageAnalysis.Tests.Application.JpegStructure;

public class JpegTablesReaderTests
{
    // Tabela de luminância do Anexo K da T.81 (qualidade 50), na ordem zigue-zague.
    private static readonly int[] StandardLuminance =
    [
        16, 11, 12, 14, 12, 10, 16, 14, 13, 14, 18, 17, 16, 19, 24, 40,
        26, 24, 22, 22, 24, 49, 35, 37, 29, 40, 58, 51, 61, 60, 57, 51,
        56, 55, 64, 72, 92, 78, 64, 68, 87, 69, 55, 56, 80, 109, 81, 87,
        95, 98, 103, 104, 103, 62, 77, 113, 121, 112, 100, 120, 92, 101, 103, 99
    ];

    // Tabela DC de luminância do Anexo K (K.3).
    private static readonly int[] StandardDcCounts = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] StandardDcSymbols = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];

    private static int[] Ones() => Enumerable.Repeat(1, 64).ToArray();

    [Fact]
    public void ReadQuantizationTables_Tabela8Bits_LeOsValoresNaOrdemDoArquivo()
    {
        var payload = JpegBuilder.QuantizationTablePayload(0, 8, StandardLuminance);

        var result = JpegSegmentContentReader.ReadQuantizationTables(20, payload);

        Assert.Null(result.Problem);
        var table = Assert.Single(result.Value!);
        Assert.Equal(20, table.SegmentOffset);
        Assert.Equal(0, table.Id);
        Assert.Equal(8, table.Precision);
        Assert.Equal(StandardLuminance, table.Values);
    }

    [Fact]
    public void ReadQuantizationTables_Tabela16Bits_LeValoresDeDoisBytes()
    {
        var values = Enumerable.Range(1, 64).Select(i => i * 300).ToArray();

        var result = JpegSegmentContentReader.ReadQuantizationTables(0, JpegBuilder.QuantizationTablePayload(1, 16, values));

        Assert.Null(result.Problem);
        var table = Assert.Single(result.Value!);
        Assert.Equal(1, table.Id);
        Assert.Equal(16, table.Precision);
        Assert.Equal(values, table.Values);
    }

    [Fact]
    public void ReadQuantizationTables_VariasTabelasNoMesmoSegmento_LeTodas()
    {
        byte[] payload =
        [
            .. JpegBuilder.QuantizationTablePayload(0, 8, StandardLuminance),
            .. JpegBuilder.QuantizationTablePayload(1, 16, Ones())
        ];

        var result = JpegSegmentContentReader.ReadQuantizationTables(0, payload);

        Assert.Null(result.Problem);
        Assert.Equal([(0, 8), (1, 16)], result.Value!.Select(t => ((int)t.Id, t.Precision)));
    }

    [Fact]
    public void ReadQuantizationTables_SemConteudo_SemTabelas()
    {
        var result = JpegSegmentContentReader.ReadQuantizationTables(0, []);

        Assert.Null(result.Value);
        Assert.NotNull(result.Problem);
    }

    [Fact]
    public void ReadQuantizationTables_TabelaTruncada_MantemAsAnterioresERegistraProblema()
    {
        byte[] payload =
        [
            .. JpegBuilder.QuantizationTablePayload(0, 8, Ones()),
            .. JpegBuilder.QuantizationTablePayload(1, 8, Ones())[..30]
        ];

        var result = JpegSegmentContentReader.ReadQuantizationTables(0, payload);

        Assert.Equal(0, Assert.Single(result.Value!).Id);
        Assert.Contains("exige 65 bytes", result.Problem);
    }

    [Fact]
    public void ReadQuantizationTables_PrecisaoInvalida_ParaDeLer()
    {
        byte[] payload = [0x20, .. new byte[64]];

        var result = JpegSegmentContentReader.ReadQuantizationTables(0, payload);

        Assert.Null(result.Value);
        Assert.Contains("código de precisão 2", result.Problem);
    }

    [Fact]
    public void ReadQuantizationTables_IdForaDaFaixa_LeMasRegistraProblema()
    {
        var result = JpegSegmentContentReader.ReadQuantizationTables(0, JpegBuilder.QuantizationTablePayload(5, 8, Ones()));

        Assert.Equal(5, Assert.Single(result.Value!).Id);
        Assert.Contains("id 5", result.Problem);
    }

    [Fact]
    public void ReadQuantizationTables_ValorZero_LeMasRegistraProblema()
    {
        var values = Ones();
        values[10] = 0;

        var result = JpegSegmentContentReader.ReadQuantizationTables(0, JpegBuilder.QuantizationTablePayload(0, 8, values));

        Assert.NotNull(result.Value);
        Assert.Contains("posição 10", result.Problem);
    }

    [Fact]
    public void ReadQuantizationTables_VariosProblemas_RegistraSoOPrimeiro()
    {
        byte[] payload =
        [
            .. JpegBuilder.QuantizationTablePayload(4, 8, Ones()),
            .. JpegBuilder.QuantizationTablePayload(0, 8, new int[64])
        ];

        var result = JpegSegmentContentReader.ReadQuantizationTables(0, payload);

        Assert.Equal(2, result.Value!.Count);
        Assert.Contains("id 4", result.Problem);
    }

    [Fact]
    public void ReadHuffmanTables_TabelaPadrao_LeContagensESimbolos()
    {
        var payload = JpegBuilder.HuffmanTablePayload(0, 0, StandardDcCounts, StandardDcSymbols);

        var result = JpegSegmentContentReader.ReadHuffmanTables(30, payload);

        Assert.Null(result.Problem);
        var table = Assert.Single(result.Value!);
        Assert.Equal(30, table.SegmentOffset);
        Assert.Equal(JpegHuffmanTableClass.Dc, table.Class);
        Assert.Equal(0, table.Id);
        Assert.Equal(StandardDcCounts, table.CodeCounts);
        Assert.Equal(StandardDcSymbols, table.Symbols);
    }

    [Fact]
    public void ReadHuffmanTables_VariasTabelasNoMesmoSegmento_LeTodas()
    {
        byte[] payload =
        [
            .. JpegBuilder.HuffmanTablePayload(0, 0, StandardDcCounts, StandardDcSymbols),
            .. JpegBuilder.HuffmanTablePayload(1, 1, [0, 2, .. new int[14]], [0x01, 0x02])
        ];

        var result = JpegSegmentContentReader.ReadHuffmanTables(0, payload);

        Assert.Null(result.Problem);
        Assert.Equal([(JpegHuffmanTableClass.Dc, 0), (JpegHuffmanTableClass.Ac, 1)],
            result.Value!.Select(t => (t.Class, (int)t.Id)));
    }

    [Fact]
    public void ReadHuffmanTables_SemConteudo_SemTabelas()
    {
        var result = JpegSegmentContentReader.ReadHuffmanTables(0, []);

        Assert.Null(result.Value);
        Assert.NotNull(result.Problem);
    }

    [Fact]
    public void ReadHuffmanTables_CabecalhoIncompleto_RegistraProblema()
    {
        var result = JpegSegmentContentReader.ReadHuffmanTables(0, [0x00, 0x01, 0x02]);

        Assert.Null(result.Value);
        Assert.Contains("17 bytes", result.Problem);
    }

    [Fact]
    public void ReadHuffmanTables_SimbolosAlemDoConteudo_RegistraProblema()
    {
        var payload = JpegBuilder.HuffmanTablePayload(0, 0, StandardDcCounts, StandardDcSymbols[..5]);

        var result = JpegSegmentContentReader.ReadHuffmanTables(0, payload);

        Assert.Null(result.Value);
        Assert.Contains("12 símbolos", result.Problem);
    }

    [Fact]
    public void ReadHuffmanTables_MaisDe256Simbolos_ParaDeLer()
    {
        var counts = Enumerable.Repeat(17, 16).ToArray(); // 272 símbolos

        var result = JpegSegmentContentReader.ReadHuffmanTables(0, JpegBuilder.HuffmanTablePayload(0, 0, counts, new byte[272]));

        Assert.Null(result.Value);
        Assert.Contains("272 símbolos", result.Problem);
    }

    [Fact]
    public void ReadHuffmanTables_ClasseInvalida_PulaATabelaEContinua()
    {
        byte[] payload =
        [
            .. JpegBuilder.HuffmanTablePayload(2, 0, [1, .. new int[15]], [0x00]),
            .. JpegBuilder.HuffmanTablePayload(1, 0, [1, .. new int[15]], [0x00])
        ];

        var result = JpegSegmentContentReader.ReadHuffmanTables(0, payload);

        Assert.Equal(JpegHuffmanTableClass.Ac, Assert.Single(result.Value!).Class);
        Assert.Contains("classe 2", result.Problem);
    }

    [Fact]
    public void ReadHuffmanTables_IdForaDaFaixa_LeMasRegistraProblema()
    {
        var result = JpegSegmentContentReader.ReadHuffmanTables(0, JpegBuilder.HuffmanTablePayload(0, 4, StandardDcCounts, StandardDcSymbols));

        Assert.Equal(4, Assert.Single(result.Value!).Id);
        Assert.Contains("DC 4", result.Problem);
    }

    [Theory]
    [InlineData(new[] { 2 })]          // 2 códigos de 1 bit: o segundo seria "1", só de bits 1
    [InlineData(new[] { 1, 3 })]       // depois de "0", restam 2 códigos de 2 bits, não 3
    [InlineData(new[] { 0, 0, 8 })]    // 8 códigos de 3 bits ocupam todo o espaço
    public void ReadHuffmanTables_CodigosQueNaoCabem_RegistraProblema(int[] prefix)
    {
        int[] counts = [.. prefix, .. new int[16 - prefix.Length]];

        var result = JpegSegmentContentReader.ReadHuffmanTables(0, JpegBuilder.HuffmanTablePayload(0, 0, counts, new byte[prefix.Sum()]));

        Assert.NotNull(result.Value);
        Assert.Contains("mais códigos", result.Problem);
    }

    [Fact]
    public void ReadHuffmanTables_SemSimbolos_SemProblema()
    {
        var result = JpegSegmentContentReader.ReadHuffmanTables(0, JpegBuilder.HuffmanTablePayload(0, 0, new int[16], []));

        Assert.Null(result.Problem);
        Assert.Empty(Assert.Single(result.Value!).Symbols);
    }

    [Fact]
    public void Parse_RegistraAsTabelasNaOrdemDoArquivo()
    {
        var builder = new JpegBuilder().Soi();
        var dqtOffset = builder.Position;
        builder.Segment(JpegMarkers.Dqt, [
            .. JpegBuilder.QuantizationTablePayload(0, 8, StandardLuminance),
            .. JpegBuilder.QuantizationTablePayload(1, 8, Ones())
        ]).Sof0();
        var dhtOffset = builder.Position;
        builder.Segment(JpegMarkers.Dht, JpegBuilder.HuffmanTablePayload(0, 0, StandardDcCounts, StandardDcSymbols));
        var data = builder.Sos(0x11).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Empty(structure.Issues);
        Assert.Equal([0, 1], structure.QuantizationTables.Select(t => (int)t.Id));
        Assert.All(structure.QuantizationTables, t => Assert.Equal(dqtOffset, t.SegmentOffset));
        Assert.Equal(StandardLuminance, structure.QuantizationTables[0].Values);
        Assert.Equal(dhtOffset, Assert.Single(structure.HuffmanTables).SegmentOffset);
    }

    [Fact]
    public void Parse_TabelaRedefinida_MantemAsDuasDefinicoes()
    {
        var data = new JpegBuilder().Soi().Dqt().Sof0().Dht().Sos(0x11)
            .Segment(JpegMarkers.Dqt, JpegBuilder.QuantizationTablePayload(0, 8, StandardLuminance))
            .Dht().Sos(0x22).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(2, structure.QuantizationTables.Count);
        Assert.Equal(2, structure.HuffmanTables.Count);
        Assert.All(structure.QuantizationTables, t => Assert.Equal(0, t.Id));
    }

    [Fact]
    public void Parse_DqtMalformado_RegistraProblemaEContinua()
    {
        var builder = new JpegBuilder().Soi();
        var dqtOffset = builder.Position;
        var data = builder.Segment(JpegMarkers.Dqt, 0x00, 0x01, 0x02).Sof0().Dht().Sos(0x11).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Empty(structure.QuantizationTables);
        var issue = Assert.Single(structure.Issues);
        Assert.Equal(JpegStructureIssueType.InvalidSegmentContent, issue.Type);
        Assert.Equal(dqtOffset, issue.Offset);
        Assert.True(structure.HasEoi);
    }

    [Fact]
    public void Parse_DhtMalformado_RegistraProblemaEContinua()
    {
        var data = new JpegBuilder().Soi().Dqt().Sof0()
            .Segment(JpegMarkers.Dht, JpegBuilder.HuffmanTablePayload(0, 0, [2, .. new int[15]], [0x00, 0x01]))
            .Sos(0x11).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Single(structure.HuffmanTables);
        Assert.Equal(JpegStructureIssueType.InvalidSegmentContent, Assert.Single(structure.Issues).Type);
        Assert.True(structure.HasEoi);
    }

    [Theory]
    [InlineData("camera.jpg")]
    [InlineData("edited.jpg")]
    [InlineData("no-metadata.jpg")]
    public void Parse_FixturesReais_LeAsTabelasDoQuadroEmTonsDeCinza(string fixture)
    {
        var data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Metadata", fixture));

        var structure = JpegStructureParser.Parse(data);

        var quantization = Assert.Single(structure.QuantizationTables);
        Assert.Equal((0, 8), ((int)quantization.Id, quantization.Precision));
        Assert.All(quantization.Values, v => Assert.InRange(v, 1, 255));
        Assert.Equal([(JpegHuffmanTableClass.Dc, 0), (JpegHuffmanTableClass.Ac, 0)],
            structure.HuffmanTables.Select(t => (t.Class, (int)t.Id)));
    }
}
