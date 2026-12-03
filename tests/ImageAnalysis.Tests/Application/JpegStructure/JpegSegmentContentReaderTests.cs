using ImageAnalysis.Application.JpegStructure;

namespace ImageAnalysis.Tests.Application.JpegStructure;

public class JpegSegmentContentReaderTests
{
    [Fact]
    public void ReadFrameHeader_LeTodosOsCampos()
    {
        var payload = JpegBuilder.SofPayload(8, 3000, 4000, (1, 2, 2, 0), (2, 1, 1, 1), (3, 1, 1, 1));

        var result = JpegSegmentContentReader.ReadFrameHeader(JpegMarkers.Sof0, 42, payload);

        Assert.Null(result.Problem);
        var frame = result.Value!;
        Assert.Equal(42, frame.SegmentOffset);
        Assert.Equal(JpegMarkers.Sof0, frame.Marker);
        Assert.Equal(8, frame.Precision);
        Assert.Equal(3000, frame.Height);
        Assert.Equal(4000, frame.Width);
        Assert.Equal([new(1, 2, 2, 0), new(2, 1, 1, 1), new JpegFrameComponent(3, 1, 1, 1)], frame.Components);
    }

    [Theory]
    [InlineData(0xC1, 12)]
    [InlineData(0xC2, 12)]
    [InlineData(0xC3, 2)]
    [InlineData(0xC3, 16)]
    public void ReadFrameHeader_PrecisaoPermitidaNoProcesso_SemProblema(byte marker, int precision)
    {
        var payload = JpegBuilder.SofPayload(precision, 16, 16, (1, 1, 1, 0));

        Assert.Null(JpegSegmentContentReader.ReadFrameHeader(marker, 0, payload).Problem);
    }

    [Theory]
    [InlineData(0xC0, 12)]
    [InlineData(0xC1, 16)]
    [InlineData(0xC2, 7)]
    [InlineData(0xC3, 1)]
    public void ReadFrameHeader_PrecisaoForaDoProcesso_LeMasRegistraProblema(byte marker, int precision)
    {
        var payload = JpegBuilder.SofPayload(precision, 16, 16, (1, 1, 1, 0));

        var result = JpegSegmentContentReader.ReadFrameHeader(marker, 0, payload);

        Assert.NotNull(result.Value);
        Assert.Contains($"{precision} bits", result.Problem);
    }

    [Fact]
    public void ReadFrameHeader_MenosQueOCabecalho_SemQuadro()
    {
        var result = JpegSegmentContentReader.ReadFrameHeader(JpegMarkers.Sof0, 0, [0x08, 0x00, 0x10]);

        Assert.Null(result.Value);
        Assert.NotNull(result.Problem);
    }

    [Fact]
    public void ReadFrameHeader_ComponentesAlemDoConteudo_SemQuadro()
    {
        // Declara 3 componentes, mas só traz 1.
        byte[] payload = [0x08, 0x00, 0x10, 0x00, 0x10, 0x03, 0x01, 0x11, 0x00];

        var result = JpegSegmentContentReader.ReadFrameHeader(JpegMarkers.Sof0, 0, payload);

        Assert.Null(result.Value);
        Assert.Contains("3 componente(s)", result.Problem);
    }

    [Fact]
    public void ReadFrameHeader_BytesSobrando_LeMasRegistraProblema()
    {
        byte[] payload = [.. JpegBuilder.SofPayload(8, 16, 16, (1, 1, 1, 0)), 0x00, 0x00];

        var result = JpegSegmentContentReader.ReadFrameHeader(JpegMarkers.Sof0, 0, payload);

        Assert.NotNull(result.Value);
        Assert.Contains("2 byte(s)", result.Problem);
    }

    public static TheoryData<(byte, int, int, byte)[], int, string> FrameProblems => new()
    {
        { [(1, 1, 1, 0)], 0, "largura zero" },
        { [], 16, "não declara componentes" },
        { [(1, 1, 1, 0), (1, 1, 1, 0)], 16, "mais de uma vez" },
        { [(1, 0, 1, 0)], 16, "amostragem 0×1" },
        { [(1, 5, 1, 0)], 16, "amostragem 5×1" },
        { [(1, 1, 1, 4)], 16, "tabela de quantização 4" },
    };

    [Theory]
    [MemberData(nameof(FrameProblems))]
    public void ReadFrameHeader_ValoresForaDaNorma_RegistraProblema((byte, int, int, byte)[] components, int width, string expected)
    {
        var payload = JpegBuilder.SofPayload(8, 16, width, components);

        var result = JpegSegmentContentReader.ReadFrameHeader(JpegMarkers.Sof0, 0, payload);

        Assert.NotNull(result.Value);
        Assert.Contains(expected, result.Problem);
    }

    [Fact]
    public void ReadFrameHeader_AlturaZero_EhPermitida()
    {
        var payload = JpegBuilder.SofPayload(8, 0, 16, (1, 1, 1, 0));

        var result = JpegSegmentContentReader.ReadFrameHeader(JpegMarkers.Sof0, 0, payload);

        Assert.Null(result.Problem);
        Assert.Equal(0, result.Value!.Height);
    }

    [Fact]
    public void ReadScanHeader_LeComponentesEParametros()
    {
        // Scan AC progressivo de um componente: coeficientes 1–5, Ah = 0, Al = 2.
        byte[] payload = [0x01, 0x02, 0x10, 0x01, 0x05, 0x02];

        var result = JpegSegmentContentReader.ReadScanHeader(payload);

        Assert.Null(result.Problem);
        var header = result.Value!;
        Assert.Equal([new JpegScanComponent(2, 1, 0)], header.Components);
        Assert.Equal(1, header.SpectralStart);
        Assert.Equal(5, header.SpectralEnd);
        Assert.Equal(0, header.ApproximationHigh);
        Assert.Equal(2, header.ApproximationLow);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0x02, 0x01, 0x00, 0x00, 0x3F, 0x00 })]             // 2 componentes, só 1
    [InlineData(new byte[] { 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00, 0x00 })]       // byte sobrando
    public void ReadScanHeader_TamanhoIncompativel_SemCabecalho(byte[] payload)
    {
        var result = JpegSegmentContentReader.ReadScanHeader(payload);

        Assert.Null(result.Value);
        Assert.NotNull(result.Problem);
    }

    [Theory]
    [InlineData(new byte[] { 0x00, 0x00, 0x3F, 0x00 }, "0 componente(s)")]
    [InlineData(new byte[] { 0x02, 0x01, 0x00, 0x01, 0x11, 0x00, 0x3F, 0x00 }, "mais de uma vez")]
    [InlineData(new byte[] { 0x01, 0x01, 0x40, 0x00, 0x3F, 0x00 }, "tabelas 4/0")]
    public void ReadScanHeader_ValoresForaDaNorma_LeMasRegistraProblema(byte[] payload, string expected)
    {
        var result = JpegSegmentContentReader.ReadScanHeader(payload);

        Assert.NotNull(result.Value);
        Assert.Contains(expected, result.Problem);
    }

    [Theory]
    [InlineData(new byte[] { 0x00, 0x00 }, 0)]
    [InlineData(new byte[] { 0x00, 0xFA }, 250)]
    [InlineData(new byte[] { 0xFF, 0xFF }, 65535)]
    public void ReadRestartInterval_LeOIntervalo(byte[] payload, int expected)
    {
        var result = JpegSegmentContentReader.ReadRestartInterval(payload);

        Assert.Null(result.Problem);
        Assert.Equal(expected, result.Value!.Mcus);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0x01 })]
    [InlineData(new byte[] { 0x00, 0x01, 0x02 })]
    public void ReadRestartInterval_TamanhoDiferenteDeDois_SemIntervalo(byte[] payload)
    {
        var result = JpegSegmentContentReader.ReadRestartInterval(payload);

        Assert.Null(result.Value);
        Assert.NotNull(result.Problem);
    }
}
