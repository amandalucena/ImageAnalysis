using ImageAnalysis.Application.JpegStructure;

namespace ImageAnalysis.Tests.Application.JpegStructure;

public class JpegStructureParserTests
{
    [Fact]
    public void Parse_JpegMinimo_LeSegmentosEmOrdemSemProblemas()
    {
        var data = JpegBuilder.Minimal().Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(["SOI", "DQT", "SOF0", "DHT", "SOS", "EOI"], structure.Segments.Select(s => s.Name));
        Assert.Empty(structure.Issues);
        Assert.True(structure.HasSoi);
        Assert.True(structure.HasEoi);
        Assert.Equal(0, structure.TrailingDataLength);
        Assert.Null(structure.TrailingDataOffset);
        Assert.Equal(data.Length, structure.FileLength);
    }

    [Fact]
    public void Parse_RegistraOffsetETamanhoDeCadaSegmento()
    {
        var builder = new JpegBuilder().Soi();
        var dqtOffset = builder.Position;
        builder.Dqt();
        var eoiOffset = builder.Position;
        var data = builder.Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        var dqt = structure.Segments[1];
        Assert.Equal(dqtOffset, dqt.Offset);
        Assert.Equal(67, dqt.Length); // 2 do campo de tamanho + 1 de id/precisão + 64 coeficientes
        Assert.Equal(dqtOffset + 4, dqt.PayloadOffset);
        Assert.Equal(65, dqt.PayloadLength);
        Assert.Equal(eoiOffset, structure.EoiOffset);
        Assert.Equal(0, structure.Segments[0].Length);
    }

    [Theory]
    [InlineData("JFIF", 0)]
    [InlineData("Exif", 1)]
    [InlineData("http://ns.adobe.com/xap/1.0/", 1)]
    [InlineData("ICC_PROFILE", 2)]
    [InlineData("MPF", 2)]
    [InlineData("Photoshop 3.0", 13)]
    [InlineData("Adobe", 14)]
    public void Parse_App_LeOIdentificador(string identifier, int n)
    {
        var data = new JpegBuilder().Soi().App(n, identifier, 0x01, 0x02).Eoi().Build();

        var app = JpegStructureParser.Parse(data).Segments[1];

        Assert.Equal($"APP{n}", app.Name);
        Assert.Equal(identifier, app.AppIdentifier);
    }

    [Fact]
    public void Parse_AppSemTextoLegivel_IdentificadorNulo()
    {
        var data = new JpegBuilder().Soi()
            .Segment(JpegMarkers.App0 + 1, 0x01, 0x02, 0x00, 0x03) // byte não imprimível antes do nulo
            .Segment(JpegMarkers.App0 + 2, 0x41, 0x42, 0x43)       // sem nulo
            .Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Null(structure.Segments[1].AppIdentifier);
        Assert.Null(structure.Segments[2].AppIdentifier);
        Assert.Empty(structure.Issues);
    }

    [Fact]
    public void Parse_SegmentoQueNaoEApp_NaoTemIdentificador()
    {
        var data = new JpegBuilder().Soi().Segment(JpegMarkers.Com, [.. "texto"u8, 0x00]).Eoi().Build();

        var com = JpegStructureParser.Parse(data).Segments[1];

        Assert.Equal("COM", com.Name);
        Assert.Null(com.AppIdentifier);
    }

    [Fact]
    public void Parse_Scan_MedeOsDadosComprimidosAteOProximoMarcador()
    {
        var data = JpegBuilder.Minimal(0x11, 0x22, 0x33, 0x44).Eoi().Build();

        var sos = JpegStructureParser.Parse(data).Segments.Single(s => s.Name == "SOS");

        Assert.Equal(4, sos.EntropyDataLength);
    }

    [Fact]
    public void Parse_ScanComFF00ERestartEEnchimento_NaoConfundeComMarcadores()
    {
        // FF 00 = byte FF escapado; FF D0 e FF D7 = restart; FF FF = enchimento antes do EOI.
        byte[] entropy = [0x11, 0xFF, 0x00, 0x22, 0xFF, 0xD0, 0x33, 0xFF, 0xD7, 0x44, 0xFF];
        var data = JpegBuilder.Minimal(entropy).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(["SOI", "DQT", "SOF0", "DHT", "SOS", "EOI"], structure.Segments.Select(s => s.Name));
        Assert.Equal(entropy.Length, structure.Segments.Single(s => s.Name == "SOS").EntropyDataLength);
        Assert.Empty(structure.Issues);
        Assert.True(structure.HasEoi);
    }

    [Fact]
    public void Parse_VariosScans_LeTodosComAsTabelasEntreEles()
    {
        // Progressivo: SOF2 e vários SOS, com DHT entre os scans.
        var data = new JpegBuilder().Soi().Dqt()
            .Segment(JpegMarkers.Sof2, 0x08, 0x00, 0x10, 0x00, 0x10, 0x01, 0x01, 0x11, 0x00)
            .Dht().Sos(0x01, 0x02)
            .Dht().Sos(0x03)
            .Dht().Sos(0x04, 0x05, 0x06)
            .Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(["SOI", "DQT", "SOF2", "DHT", "SOS", "DHT", "SOS", "DHT", "SOS", "EOI"], structure.Segments.Select(s => s.Name));
        Assert.Equal([2, 1, 3], structure.Segments.Where(s => s.Name == "SOS").Select(s => s.EntropyDataLength!.Value));
        Assert.Empty(structure.Issues);
    }

    [Fact]
    public void Parse_EnchimentoEntreSegmentos_EhAceito()
    {
        var data = new JpegBuilder().Soi().Raw(0xFF, 0xFF, 0xFF).Dqt().Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(["SOI", "DQT", "EOI"], structure.Segments.Select(s => s.Name));
        Assert.Empty(structure.Issues);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0xFF })]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47 })] // PNG
    [InlineData(new byte[] { 0xFF, 0xD9 })]
    public void Parse_SemSoi_RegistraMissingSoiSemLerMaisNada(byte[] data)
    {
        var structure = JpegStructureParser.Parse(data);

        Assert.False(structure.HasSoi);
        Assert.Empty(structure.Segments);
        Assert.Equal(JpegStructureIssueType.MissingSoi, Assert.Single(structure.Issues).Type);
    }

    [Fact]
    public void Parse_SemEoi_RegistraMissingEoi()
    {
        var data = JpegBuilder.Minimal().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.False(structure.HasEoi);
        Assert.Equal(JpegStructureIssueType.MissingEoi, Assert.Single(structure.Issues).Type);
        Assert.Equal(0, structure.TrailingDataLength);
    }

    [Fact]
    public void Parse_SegmentoMaiorQueOArquivo_RegistraTruncadoEPara()
    {
        var full = new JpegBuilder().Soi().Dqt().Eoi().Build();
        var truncated = full[..30]; // corta no meio do DQT

        var structure = JpegStructureParser.Parse(truncated);

        Assert.Equal(["SOI"], structure.Segments.Select(s => s.Name));
        Assert.Equal(
            [JpegStructureIssueType.TruncatedSegment, JpegStructureIssueType.MissingEoi],
            structure.Issues.Select(i => i.Type));
        Assert.Equal(2, structure.Issues[0].Offset);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF })]             // termina no meio do marcador
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xDB })]       // termina antes do tamanho
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xDB, 0x00 })] // tamanho pela metade
    public void Parse_ArquivoCortadoNoCabecalhoDoSegmento_RegistraTruncado(byte[] data)
    {
        var structure = JpegStructureParser.Parse(data);

        Assert.Contains(structure.Issues, i => i.Type == JpegStructureIssueType.TruncatedSegment);
        Assert.Contains(structure.Issues, i => i.Type == JpegStructureIssueType.MissingEoi);
    }

    [Fact]
    public void Parse_ScanSemFim_ConsomeAteOFimERegistraMissingEoi()
    {
        var data = JpegBuilder.Minimal(0x11, 0x22, 0xFF, 0x00, 0x33).Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(5, structure.Segments.Single(s => s.Name == "SOS").EntropyDataLength);
        Assert.Equal(JpegStructureIssueType.MissingEoi, Assert.Single(structure.Issues).Type);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Parse_TamanhoMenorQueDois_RegistraInvalidoEPara(int length)
    {
        var data = new JpegBuilder().Soi().Raw(0xFF, JpegMarkers.Dqt, 0x00, (byte)length).Dqt().Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        // O EOI existe, mas a leitura parou antes dele: não há como afirmar que ele falta.
        Assert.Equal(["SOI"], structure.Segments.Select(s => s.Name));
        Assert.Equal(JpegStructureIssueType.InvalidSegmentLength, Assert.Single(structure.Issues).Type);
    }

    [Fact]
    public void Parse_BytesSoltosEntreSegmentos_RegistraEContinuaNoProximoMarcador()
    {
        var builder = new JpegBuilder().Soi().Dqt();
        var garbageOffset = builder.Position;
        var data = builder.Raw(0x01, 0x02, 0x03).Sof0().Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(["SOI", "DQT", "SOF0", "EOI"], structure.Segments.Select(s => s.Name));
        var issue = Assert.Single(structure.Issues);
        Assert.Equal(JpegStructureIssueType.UnexpectedData, issue.Type);
        Assert.Equal(garbageOffset, issue.Offset);
        Assert.Contains("3 byte(s)", issue.Description);
    }

    [Fact]
    public void Parse_SoiRepetido_RegistraMarcadorInesperado()
    {
        var data = new JpegBuilder().Soi().Dqt().Soi().Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(["SOI", "DQT", "SOI", "EOI"], structure.Segments.Select(s => s.Name));
        Assert.Equal(JpegStructureIssueType.UnexpectedMarker, Assert.Single(structure.Issues).Type);
    }

    [Fact]
    public void Parse_RestartForaDoScan_RegistraMarcadorInesperado()
    {
        var data = new JpegBuilder().Soi().Marker(JpegMarkers.Rst0).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(["SOI", "RST0", "EOI"], structure.Segments.Select(s => s.Name));
        Assert.Equal(JpegStructureIssueType.UnexpectedMarker, Assert.Single(structure.Issues).Type);
    }

    [Fact]
    public void Parse_FF00ForaDoScan_RegistraMarcadorInesperado()
    {
        var data = new JpegBuilder().Soi().Raw(0xFF, 0x00).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(["SOI", "EOI"], structure.Segments.Select(s => s.Name));
        Assert.Equal(JpegStructureIssueType.UnexpectedMarker, Assert.Single(structure.Issues).Type);
    }

    [Fact]
    public void Parse_DadosDepoisDoEoi_MedeOTrailingSemLerComoSegmentos()
    {
        var builder = JpegBuilder.Minimal().Eoi();
        var trailingOffset = builder.Position;
        var data = builder.Raw(0xFF, 0xDB, 0x00, 0x04, 0x00, 0x00, 0x53, 0x45, 0x46).Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal("EOI", structure.Segments[^1].Name);
        Assert.Equal(9, structure.TrailingDataLength);
        Assert.Equal(trailingOffset, structure.TrailingDataOffset);
        Assert.False(structure.TrailingDataStartsWithJpeg);
        Assert.False(structure.TrailingDataIsPadding);
        Assert.Empty(structure.Issues);
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0xFF)]
    public void Parse_EnchimentoDepoisDoEoi_IndicaPadding(byte fill)
    {
        var data = JpegBuilder.Minimal().Eoi().Raw(Enumerable.Repeat(fill, 300).ToArray()).Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(300, structure.TrailingDataLength);
        Assert.True(structure.TrailingDataIsPadding);
    }

    [Fact]
    public void Parse_SemDadosDepoisDoEoi_NaoIndicaPadding()
    {
        Assert.False(JpegStructureParser.Parse(JpegBuilder.Minimal().Eoi().Build()).TrailingDataIsPadding);
    }

    [Fact]
    public void Parse_JpegDepoisDoEoi_IndicaJpegEmbutido()
    {
        var embedded = JpegBuilder.Minimal().Eoi().Build();
        var data = JpegBuilder.Minimal().Eoi().Raw(embedded).Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(embedded.Length, structure.TrailingDataLength);
        Assert.True(structure.TrailingDataStartsWithJpeg);
        Assert.Single(structure.Segments, s => s.Name == "SOI");
    }

    [Theory]
    [InlineData(0xC0, "SOF0")]
    [InlineData(0xC2, "SOF2")]
    [InlineData(0xCF, "SOF15")]
    [InlineData(0xC4, "DHT")]
    [InlineData(0xC8, "JPG")]
    [InlineData(0xCC, "DAC")]
    [InlineData(0xD3, "RST3")]
    [InlineData(0xDD, "DRI")]
    [InlineData(0xE0, "APP0")]
    [InlineData(0xEF, "APP15")]
    [InlineData(0xF5, "JPG5")]
    [InlineData(0xFE, "COM")]
    [InlineData(0x01, "TEM")]
    [InlineData(0x42, "RES")]
    public void Name_TraduzOCodigoPelaNorma(byte marker, string expected)
    {
        Assert.Equal(expected, JpegMarkers.Name(marker));
    }

    [Fact]
    public void Parse_MarcadorReservado_LeComoSegmentoComTamanho()
    {
        var data = new JpegBuilder().Soi().Segment(0x42, 0x01, 0x02).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(["SOI", "RES", "EOI"], structure.Segments.Select(s => s.Name));
        Assert.Empty(structure.Issues);
    }

    [Fact]
    public void Parse_MuitosSegmentos_ParaNoLimite()
    {
        var builder = new JpegBuilder().Soi();
        for (var i = 0; i < JpegStructureParser.MaxSegments + 10; i++)
            builder.Segment(JpegMarkers.Com, 0x41);
        var data = builder.Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(JpegStructureParser.MaxSegments, structure.Segments.Count);
        Assert.Contains(structure.Issues, i => i.Type == JpegStructureIssueType.LimitExceeded);
        Assert.DoesNotContain(structure.Issues, i => i.Type == JpegStructureIssueType.MissingEoi);
        Assert.False(structure.HasEoi);
    }

    [Fact]
    public void Parse_MuitosProblemas_ParaNoLimite()
    {
        var builder = new JpegBuilder().Soi();
        for (var i = 0; i < JpegStructureParser.MaxIssues + 10; i++)
            builder.Raw(0xFF, 0x00); // cada FF 00 fora de scan é um problema
        var data = builder.Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(JpegStructureIssueType.LimitExceeded, structure.Issues[JpegStructureParser.MaxIssues].Type);
        Assert.True(structure.Issues.Count <= JpegStructureParser.MaxIssues + 2);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Parse_EntradaAleatoria_NuncaLancaExcecao(int seed)
    {
        var random = new Random(seed);
        for (var i = 0; i < 2_000; i++)
        {
            var data = new byte[random.Next(0, 512)];
            random.NextBytes(data);
            if (data.Length >= 2 && random.Next(2) == 0)
            {
                data[0] = 0xFF;
                data[1] = JpegMarkers.Soi;
            }

            var structure = JpegStructureParser.Parse(data);

            Assert.All(structure.Segments, s => Assert.InRange(s.Offset, 0, data.Length - 1));
        }
    }

    [Theory]
    [InlineData("camera.jpg", new[] { "SOI", "APP0", "APP1", "DQT", "SOF0", "DHT", "DHT", "SOS", "EOI" })]
    [InlineData("edited.jpg", new[] { "SOI", "APP0", "APP1", "APP1", "DQT", "SOF0", "DHT", "DHT", "SOS", "EOI" })]
    [InlineData("no-metadata.jpg", new[] { "SOI", "APP0", "DQT", "SOF0", "DHT", "DHT", "SOS", "EOI" })]
    public void Parse_FixturesReais_LeOLayoutCompletoSemProblemas(string fixture, string[] expected)
    {
        var data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Metadata", fixture));

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(expected, structure.Segments.Select(s => s.Name));
        Assert.Empty(structure.Issues);
        Assert.Equal(0, structure.TrailingDataLength);
    }

    [Fact]
    public void Parse_FixtureEditada_IdentificaExifEXmp()
    {
        var data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Metadata", "edited.jpg"));

        var identifiers = JpegStructureParser.Parse(data).Segments
            .Where(s => s.AppIdentifier is not null)
            .Select(s => s.AppIdentifier);

        Assert.Equal(["JFIF", "Exif", "http://ns.adobe.com/xap/1.0/"], identifiers);
    }

    [Fact]
    public void Parse_Sof_RegistraOQuadroLido()
    {
        var builder = new JpegBuilder().Soi().Dqt();
        var sofOffset = builder.Position;
        var data = builder.Sof(JpegMarkers.Sof2, 8, 3000, 4000, (1, 2, 2, 0), (2, 1, 1, 1), (3, 1, 1, 1))
            .Dht().Sos(0x11).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        var frame = Assert.Single(structure.Frames);
        Assert.Same(frame, structure.Frame);
        Assert.Equal(sofOffset, frame.SegmentOffset);
        Assert.Equal(JpegCodingProcess.Progressive, frame.Process);
        Assert.Equal(JpegChromaSubsampling.S420, frame.ChromaSubsampling);
        Assert.Empty(structure.Issues);
    }

    [Fact]
    public void Parse_SemSof_SemQuadro()
    {
        var structure = JpegStructureParser.Parse(new JpegBuilder().Soi().Dqt().Eoi().Build());

        Assert.Empty(structure.Frames);
        Assert.Null(structure.Frame);
    }

    [Fact]
    public void Parse_SofMalformado_RegistraProblemaEContinua()
    {
        var builder = new JpegBuilder().Soi();
        var sofOffset = builder.Position;
        var data = builder.Segment(JpegMarkers.Sof0, 0x08, 0x00).Dht().Sos(0x11).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Empty(structure.Frames);
        var issue = Assert.Single(structure.Issues);
        Assert.Equal(JpegStructureIssueType.InvalidSegmentContent, issue.Type);
        Assert.Equal(sofOffset, issue.Offset);
        Assert.Equal(["SOI", "SOF0", "DHT", "SOS", "EOI"], structure.Segments.Select(s => s.Name));
    }

    [Fact]
    public void Parse_SofComValorForaDaNorma_RegistraQuadroEProblema()
    {
        var data = new JpegBuilder().Soi().Sof(JpegMarkers.Sof0, 12, 16, 16, (1, 1, 1, 0)).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal(12, Assert.Single(structure.Frames).Precision);
        Assert.Equal(JpegStructureIssueType.InvalidSegmentContent, Assert.Single(structure.Issues).Type);
    }

    [Fact]
    public void Parse_DoisSof_RegistraOsDois()
    {
        var data = new JpegBuilder().Soi().Sof0().Sof(JpegMarkers.Sof2, 8, 32, 32, (1, 1, 1, 0)).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Equal([JpegMarkers.Sof0, JpegMarkers.Sof2], structure.Frames.Select(f => f.Marker));
        Assert.Equal(JpegMarkers.Sof0, structure.Frame!.Marker);
    }

    [Fact]
    public void Parse_Scan_RegistraCabecalhoEDadosSemDri()
    {
        var data = JpegBuilder.Minimal(0x11, 0x22, 0x33).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        var scan = Assert.Single(structure.Scans);
        Assert.Equal(structure.Segments.Single(s => s.Name == "SOS").Offset, scan.SegmentOffset);
        Assert.Equal([new JpegScanComponent(1, 0, 0)], scan.Header!.Components);
        Assert.Equal(0, scan.RestartInterval);
        Assert.Equal(3, scan.EntropyDataLength);
        Assert.Equal(0, scan.RestartMarkerCount);
        Assert.Null(scan.RestartSequenceBreakOffset);
    }

    [Fact]
    public void Parse_ScanComRestartsEmSequencia_ContaSemQuebra()
    {
        // 10 restarts: RST0…RST7 e de novo RST0, RST1.
        var entropy = Enumerable.Range(0, 10)
            .SelectMany(i => new byte[] { 0x11, 0xFF, (byte)(JpegMarkers.Rst0 + i % 8) })
            .Append((byte)0x22).ToArray();
        var data = new JpegBuilder().Soi().Dqt().Sof0().Dht().Dri(4).Sos(entropy).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        var scan = Assert.Single(structure.Scans);
        Assert.Equal(4, scan.RestartInterval);
        Assert.Equal(10, scan.RestartMarkerCount);
        Assert.Null(scan.RestartSequenceBreakOffset);
        Assert.Empty(structure.Issues);
    }

    [Fact]
    public void Parse_RestartPulado_RegistraAPrimeiraQuebra()
    {
        var builder = new JpegBuilder().Soi().Dqt().Sof0().Dht().Dri(1)
            .Sos(0x11, 0xFF, JpegMarkers.Rst0, 0x22);
        var breakOffset = builder.Position;
        // RST1 ausente; depois do RST2 a sequência segue normal (RST3) e não marca outra quebra.
        var data = builder.Raw(0xFF, JpegMarkers.Rst0 + 2, 0x33, 0xFF, JpegMarkers.Rst0 + 3, 0x44).Eoi().Build();

        var scan = Assert.Single(JpegStructureParser.Parse(data).Scans);

        Assert.Equal(3, scan.RestartMarkerCount);
        Assert.Equal(breakOffset, scan.RestartSequenceBreakOffset);
    }

    [Fact]
    public void Parse_ScanQueNaoComecaEmRst0_RegistraQuebra()
    {
        var builder = new JpegBuilder().Soi().Dqt().Sof0().Dht().Dri(1).Sos(0x11);
        var breakOffset = builder.Position;
        var data = builder.Raw(0xFF, JpegMarkers.Rst0 + 1, 0x22).Eoi().Build();

        Assert.Equal(breakOffset, Assert.Single(JpegStructureParser.Parse(data).Scans).RestartSequenceBreakOffset);
    }

    [Fact]
    public void Parse_VariosScans_ASequenciaRecomecaEmCadaUm()
    {
        var data = new JpegBuilder().Soi().Dqt().Sof(JpegMarkers.Sof2, 8, 16, 16, (1, 1, 1, 0)).Dht().Dri(1)
            .Sos(0x11, 0xFF, JpegMarkers.Rst0, 0x22, 0xFF, JpegMarkers.Rst0 + 1, 0x33)
            .Sos(0x44, 0xFF, JpegMarkers.Rst0, 0x55)
            .Eoi().Build();

        var scans = JpegStructureParser.Parse(data).Scans;

        Assert.Equal([2, 1], scans.Select(s => s.RestartMarkerCount));
        Assert.All(scans, s => Assert.Null(s.RestartSequenceBreakOffset));
    }

    [Fact]
    public void Parse_DriEntreScans_CadaScanUsaOIntervaloEmVigor()
    {
        var data = new JpegBuilder().Soi().Dqt().Sof(JpegMarkers.Sof2, 8, 16, 16, (1, 1, 1, 0)).Dht()
            .Sos(0x11)
            .Dri(8).Sos(0x22)
            .Dri(0).Sos(0x33)
            .Eoi().Build();

        var scans = JpegStructureParser.Parse(data).Scans;

        Assert.Equal([0, 8, 0], scans.Select(s => s.RestartInterval));
    }

    [Fact]
    public void Parse_DriMalformado_IntervaloDesconhecidoNosScansSeguintes()
    {
        var builder = new JpegBuilder().Soi().Dqt().Sof0().Dht();
        var driOffset = builder.Position;
        var data = builder.Segment(JpegMarkers.Dri, 0x00).Sos(0x11).Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        Assert.Null(Assert.Single(structure.Scans).RestartInterval);
        var issue = Assert.Single(structure.Issues);
        Assert.Equal(JpegStructureIssueType.InvalidSegmentContent, issue.Type);
        Assert.Equal(driOffset, issue.Offset);
    }

    [Fact]
    public void Parse_SosMalformado_RegistraScanSemCabecalhoEMedeOsDados()
    {
        var data = new JpegBuilder().Soi().Dqt().Sof0().Dht()
            .Segment(JpegMarkers.Sos, 0x02, 0x01, 0x00).Raw(0x11, 0x22, 0xFF, JpegMarkers.Rst0)
            .Eoi().Build();

        var structure = JpegStructureParser.Parse(data);

        var scan = Assert.Single(structure.Scans);
        Assert.Null(scan.Header);
        Assert.Equal(4, scan.EntropyDataLength);
        Assert.Equal(1, scan.RestartMarkerCount);
        Assert.Equal(JpegStructureIssueType.InvalidSegmentContent, Assert.Single(structure.Issues).Type);
        Assert.True(structure.HasEoi);
    }

    [Fact]
    public void Parse_ScanSemFimComRestart_ContaAteOFimDoArquivo()
    {
        var data = new JpegBuilder().Soi().Dqt().Sof0().Dht().Dri(1)
            .Sos(0x11, 0xFF, JpegMarkers.Rst0, 0x22, 0xFF)
            .Build();

        var scan = Assert.Single(JpegStructureParser.Parse(data).Scans);

        Assert.Equal(1, scan.RestartMarkerCount);
        Assert.Equal(5, scan.EntropyDataLength);
    }

    [Theory]
    [InlineData("camera.jpg")]
    [InlineData("edited.jpg")]
    [InlineData("no-metadata.jpg")]
    public void Parse_FixturesReais_LeQuadroEScan(string fixture)
    {
        var data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Metadata", fixture));

        var structure = JpegStructureParser.Parse(data);

        var frame = Assert.Single(structure.Frames);
        Assert.Equal(JpegCodingProcess.Baseline, frame.Process);
        Assert.Equal(JpegEntropyCoding.Huffman, frame.Coding);
        Assert.Equal(8, frame.Precision);
        Assert.Equal((64, 48), (frame.Width, frame.Height));
        Assert.Equal(48, frame.McuCount); // tons de cinza: 8 × 6 blocos

        var scan = Assert.Single(structure.Scans);
        Assert.Equal([1], scan.Header!.Components.Select(c => (int)c.ComponentId));
        Assert.Equal(0, scan.RestartInterval);
        Assert.Equal(0, scan.RestartMarkerCount);
    }
}
