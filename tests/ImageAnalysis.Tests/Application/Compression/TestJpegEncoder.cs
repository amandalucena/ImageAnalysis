using ImageAnalysis.Application.Jpeg;

namespace ImageAnalysis.Tests.Application.Compression;

/// <summary>
/// Codificador JPEG sequencial mínimo, só para testes: grava coeficientes DCT quantizados
/// informados pelo teste num arquivo completo (SOI, DQT, SOF, DHT, DRI, SOS, EOI), com as tabelas
/// Huffman do Anexo K. Não faz DCT nem quantização: serve para conferir se o JpegCoefficientDecoder
/// devolve exatamente os coeficientes gravados, sem depender de biblioteca externa.
/// </summary>
public sealed class TestJpegEncoder
{
    public sealed record Component(byte Id, int H, int V, byte QuantizationTableId = 0, byte DcTable = 0, byte AcTable = 0);

    public int Width { get; init; } = 16;
    public int Height { get; init; } = 16;
    public JpegMarker FrameMarker { get; init; } = JpegMarker.Sof0;
    public int Precision { get; init; } = 8;
    public Component[] Components { get; init; } = [new(1, 1, 1)];
    public int RestartInterval { get; init; }
    public bool Interleaved { get; init; } = true;
    public bool IncludeHuffmanTables { get; init; } = true;

    // Coeficientes de cada bloco, na ordem natural, por (componente, linha, coluna). Chamado também
    // para os blocos de enchimento do MCU, fora da imagem.
    public required Func<int, int, int, short[]> Blocks { get; init; }

    public int MaxH => Components.Max(c => c.H);
    public int MaxV => Components.Max(c => c.V);

    public int BlocksPerLine(int component) =>
        CeilDiv(CeilDiv(Width * Components[component].H, MaxH), 8);

    public int BlocksPerColumn(int component) =>
        CeilDiv(CeilDiv(Height * Components[component].V, MaxV), 8);

    public byte[] Encode()
    {
        var output = new List<byte> { 0xFF, 0xD8 };

        // DQT: tabelas 0 e 1, 8 bits, todos os passos 1 (o decodificador não as usa).
        Segment(output, 0xDB, [0x00, .. Enumerable.Repeat((byte)1, 64), 0x01, .. Enumerable.Repeat((byte)1, 64)]);

        Segment(output, (byte)FrameMarker,
        [
            (byte)Precision, (byte)(Height >> 8), (byte)Height, (byte)(Width >> 8), (byte)Width, (byte)Components.Length,
            .. Components.SelectMany(c => new[] { c.Id, (byte)((c.H << 4) | c.V), c.QuantizationTableId })
        ]);

        if (IncludeHuffmanTables)
        {
            Segment(output, 0xC4,
            [
                .. TablePayload(StandardHuffmanTables.DcLuminance, 0x00),
                .. TablePayload(StandardHuffmanTables.AcLuminance, 0x10),
                .. TablePayload(StandardHuffmanTables.DcChrominance, 0x01),
                .. TablePayload(StandardHuffmanTables.AcChrominance, 0x11),
            ]);
        }

        if (RestartInterval > 0)
            Segment(output, 0xDD, [(byte)(RestartInterval >> 8), (byte)RestartInterval]);

        if (Interleaved)
        {
            EncodeScan(output, Enumerable.Range(0, Components.Length).ToArray());
        }
        else
        {
            for (var c = 0; c < Components.Length; c++)
                EncodeScan(output, [c]);
        }

        output.AddRange([0xFF, 0xD9]);
        return [.. output];
    }

    private void EncodeScan(List<byte> output, int[] scanComponents)
    {
        Segment(output, 0xDA,
        [
            (byte)scanComponents.Length,
            .. scanComponents.SelectMany(c => new[] { Components[c].Id, (byte)((Components[c].DcTable << 4) | Components[c].AcTable) }),
            0x00, 0x3F, 0x00
        ]);

        var interleaved = scanComponents.Length > 1;
        int mcusPerLine, mcuRows;
        if (interleaved)
        {
            mcusPerLine = CeilDiv(Width, 8 * MaxH);
            mcuRows = CeilDiv(Height, 8 * MaxV);
        }
        else
        {
            mcusPerLine = BlocksPerLine(scanComponents[0]);
            mcuRows = BlocksPerColumn(scanComponents[0]);
        }

        var writer = new BitWriter(output);
        var predictions = new int[scanComponents.Length];
        var restart = 0;
        var total = mcusPerLine * mcuRows;

        for (var mcu = 0; mcu < total; mcu++)
        {
            if (RestartInterval > 0 && mcu > 0 && mcu % RestartInterval == 0)
            {
                writer.Flush();
                output.AddRange([0xFF, (byte)(0xD0 + restart)]);
                restart = (restart + 1) & 7;
                Array.Clear(predictions);
            }

            var mcuRow = mcu / mcusPerLine;
            var mcuColumn = mcu % mcusPerLine;

            for (var i = 0; i < scanComponents.Length; i++)
            {
                var c = scanComponents[i];
                var (h, v) = interleaved ? (Components[c].H, Components[c].V) : (1, 1);
                var dc = Codes(Components[c].DcTable == 0 ? StandardHuffmanTables.DcLuminance : StandardHuffmanTables.DcChrominance);
                var ac = Codes(Components[c].AcTable == 0 ? StandardHuffmanTables.AcLuminance : StandardHuffmanTables.AcChrominance);

                for (var by = 0; by < v; by++)
                    for (var bx = 0; bx < h; bx++)
                        EncodeBlock(writer, Blocks(c, mcuRow * v + by, mcuColumn * h + bx), dc, ac, ref predictions[i]);
            }
        }

        writer.Flush();
    }

    private static void EncodeBlock(BitWriter writer, short[] block, Dictionary<int, (int Code, int Length)> dc,
        Dictionary<int, (int Code, int Length)> ac, ref int prediction)
    {
        var diff = block[0] - prediction;
        prediction = block[0];
        WriteValue(writer, dc, Category(diff), diff, run: 0);

        var zeros = 0;
        for (var k = 1; k < 64; k++)
        {
            var value = block[ZigzagToNatural[k]];
            if (value == 0)
            {
                zeros++;
                continue;
            }

            while (zeros > 15)
            {
                var zrl = ac[0xF0];
                writer.Write(zrl.Code, zrl.Length);
                zeros -= 16;
            }

            WriteValue(writer, ac, Category(value), value, zeros);
            zeros = 0;
        }

        if (zeros > 0)
        {
            var eob = ac[0x00];
            writer.Write(eob.Code, eob.Length);
        }
    }

    private static void WriteValue(BitWriter writer, Dictionary<int, (int Code, int Length)> codes, int category, int value, int run)
    {
        var (code, length) = codes[(run << 4) | category];
        writer.Write(code, length);

        if (category > 0)
            writer.Write(value < 0 ? value + (1 << category) - 1 : value, category);
    }

    private static int Category(int value)
    {
        var magnitude = Math.Abs(value);
        var category = 0;
        while (magnitude > 0)
        {
            category++;
            magnitude >>= 1;
        }

        return category;
    }

    // Códigos canônicos da tabela (T.81, C.2), por símbolo.
    private static Dictionary<int, (int Code, int Length)> Codes(HuffmanTable table)
    {
        var codes = new Dictionary<int, (int, int)>();
        var code = 0;
        var symbol = 0;
        for (var length = 1; length <= 16; length++)
        {
            for (var i = 0; i < table.Counts[length - 1]; i++)
                codes[table.Symbols[symbol++]] = (code++, length);

            code <<= 1;
        }

        return codes;
    }

    private static byte[] TablePayload(HuffmanTable table, byte classAndId) =>
        [classAndId, .. table.Counts, .. table.Symbols];

    private static void Segment(List<byte> output, byte marker, byte[] payload)
    {
        var length = payload.Length + 2;
        output.AddRange([0xFF, marker, (byte)(length >> 8), (byte)length]);
        output.AddRange(payload);
    }

    private static int CeilDiv(int value, int divisor) => (value + divisor - 1) / divisor;

    public static readonly byte[] ZigzagToNatural =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];

    // Grava os bits do mais significativo para o menos; depois de um byte FF grava 00 (stuffing).
    private sealed class BitWriter(List<byte> output)
    {
        private int _buffer;
        private int _count;

        public void Write(int value, int length)
        {
            for (var i = length - 1; i >= 0; i--)
            {
                _buffer = (_buffer << 1) | ((value >> i) & 1);
                if (++_count == 8)
                    Emit();
            }
        }

        // Completa o último byte com bits 1, como pede a norma.
        public void Flush()
        {
            while (_count != 0)
                Write(1, 1);
        }

        private void Emit()
        {
            output.Add((byte)_buffer);
            if (_buffer == 0xFF)
                output.Add(0x00);

            _buffer = 0;
            _count = 0;
        }
    }
}
