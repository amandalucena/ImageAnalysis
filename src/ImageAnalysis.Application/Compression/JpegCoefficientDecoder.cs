using ImageAnalysis.Application.Jpeg;

namespace ImageAnalysis.Application.Compression;

/// <summary>
/// Decodifica os dados comprimidos de um JPEG sequencial com codificação Huffman (SOF0 e SOF1) até
/// os coeficientes DCT quantizados de cada bloco 8×8 (T.81, F.2.2). Não aplica a tabela de
/// quantização, a IDCT nem a conversão de cor: a análise de dupla compressão trabalha sobre os
/// coeficientes como estão no arquivo.
///
/// A entrada vem de terceiros e é tratada como hostil, como no JpegStructureParser: nenhuma
/// leitura passa do fim do arquivo, o número de blocos é limitado antes de qualquer alocação, todo
/// laço tem limite conhecido e dado corrompido vira problema registrado, nunca exceção. Um scan
/// com problema é interrompido no ponto em que o problema aparece; os blocos já entregues valem.
///
/// Progressivo, aritmético, lossless e hierárquico não são lidos (Unsupported, com o motivo).
/// </summary>
public static class JpegCoefficientDecoder
{
    // Uma imagem de 50 MP em 4:2:0 tem cerca de 1,17 milhão de blocos. Acima disso a imagem não é
    // decodificada, para limitar o tempo e a memória de quem guarda os blocos.
    public const long MaxBlocks = 1_200_000;

    public const int MaxProblems = 20;

    // Blocos de um MCU intercalado (T.81, B.2.3: soma de Hi × Vi dos componentes do scan).
    private const int MaxBlocksPerMcu = 10;

    /// <summary>
    /// Geometria dos componentes do primeiro quadro, ou o motivo pelo qual o decodificador não lê
    /// a imagem. Não depende dos dados comprimidos.
    /// </summary>
    public static JpegCoefficientLayout Layout(JpegStructure structure)
    {
        ArgumentNullException.ThrowIfNull(structure);

        if (structure.Frames.Count == 0)
            return Unsupported("O arquivo não tem cabeçalho de quadro (SOF).");

        if (structure.Frames.Count > 1)
            return Unsupported("O arquivo tem mais de um cabeçalho de quadro (SOF).");

        var frame = structure.Frames[0];

        if (frame.Marker is not (JpegMarker.Sof0 or JpegMarker.Sof1))
            return Unsupported(frame switch
            {
                { IsHierarchical: true } => "O JPEG é hierárquico.",
                { IsArithmetic: true } => "O JPEG usa codificação aritmética.",
                { IsLossless: true } => "O JPEG é lossless e não tem coeficientes DCT.",
                { IsProgressive: true } => "O JPEG é progressive; o decodificador lê só JPEGs sequenciais.",
                _ => $"Tipo de quadro não suportado ({frame.Marker})."
            });

        if (frame.Precision is not (8 or 12))
            return Unsupported($"Precisão de {frame.Precision} bits, fora das permitidas (8 ou 12).");

        if (frame.Width == 0 || frame.Height == 0)
            return Unsupported("O quadro não declara largura ou altura (a altura pode vir num segmento DNL, não suportado).");

        if (frame.Components.Count is < 1 or > 4)
            return Unsupported($"O quadro declara {frame.Components.Count} componentes; o decodificador lê de 1 a 4.");

        if (frame.Components.Any(c => c.HorizontalSampling is < 1 or > 4 || c.VerticalSampling is < 1 or > 4))
            return Unsupported("Um componente declara fator de amostragem fora de 1 a 4.");

        if (frame.Components.Select(c => c.Id).Distinct().Count() != frame.Components.Count)
            return Unsupported("O quadro declara o mesmo componente mais de uma vez.");

        int maxH = frame.Components.Max(c => c.HorizontalSampling);
        int maxV = frame.Components.Max(c => c.VerticalSampling);

        var components = frame.Components
            .Select((c, index) => new JpegCoefficientComponent(
                index, c.Id, c.HorizontalSampling, c.VerticalSampling, c.QuantizationTableId,
                CeilDiv(CeilDiv(frame.Width * c.HorizontalSampling, maxH), 8),
                CeilDiv(CeilDiv(frame.Height * c.VerticalSampling, maxV), 8)))
            .ToList();

        var blocks = components.Sum(c => c.BlockCount);
        if (blocks > MaxBlocks)
            return new JpegCoefficientLayout(components,
                $"A imagem tem {blocks} blocos, acima do limite de {MaxBlocks} do decodificador.");

        return new JpegCoefficientLayout(components, null);
    }

    /// <summary>
    /// Decodifica todos os scans e entrega cada bloco ao visitor, na ordem dos dados.
    /// </summary>
    /// <param name="data">O arquivo inteiro, o mesmo lido pelo JpegStructureParser.</param>
    /// <param name="structure">A estrutura lida desse arquivo.</param>
    public static JpegCoefficientDecodeResult Decode(ReadOnlySpan<byte> data, JpegStructure structure, IJpegBlockVisitor visitor)
    {
        ArgumentNullException.ThrowIfNull(structure);
        ArgumentNullException.ThrowIfNull(visitor);

        var layout = Layout(structure);
        if (!layout.IsSupported)
            return new JpegCoefficientDecodeResult(JpegCoefficientDecodeStatus.Unsupported, layout, 0, []);

        var state = new DecodeState(structure.Frames[0], layout, visitor);

        // Sem nenhum DHT no arquivo, valem as tabelas do Anexo K, como nos quadros de Motion JPEG.
        if (!structure.Segments.Any(s => s.Marker == JpegMarker.Dht))
        {
            state.DcTables[0] = HuffmanDecoder.Standard(StandardHuffmanTables.DcLuminance);
            state.AcTables[0] = HuffmanDecoder.Standard(StandardHuffmanTables.AcLuminance);
            state.DcTables[1] = HuffmanDecoder.Standard(StandardHuffmanTables.DcChrominance);
            state.AcTables[1] = HuffmanDecoder.Standard(StandardHuffmanTables.AcChrominance);
        }

        var scanHeaders = structure.Scans.ToDictionary(s => s.Offset);
        var segments = structure.Segments;

        // Os segmentos são percorridos na ordem do arquivo para que cada scan use as tabelas e o
        // intervalo de restart definidos antes dele.
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            switch (segment.Marker)
            {
                case JpegMarker.Dht:
                    if (Payload(data, segment, state) is { } dht)
                        ReadHuffmanTables(dht, segment.Offset, state);
                    break;

                case JpegMarker.Dri:
                    if (Payload(data, segment, state) is { } dri)
                        ReadRestartInterval(dri, segment.Offset, state);
                    break;

                case JpegMarker.Sos:
                    if (!scanHeaders.TryGetValue(segment.Offset, out var header))
                    {
                        state.AddProblem(segment.Offset, "O cabeçalho do scan não pôde ser lido; o scan foi ignorado.");
                        break;
                    }

                    var start = segment.Offset + 2 + segment.Length;
                    var end = i + 1 < segments.Count ? segments[i + 1].Offset : data.Length;
                    if (start > data.Length || end > data.Length || start > end)
                    {
                        state.AddProblem(segment.Offset, "Os dados do scan estão fora do arquivo; o scan foi ignorado.");
                        break;
                    }

                    DecodeScan(data[(int)start..(int)end], start, header, state);
                    break;
            }
        }

        var status = state.Problems.Count == 0 ? JpegCoefficientDecodeStatus.Complete : JpegCoefficientDecodeStatus.Partial;
        return new JpegCoefficientDecodeResult(status, layout, state.DecodedBlocks, state.Problems);
    }

    private static void DecodeScan(ReadOnlySpan<byte> entropy, long entropyOffset, JpegScanHeader header, DecodeState state)
    {
        if (header.Components.Count is < 1 or > 4)
        {
            state.AddProblem(header.Offset, $"O scan declara {header.Components.Count} componentes; o scan foi ignorado.");
            return;
        }

        var scanComponents = new ScanComponent[header.Components.Count];
        for (var c = 0; c < scanComponents.Length; c++)
        {
            var declared = header.Components[c];
            var component = state.Layout.Components.FirstOrDefault(fc => fc.Id == declared.Id);
            if (component is null)
            {
                state.AddProblem(header.Offset, $"O scan usa o componente {declared.Id}, que o quadro não declara; o scan foi ignorado.");
                return;
            }

            if (declared.DcTableId > 3 || declared.AcTableId > 3
                || state.DcTables[declared.DcTableId] is not { } dc || state.AcTables[declared.AcTableId] is not { } ac)
            {
                state.AddProblem(header.Offset,
                    $"O componente {declared.Id} usa tabelas Huffman não definidas (DC {declared.DcTableId}, AC {declared.AcTableId}); o scan foi ignorado.");
                return;
            }

            scanComponents[c] = new ScanComponent(component, dc, ac);
        }

        var interleaved = scanComponents.Length > 1;
        if (interleaved && scanComponents.Sum(c => c.Component.HorizontalSampling * c.Component.VerticalSampling) > MaxBlocksPerMcu)
        {
            state.AddProblem(header.Offset, $"O MCU do scan passa de {MaxBlocksPerMcu} blocos, o máximo da norma; o scan foi ignorado.");
            return;
        }

        // Num scan intercalado, o MCU cobre Hi × Vi blocos de cada componente; num scan de um só
        // componente, o MCU é um bloco (T.81, A.2).
        long mcusPerLine, mcuRows;
        if (interleaved)
        {
            var maxH = state.Layout.Components.Max(c => c.HorizontalSampling);
            var maxV = state.Layout.Components.Max(c => c.VerticalSampling);
            mcusPerLine = CeilDiv(state.Frame.Width, 8 * maxH);
            mcuRows = CeilDiv(state.Frame.Height, 8 * maxV);
        }
        else
        {
            mcusPerLine = scanComponents[0].Component.BlocksPerLine;
            mcuRows = scanComponents[0].Component.BlocksPerColumn;
        }

        var reader = new BitReader(entropy);
        var predictions = new int[scanComponents.Length];
        var block = new short[64];
        var restartInterval = state.RestartInterval;
        var expectedRestart = 0;
        var totalMcus = mcusPerLine * mcuRows;

        for (long mcu = 0; mcu < totalMcus; mcu++)
        {
            if (restartInterval > 0 && mcu > 0 && mcu % restartInterval == 0)
            {
                if (!reader.ReadRestart(expectedRestart))
                {
                    state.AddProblem(entropyOffset + reader.Position,
                        $"Esperado o marcador RST{expectedRestart} depois de {mcu} MCUs; a decodificação do scan parou.");
                    return;
                }

                expectedRestart = (expectedRestart + 1) & 7;
                Array.Clear(predictions);
            }

            var mcuRow = mcu / mcusPerLine;
            var mcuColumn = mcu % mcusPerLine;

            for (var c = 0; c < scanComponents.Length; c++)
            {
                var sc = scanComponents[c];
                var (h, v) = interleaved ? (sc.Component.HorizontalSampling, sc.Component.VerticalSampling) : (1, 1);

                for (var by = 0; by < v; by++)
                {
                    for (var bx = 0; bx < h; bx++)
                    {
                        var problem = DecodeBlock(ref reader, sc, ref predictions[c], block, state.Frame.Precision);
                        if (problem is not null)
                        {
                            state.AddProblem(entropyOffset + reader.Position, $"{problem} A decodificação do scan parou no MCU {mcu}.");
                            return;
                        }

                        var row = (int)(mcuRow * v + by);
                        var column = (int)(mcuColumn * h + bx);

                        // Blocos de enchimento do MCU, fora da imagem, não são entregues.
                        if (row < sc.Component.BlocksPerColumn && column < sc.Component.BlocksPerLine)
                        {
                            state.Visitor.Visit(sc.Component.Index, row, column, block);
                            state.DecodedBlocks++;
                        }
                    }
                }
            }
        }
    }

    // Decodifica um bloco (T.81, F.2.2.1 e F.2.2.2). Devolve a descrição do problema, ou null.
    private static string? DecodeBlock(ref BitReader reader, ScanComponent component, ref int prediction, short[] block, int precision)
    {
        Array.Clear(block);

        // Categorias máximas: DC até 11 bits (8 bits por amostra) ou 15 (12 bits); AC até 10 ou 14.
        var maxDcCategory = precision == 8 ? 11 : 15;
        var maxAcCategory = precision == 8 ? 10 : 14;

        var dcCategory = component.Dc.Decode(ref reader);
        if (dcCategory < 0)
            return reader.Exhausted ? "Os dados do scan acabaram antes do fim da imagem." : "Código Huffman inválido no coeficiente DC.";

        if (dcCategory > maxDcCategory)
            return $"Categoria {dcCategory} no coeficiente DC, acima do máximo de {maxDcCategory}.";

        var dc = (long)prediction + Extend(reader.ReadBits(dcCategory), dcCategory);
        if (dc is < short.MinValue or > short.MaxValue)
            return "O coeficiente DC acumulado sai da faixa permitida.";

        prediction = (int)dc;
        block[0] = (short)dc;

        for (var k = 1; k < 64;)
        {
            var symbol = component.Ac.Decode(ref reader);
            if (symbol < 0)
                return reader.Exhausted ? "Os dados do scan acabaram antes do fim da imagem." : "Código Huffman inválido num coeficiente AC.";

            var run = symbol >> 4;
            var category = symbol & 0x0F;

            if (category == 0)
            {
                if (run != 15)
                    break; // EOB: o resto do bloco é zero.

                k += 16; // ZRL: dezesseis zeros.
                continue;
            }

            if (category > maxAcCategory)
                return $"Categoria {category} num coeficiente AC, acima do máximo de {maxAcCategory}.";

            k += run;
            if (k > 63)
                return "A sequência de zeros passa do fim do bloco.";

            block[JpegSegmentDecoder.ZigzagToNatural[k]] = (short)Extend(reader.ReadBits(category), category);
            k++;
        }

        return reader.Exhausted ? "Os dados do scan acabaram antes do fim da imagem." : null;
    }

    // Converte os bits lidos no valor com sinal (T.81, F.2.2.1, procedimento EXTEND).
    private static int Extend(int value, int category) =>
        category == 0 ? 0 : value < 1 << (category - 1) ? value - (1 << category) + 1 : value;

    private static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> data, JpegSegment segment, DecodeState state)
    {
        var start = segment.Offset + 4;
        var end = segment.Offset + 2 + segment.Length;
        if (segment.Length < 2 || end > data.Length)
        {
            state.AddProblem(segment.Offset, "O segmento passa do fim do arquivo e foi ignorado.");
            return default;
        }

        return data[(int)start..(int)end];
    }

    // DHT: várias tabelas por segmento (T.81, B.2.4.2). Uma tabela inválida interrompe a leitura do
    // segmento; as anteriores valem.
    private static void ReadHuffmanTables(ReadOnlySpan<byte> payload, long offset, DecodeState state)
    {
        var position = 0;
        while (position < payload.Length)
        {
            if (payload.Length - position < 17)
            {
                state.AddProblem(offset, "Tabela Huffman incompleta no DHT.");
                return;
            }

            var tableClass = payload[position] >> 4;
            var id = payload[position] & 0x0F;
            var counts = payload.Slice(position + 1, 16);

            var total = 0;
            foreach (var count in counts)
                total += count;

            if (tableClass > 1 || id > 3 || payload.Length - position - 17 < total)
            {
                state.AddProblem(offset, "Tabela Huffman com classe, id ou tamanho inválido no DHT.");
                return;
            }

            var table = new HuffmanTable(
                (HuffmanTableClass)tableClass, (byte)id, counts.ToArray(), payload.Slice(position + 17, total).ToArray());

            if (!HuffmanDecoder.TryCreate(table, out var decoder))
            {
                state.AddProblem(offset, $"A tabela Huffman {(tableClass == 0 ? "DC" : "AC")} {id} declara mais códigos do que cabem.");
                return;
            }

            (tableClass == 0 ? state.DcTables : state.AcTables)[id] = decoder;
            position += 17 + total;
        }
    }

    private static void ReadRestartInterval(ReadOnlySpan<byte> payload, long offset, DecodeState state)
    {
        if (payload.Length != 2)
        {
            state.AddProblem(offset, "O DRI não tem os 2 bytes do intervalo.");
            return;
        }

        state.RestartInterval = (payload[0] << 8) | payload[1];
    }

    private static JpegCoefficientLayout Unsupported(string reason) => new([], reason);

    private static int CeilDiv(int value, int divisor) => (value + divisor - 1) / divisor;

    private sealed record ScanComponent(JpegCoefficientComponent Component, HuffmanDecoder Dc, HuffmanDecoder Ac);

    private sealed class DecodeState(JpegFrameHeader frame, JpegCoefficientLayout layout, IJpegBlockVisitor visitor)
    {
        public JpegFrameHeader Frame { get; } = frame;
        public JpegCoefficientLayout Layout { get; } = layout;
        public IJpegBlockVisitor Visitor { get; } = visitor;
        public HuffmanDecoder?[] DcTables { get; } = new HuffmanDecoder?[4];
        public HuffmanDecoder?[] AcTables { get; } = new HuffmanDecoder?[4];
        public int RestartInterval { get; set; }
        public long DecodedBlocks { get; set; }
        public List<JpegCoefficientProblem> Problems { get; } = [];

        public void AddProblem(long offset, string description)
        {
            if (Problems.Count < MaxProblems)
                Problems.Add(new JpegCoefficientProblem(offset, description));
        }
    }

    /// <summary>
    /// Leitura bit a bit dos dados comprimidos (T.81, F.2.2.5): FF 00 é um byte FF dos dados, e
    /// qualquer outro marcador encerra os dados disponíveis. Ler além do fim devolve zeros e marca
    /// Exhausted, para que quem chama pare em vez de decodificar lixo.
    /// </summary>
    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;
        private int _buffer;
        private int _bitCount;

        public bool Exhausted { get; private set; }

        public readonly int Position => _position;

        public int ReadBit()
        {
            if (_bitCount == 0 && !Fill())
            {
                Exhausted = true;
                return 0;
            }

            _bitCount--;
            return (_buffer >> _bitCount) & 1;
        }

        public int ReadBits(int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++)
                value = (value << 1) | ReadBit();

            return value;
        }

        // Descarta os bits que sobram do byte atual e consome o RSTn esperado, com os FF de
        // enchimento que podem antecedê-lo.
        public bool ReadRestart(int expected)
        {
            _bitCount = 0;

            while (_position + 1 < _data.Length && _data[_position] == 0xFF && _data[_position + 1] == 0xFF)
                _position++;

            if (_position + 1 >= _data.Length || _data[_position] != 0xFF || _data[_position + 1] != (byte)((int)JpegMarker.Rst0 + expected))
                return false;

            _position += 2;
            Exhausted = false;
            return true;
        }

        private bool Fill()
        {
            if (_position >= _data.Length)
                return false;

            var value = _data[_position];
            if (value == 0xFF)
            {
                // FF 00 é um byte FF; qualquer outra coisa é um marcador, que encerra os dados.
                if (_position + 1 >= _data.Length || _data[_position + 1] != 0x00)
                    return false;

                _position += 2;
            }
            else
            {
                _position++;
            }

            _buffer = value;
            _bitCount = 8;
            return true;
        }
    }

    /// <summary>
    /// Decodificação canônica de uma tabela Huffman (T.81, F.2.2.3 e C.2): para cada comprimento,
    /// o maior código e a posição do primeiro símbolo.
    /// </summary>
    private sealed class HuffmanDecoder
    {
        private readonly int[] _maxCode = new int[17];
        private readonly int[] _minCode = new int[17];
        private readonly int[] _firstSymbol = new int[17];
        private readonly byte[] _symbols;

        private HuffmanDecoder(HuffmanTable table)
        {
            _symbols = [.. table.Symbols];

            var code = 0;
            var symbol = 0;
            for (var length = 1; length <= 16; length++)
            {
                var count = table.Counts[length - 1];
                _firstSymbol[length] = symbol;
                _minCode[length] = code;
                _maxCode[length] = count == 0 ? -1 : code + count - 1;
                code = (code + count) << 1;
                symbol += count;
            }
        }

        // Para as tabelas do Anexo K, que são válidas.
        public static HuffmanDecoder Standard(HuffmanTable table) => new(table);

        // Códigos canônicos: em cada comprimento, os códigos usados não passam dos disponíveis, e
        // o código só de bits 1 é reservado.
        public static bool TryCreate(HuffmanTable table, out HuffmanDecoder decoder)
        {
            long next = 0;
            for (var length = 1; length <= 16; length++)
            {
                next += table.Counts[length - 1];
                if (next >= 1L << length)
                {
                    decoder = null!;
                    return false;
                }

                next <<= 1;
            }

            decoder = new HuffmanDecoder(table);
            return true;
        }

        // O símbolo, ou -1 se os bits não formam um código da tabela ou se os dados acabaram.
        public int Decode(ref BitReader reader)
        {
            var code = 0;
            for (var length = 1; length <= 16; length++)
            {
                code = (code << 1) | reader.ReadBit();
                if (reader.Exhausted)
                    return -1;

                if (code <= _maxCode[length])
                    return _symbols[_firstSymbol[length] + code - _minCode[length]];
            }

            return -1;
        }
    }
}
