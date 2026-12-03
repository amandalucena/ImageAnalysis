using ImageAnalysis.Application.JpegStructure;

namespace ImageAnalysis.Tests.Application.JpegStructure;

public class JpegFrameHeaderTests
{
    private static readonly JpegFrameComponent[] Ycc420 = [new(1, 2, 2, 0), new(2, 1, 1, 1), new(3, 1, 1, 1)];

    private static JpegFrameHeader Frame(byte marker, int height, int width, params JpegFrameComponent[] components) =>
        new(0, marker, 8, height, width, components);

    [Theory]
    [InlineData(0xC0, JpegCodingProcess.Baseline, JpegEntropyCoding.Huffman, false)]
    [InlineData(0xC1, JpegCodingProcess.ExtendedSequential, JpegEntropyCoding.Huffman, false)]
    [InlineData(0xC2, JpegCodingProcess.Progressive, JpegEntropyCoding.Huffman, false)]
    [InlineData(0xC3, JpegCodingProcess.Lossless, JpegEntropyCoding.Huffman, false)]
    [InlineData(0xC5, JpegCodingProcess.ExtendedSequential, JpegEntropyCoding.Huffman, true)]
    [InlineData(0xC6, JpegCodingProcess.Progressive, JpegEntropyCoding.Huffman, true)]
    [InlineData(0xC7, JpegCodingProcess.Lossless, JpegEntropyCoding.Huffman, true)]
    [InlineData(0xC9, JpegCodingProcess.ExtendedSequential, JpegEntropyCoding.Arithmetic, false)]
    [InlineData(0xCA, JpegCodingProcess.Progressive, JpegEntropyCoding.Arithmetic, false)]
    [InlineData(0xCB, JpegCodingProcess.Lossless, JpegEntropyCoding.Arithmetic, false)]
    [InlineData(0xCD, JpegCodingProcess.ExtendedSequential, JpegEntropyCoding.Arithmetic, true)]
    [InlineData(0xCE, JpegCodingProcess.Progressive, JpegEntropyCoding.Arithmetic, true)]
    [InlineData(0xCF, JpegCodingProcess.Lossless, JpegEntropyCoding.Arithmetic, true)]
    public void Marcador_DefineProcessoCodificacaoEDiferencial(byte marker, JpegCodingProcess process, JpegEntropyCoding coding, bool differential)
    {
        var frame = Frame(marker, 16, 16, new JpegFrameComponent(1, 1, 1, 0));

        Assert.Equal(process, frame.Process);
        Assert.Equal(coding, frame.Coding);
        Assert.Equal(differential, frame.IsDifferential);
    }

    [Theory]
    [InlineData(0xC4)]
    [InlineData(0xC8)]
    [InlineData(0xCC)]
    [InlineData(0xDB)]
    public void MarcadorQueNaoEhSof_Lanca(byte marker)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Frame(marker, 16, 16));
    }

    [Fact]
    public void Ycc420_McuDe16x16_ContaComoNoExemploDe4000x3000()
    {
        var frame = Frame(JpegMarkers.Sof0, 3000, 4000, Ycc420);

        Assert.Equal(16, frame.McuWidth);
        Assert.Equal(16, frame.McuHeight);
        Assert.Equal(250, frame.McusPerLine);
        Assert.Equal(188, frame.McuRows);
        Assert.Equal(47_000, frame.McuCount);
        Assert.Equal(JpegChromaSubsampling.S420, frame.ChromaSubsampling);
    }

    [Fact]
    public void UmComponente_McuEhUmBlocoQualquerQueSejaOFator()
    {
        // Fator 2×2 declarado, mas sem intercalação o MCU é um bloco 8×8 (T.81, A.2.2).
        var frame = Frame(JpegMarkers.Sof0, 48, 64, new JpegFrameComponent(1, 2, 2, 0));

        Assert.Equal(8, frame.McuWidth);
        Assert.Equal(8, frame.McuHeight);
        Assert.Equal(48, frame.McuCount);
        Assert.Equal(JpegChromaSubsampling.NotApplicable, frame.ChromaSubsampling);
    }

    [Fact]
    public void DimensaoQueNaoFechaOMcu_ArredondaParaCima()
    {
        var frame = Frame(JpegMarkers.Sof0, 17, 33, Ycc420);

        Assert.Equal(3, frame.McusPerLine);
        Assert.Equal(2, frame.McuRows);
    }

    [Fact]
    public void Lossless_UnidadeDeDadosEhUmaAmostra()
    {
        var frame = new JpegFrameHeader(0, 0xC3, 12, 10, 20, [new(1, 1, 1, 0), new(2, 1, 1, 0), new(3, 1, 1, 0)]);

        Assert.Equal(1, frame.DataUnitSize);
        Assert.Equal(200, frame.McuCount);
    }

    [Fact]
    public void AlturaZero_ContagensVerticaisNulas()
    {
        // Altura definida depois, num DNL.
        var frame = Frame(JpegMarkers.Sof0, 0, 64, Ycc420);

        Assert.Equal(4, frame.McusPerLine);
        Assert.Null(frame.McuRows);
        Assert.Null(frame.McuCount);
        Assert.Null(frame.GetComponentDataUnitGrid(Ycc420[1]).Rows);
    }

    [Fact]
    public void GradeDoComponente_CromaTemMetadeDosBlocosEm420()
    {
        var frame = Frame(JpegMarkers.Sof2, 3000, 4000, Ycc420);

        Assert.Equal((500, (int?)375), frame.GetComponentDataUnitGrid(Ycc420[0]));
        Assert.Equal((250, (int?)188), frame.GetComponentDataUnitGrid(Ycc420[1]));
    }

    [Fact]
    public void GradeDoComponente_ArredondaADimensaoDoComponenteAntesDosBlocos()
    {
        // Croma de 4:2:0 numa imagem 17×17: componente de 9×9 amostras, ou seja, 2×2 blocos.
        var frame = Frame(JpegMarkers.Sof0, 17, 17, Ycc420);

        Assert.Equal((2, (int?)2), frame.GetComponentDataUnitGrid(Ycc420[1]));
        Assert.Equal((3, (int?)3), frame.GetComponentDataUnitGrid(Ycc420[0]));
    }

    [Theory]
    [InlineData(1, 1, 1, 1, 1, 1, JpegChromaSubsampling.S444)]
    [InlineData(2, 1, 1, 1, 1, 1, JpegChromaSubsampling.S422)]
    [InlineData(2, 2, 1, 1, 1, 1, JpegChromaSubsampling.S420)]
    [InlineData(1, 2, 1, 1, 1, 1, JpegChromaSubsampling.S440)]
    [InlineData(4, 1, 1, 1, 1, 1, JpegChromaSubsampling.S411)]
    [InlineData(2, 2, 2, 2, 2, 2, JpegChromaSubsampling.S444)] // fatores proporcionais
    [InlineData(2, 2, 1, 1, 2, 1, JpegChromaSubsampling.Other)] // Cb e Cr diferentes
    [InlineData(3, 1, 2, 1, 2, 1, JpegChromaSubsampling.Other)] // razão não inteira
    [InlineData(4, 2, 1, 1, 1, 1, JpegChromaSubsampling.Other)]
    public void Subsampling_ComparaLuminanciaComCroma(int yh, int yv, int cbh, int cbv, int crh, int crv, JpegChromaSubsampling expected)
    {
        var frame = Frame(JpegMarkers.Sof0, 16, 16, new(1, yh, yv, 0), new(2, cbh, cbv, 1), new(3, crh, crv, 1));

        Assert.Equal(expected, frame.ChromaSubsampling);
    }

    [Fact]
    public void QuatroComponentes_SubsamplingNaoSeAplica()
    {
        var frame = Frame(JpegMarkers.Sof0, 16, 16, new(1, 1, 1, 0), new(2, 1, 1, 0), new(3, 1, 1, 0), new(4, 1, 1, 0));

        Assert.Equal(JpegChromaSubsampling.NotApplicable, frame.ChromaSubsampling);
    }

    [Fact]
    public void FatorInvalido_GeometriaTrataComoUmSemDividirPorZero()
    {
        var frame = Frame(JpegMarkers.Sof0, 16, 16, new(1, 0, 0, 0), new(2, 0, 0, 0));

        Assert.Equal(8, frame.McuWidth);
        Assert.Equal(4, frame.McuCount);
    }
}
