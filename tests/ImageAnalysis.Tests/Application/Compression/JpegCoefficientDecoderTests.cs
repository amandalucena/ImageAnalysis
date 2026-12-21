using ImageAnalysis.Application.Compression;
using ImageAnalysis.Application.Jpeg;

namespace ImageAnalysis.Tests.Application.Compression;

public class JpegCoefficientDecoderTests
{
    // Coeficientes pseudoaleatórios determinísticos por bloco: maioria zero, como num JPEG real,
    // com valores negativos, sequências longas de zeros (ZRL) e DC variando entre blocos.
    private static short[] RandomBlock(int seed, int component, int row, int column, int maxAc = 300)
    {
        var random = new Random(HashCode.Combine(seed, component, row, column));
        var block = new short[64];
        block[0] = (short)random.Next(-1000, 1001);

        for (var k = 1; k < 64; k++)
        {
            var roll = random.Next(100);
            if (roll < (k < 10 ? 50 : 85))
                continue;

            block[TestJpegEncoder.ZigzagToNatural[k]] = (short)(random.Next(1, maxAc + 1) * (random.Next(2) == 0 ? -1 : 1));
        }

        return block;
    }

    private static (JpegCoefficientDecodeResult Result, JpegCoefficientGrid[] Grids, JpegStructure Structure) Decode(byte[] data)
    {
        var structure = JpegStructureParser.Parse(data);
        var layout = JpegCoefficientDecoder.Layout(structure);
        var grids = layout.Components.Select(c => new JpegCoefficientGrid(c)).ToArray();
        var result = JpegCoefficientDecoder.Decode(data, structure, new AllGrids(grids));
        return (result, grids, structure);
    }

    private static void AssertRoundTrip(TestJpegEncoder encoder)
    {
        var (result, grids, _) = Decode(encoder.Encode());

        Assert.Empty(result.Problems);
        Assert.Equal(JpegCoefficientDecodeStatus.Complete, result.Status);
        Assert.Equal(encoder.Components.Length, grids.Length);

        for (var c = 0; c < grids.Length; c++)
        {
            Assert.Equal(encoder.BlocksPerLine(c), grids[c].Component.BlocksPerLine);
            Assert.Equal(encoder.BlocksPerColumn(c), grids[c].Component.BlocksPerColumn);
            Assert.Equal(grids[c].Component.BlockCount, grids[c].DecodedBlockCount);

            for (var row = 0; row < grids[c].Component.BlocksPerColumn; row++)
                for (var column = 0; column < grids[c].Component.BlocksPerLine; column++)
                    Assert.Equal(encoder.Blocks(c, row, column), grids[c].Block(row, column).ToArray());
        }

        Assert.Equal(grids.Sum(g => g.Component.BlockCount), result.DecodedBlocks);
    }

    // ---------- Ida e volta com o codificador de teste ----------

    [Fact]
    public void Decode_TonsDeCinza_DevolveOsCoeficientesGravados()
    {
        AssertRoundTrip(new TestJpegEncoder { Width = 32, Height = 24, Blocks = (c, r, col) => RandomBlock(1, c, r, col) });
    }

    [Theory]
    [InlineData(2, 2, 33, 17)] // 4:2:0 com dimensões que não fecham o MCU
    [InlineData(2, 1, 40, 16)] // 4:2:2
    [InlineData(1, 1, 24, 24)] // 4:4:4
    [InlineData(1, 2, 16, 30)] // 4:4:0
    public void Decode_YCbCrIntercalado_DevolveOsCoeficientesDosTresComponentes(int h, int v, int width, int height)
    {
        AssertRoundTrip(new TestJpegEncoder
        {
            Width = width,
            Height = height,
            Components = [new(1, h, v), new(2, 1, 1, 1, 1, 1), new(3, 1, 1, 1, 1, 1)],
            Blocks = (c, r, col) => RandomBlock(2, c, r, col)
        });
    }

    [Fact]
    public void Decode_ScansNaoIntercalados_UmScanPorComponente()
    {
        AssertRoundTrip(new TestJpegEncoder
        {
            Width = 33,
            Height = 17,
            Interleaved = false,
            Components = [new(1, 2, 2), new(2, 1, 1, 1, 1, 1), new(3, 1, 1, 1, 1, 1)],
            Blocks = (c, r, col) => RandomBlock(3, c, r, col)
        });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(100)]
    public void Decode_ComRestarts_DevolveOsCoeficientesEReiniciaAPredicaoDoDc(int interval)
    {
        AssertRoundTrip(new TestJpegEncoder
        {
            Width = 48,
            Height = 32,
            RestartInterval = interval,
            Components = [new(1, 2, 2), new(2, 1, 1, 1, 1, 1), new(3, 1, 1, 1, 1, 1)],
            Blocks = (c, r, col) => RandomBlock(4, c, r, col)
        });
    }

    [Fact]
    public void Decode_ScansNaoIntercaladosComRestarts_ContaOsBlocosComoMcus()
    {
        AssertRoundTrip(new TestJpegEncoder
        {
            Width = 40,
            Height = 24,
            Interleaved = false,
            RestartInterval = 4,
            Components = [new(1, 2, 2), new(2, 1, 1, 1, 1, 1), new(3, 1, 1, 1, 1, 1)],
            Blocks = (c, r, col) => RandomBlock(5, c, r, col)
        });
    }

    [Fact]
    public void Decode_SemDht_UsaAsTabelasDoAnexoK()
    {
        AssertRoundTrip(new TestJpegEncoder
        {
            IncludeHuffmanTables = false,
            Components = [new(1, 2, 1), new(2, 1, 1, 1, 1, 1), new(3, 1, 1, 1, 1, 1)],
            Blocks = (c, r, col) => RandomBlock(6, c, r, col)
        });
    }

    [Fact]
    public void Decode_ValoresExtremosDasCategorias_DevolveIgual()
    {
        // DC com diferenças de até 11 bits e AC de 10 bits (máximos das tabelas do Anexo K), com
        // blocos só de zeros, zeros no meio (ZRL) e o último coeficiente preenchido.
        short[][] samples =
        [
            [1023, .. new short[63]],
            [-1023, .. new short[62], 1023],
            [0, .. new short[63]],
            [1000, -1023, .. new short[40], 512, .. new short[20], -1],
        ];

        AssertRoundTrip(new TestJpegEncoder
        {
            Width = 32,
            Height = 8,
            Blocks = (_, _, col) => samples[col % samples.Length]
        });
    }

    [Fact]
    public void Decode_Sof1Com12Bits_DevolveOsCoeficientes()
    {
        AssertRoundTrip(new TestJpegEncoder
        {
            FrameMarker = JpegMarker.Sof1,
            Precision = 12,
            Blocks = (c, r, col) => RandomBlock(7, c, r, col)
        });
    }

    [Fact]
    public void Decode_VisitorRecebeBlocosEmOrdemSemOsDeEnchimento()
    {
        // 4:2:0 com 24 × 8: o MCU de 16 × 16 deixa blocos de enchimento à direita e embaixo.
        var encoder = new TestJpegEncoder
        {
            Width = 24,
            Height = 8,
            Components = [new(1, 2, 2), new(2, 1, 1, 1, 1, 1), new(3, 1, 1, 1, 1, 1)],
            Blocks = (c, r, col) => RandomBlock(8, c, r, col)
        };
        var data = encoder.Encode();
        var visits = new RecordingVisitor();

        JpegCoefficientDecoder.Decode(data, JpegStructureParser.Parse(data), visits);

        // Luminância: 3 × 1 blocos; croma: 2 × 1 cada.
        Assert.Equal(
            [(0, 0, 0), (0, 0, 1), (1, 0, 0), (2, 0, 0), (0, 0, 2), (1, 0, 1), (2, 0, 1)],
            visits.Blocks);
    }

    // ---------- Fixtures reais ----------

    [Theory]
    [InlineData("camera.jpg")]
    [InlineData("edited.jpg")]
    [InlineData("no-metadata.jpg")]
    public void Decode_JpegReal_DecodificaTodosOsBlocosSemProblemas(string fileName)
    {
        var data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Metadata", fileName));

        var (result, grids, _) = Decode(data);

        Assert.Equal(JpegCoefficientDecodeStatus.Complete, result.Status);
        Assert.Empty(result.Problems);
        Assert.All(grids, g => Assert.Equal(g.Component.BlockCount, g.DecodedBlockCount));
    }

    // ---------- Dados corrompidos ----------

    [Fact]
    public void Decode_DadosTruncados_ParcialComOsBlocosAntesDoCorte()
    {
        var full = new TestJpegEncoder { Width = 64, Height = 64, Blocks = (c, r, col) => RandomBlock(9, c, r, col) }.Encode();
        var truncated = full[..(full.Length * 2 / 3)];

        var (result, grids, _) = Decode(truncated);

        Assert.Equal(JpegCoefficientDecodeStatus.Partial, result.Status);
        Assert.Contains(result.Problems, p => p.Description.Contains("acabaram"));
        Assert.InRange(grids[0].DecodedBlockCount, 1, grids[0].Component.BlockCount - 1);
        Assert.True(grids[0].IsDecoded(0, 0));
        Assert.False(grids[0].IsDecoded(7, 7));
    }

    [Fact]
    public void Decode_RestartForaDaSequencia_ParcialNoPontoDaQuebra()
    {
        var data = new TestJpegEncoder
        {
            Width = 32,
            Height = 8,
            RestartInterval = 1,
            Blocks = (c, r, col) => RandomBlock(10, c, r, col)
        }.Encode();

        // Troca o RST1 por RST5.
        var index = Enumerable.Range(0, data.Length - 1).First(i => data[i] == 0xFF && data[i + 1] == 0xD1);
        data[index + 1] = 0xD5;

        var (result, grids, _) = Decode(data);

        Assert.Equal(JpegCoefficientDecodeStatus.Partial, result.Status);
        Assert.Contains(result.Problems, p => p.Description.Contains("RST1"));
        Assert.Equal(2, grids[0].DecodedBlockCount);
    }

    [Fact]
    public void Decode_CodigoHuffmanInvalido_Parcial()
    {
        // Dezesseis bits 1 não formam código na tabela DC de luminância do Anexo K.
        var data = new JpegBytesWithScan(entropy: [0xFF, 0x00, 0xFF, 0x00]).Build();

        var (result, _, _) = Decode(data);

        Assert.Equal(JpegCoefficientDecodeStatus.Partial, result.Status);
        Assert.Contains(result.Problems, p => p.Description.Contains("Código Huffman inválido"));
        Assert.Equal(0, result.DecodedBlocks);
    }

    [Fact]
    public void Decode_ScanComTabelaHuffmanNaoDefinida_IgnoraOScan()
    {
        var encoder = new TestJpegEncoder
        {
            Components = [new(1, 1, 1, DcTable: 2, AcTable: 2)],
            Blocks = (c, r, col) => RandomBlock(11, c, r, col)
        };

        // O codificador grava com as tabelas do Anexo K, mas o scan pede as de id 2, não definidas.
        var (result, _, _) = Decode(EncodeWithTableIds(encoder));

        Assert.Equal(JpegCoefficientDecodeStatus.Partial, result.Status);
        Assert.Contains(result.Problems, p => p.Description.Contains("não definidas"));
        Assert.Equal(0, result.DecodedBlocks);
    }

    [Fact]
    public void Decode_BytesAleatoriosNosDadosComprimidos_NuncaLancaExcecao()
    {
        var original = new TestJpegEncoder
        {
            Width = 40,
            Height = 24,
            RestartInterval = 2,
            Components = [new(1, 2, 2), new(2, 1, 1, 1, 1, 1), new(3, 1, 1, 1, 1, 1)],
            Blocks = (c, r, col) => RandomBlock(12, c, r, col)
        }.Encode();

        var random = new Random(42);
        for (var i = 0; i < 2_000; i++)
        {
            var data = (byte[])original.Clone();
            var changes = random.Next(1, 8);
            for (var j = 0; j < changes; j++)
                data[random.Next(data.Length)] = (byte)random.Next(256);

            var structure = JpegStructureParser.Parse(data);
            var layout = JpegCoefficientDecoder.Layout(structure);
            var result = JpegCoefficientDecoder.Decode(data, structure, new CountingVisitor());

            Assert.True(result.DecodedBlocks <= layout.Components.Sum(c => c.BlockCount));
            Assert.True(result.Problems.Count <= JpegCoefficientDecoder.MaxProblems);
        }
    }

    // ---------- Não suportados ----------

    [Theory]
    [InlineData(JpegMarker.Sof2, "progressive")]
    [InlineData(JpegMarker.Sof3, "lossless")]
    [InlineData(JpegMarker.Sof9, "aritmética")]
    [InlineData(JpegMarker.Sof5, "hierárquico")]
    public void Layout_TipoDeQuadroNaoSequencial_NaoSuportadoComMotivo(JpegMarker marker, string reason)
    {
        var data = new TestJpegEncoder { FrameMarker = marker, Blocks = (c, r, col) => new short[64] }.Encode();

        var (result, grids, _) = Decode(data);

        Assert.Equal(JpegCoefficientDecodeStatus.Unsupported, result.Status);
        Assert.Contains(reason, result.UnsupportedReason);
        Assert.Empty(grids);
        Assert.Equal(0, result.DecodedBlocks);
    }

    [Fact]
    public void Layout_ImagemAcimaDoLimiteDeBlocos_NaoSuportadaSemAlocar()
    {
        // 65535 × 65535 pixels: 67 milhões de blocos só na luminância.
        var structure = new JpegStructure([],
            [new JpegFrameHeader(JpegMarker.Sof0, 8, 65535, 65535, [new JpegFrameComponent(1, 1, 1, 0)])],
            [], 100, 0, []);

        var layout = JpegCoefficientDecoder.Layout(structure);

        Assert.False(layout.IsSupported);
        Assert.Contains("acima do limite", layout.UnsupportedReason);
    }

    [Fact]
    public void Layout_AlturaZero_NaoSuportada()
    {
        var structure = new JpegStructure([],
            [new JpegFrameHeader(JpegMarker.Sof0, 8, 0, 16, [new JpegFrameComponent(1, 1, 1, 0)])],
            [], 100, 0, []);

        Assert.Contains("DNL", JpegCoefficientDecoder.Layout(structure).UnsupportedReason);
    }

    [Fact]
    public void Layout_SemQuadro_NaoSuportado()
    {
        Assert.False(JpegCoefficientDecoder.Layout(new JpegStructure([], [], [], null, 0, [])).IsSupported);
    }

    [Fact]
    public void Layout_FatorDeAmostragemZero_NaoSuportado()
    {
        var structure = new JpegStructure([],
            [new JpegFrameHeader(JpegMarker.Sof0, 8, 16, 16, [new JpegFrameComponent(1, 0, 1, 0)])],
            [], 100, 0, []);

        Assert.False(JpegCoefficientDecoder.Layout(structure).IsSupported);
    }

    [Fact]
    public void Grid_BlocoForaDaGrade_LancaExcecao()
    {
        var grid = new JpegCoefficientGrid(new JpegCoefficientComponent(0, 1, 1, 1, 0, 2, 2));

        Assert.Throws<ArgumentOutOfRangeException>(() => grid.IsDecoded(2, 0));
    }

    // Troca os ids de tabela do SOS para 2, mantendo os dados gravados com as tabelas 0.
    private static byte[] EncodeWithTableIds(TestJpegEncoder encoder)
    {
        var data = new TestJpegEncoder { Width = encoder.Width, Height = encoder.Height, Blocks = encoder.Blocks }.Encode();
        var sos = Enumerable.Range(0, data.Length - 1).First(i => data[i] == 0xFF && data[i + 1] == 0xDA);
        data[sos + 6] = 0x22;
        return data;
    }

    // JPEG de um bloco com os dados comprimidos informados.
    private sealed class JpegBytesWithScan(byte[] entropy)
    {
        public byte[] Build()
        {
            var valid = new TestJpegEncoder { Width = 8, Height = 8, Blocks = (_, _, _) => new short[64] }.Encode();
            var sos = Enumerable.Range(0, valid.Length - 1).First(i => valid[i] == 0xFF && valid[i + 1] == 0xDA);
            var headerEnd = sos + 2 + ((valid[sos + 2] << 8) | valid[sos + 3]);
            return [.. valid[..headerEnd], .. entropy, 0xFF, 0xD9];
        }
    }

    private sealed class AllGrids(JpegCoefficientGrid[] grids) : IJpegBlockVisitor
    {
        public void Visit(int componentIndex, int blockRow, int blockColumn, ReadOnlySpan<short> coefficients) =>
            grids[componentIndex].Visit(componentIndex, blockRow, blockColumn, coefficients);
    }

    private sealed class RecordingVisitor : IJpegBlockVisitor
    {
        public List<(int, int, int)> Blocks { get; } = [];

        public void Visit(int componentIndex, int blockRow, int blockColumn, ReadOnlySpan<short> coefficients) =>
            Blocks.Add((componentIndex, blockRow, blockColumn));
    }

    private sealed class CountingVisitor : IJpegBlockVisitor
    {
        public void Visit(int componentIndex, int blockRow, int blockColumn, ReadOnlySpan<short> coefficients)
        {
        }
    }
}
