using System.Buffers.Binary;

namespace ImageAnalysis.Application.JpegStructure;

/// <summary>
/// Resultado da leitura do conteúdo de um segmento. Value pode existir junto com Problem quando
/// o segmento é legível mas tem valores fora da norma; Value é null quando não dá para lê-lo.
/// Problem descreve só o primeiro problema, para que um segmento gere no máximo um registro.
/// </summary>
public readonly record struct SegmentContent<T>(T? Value, string? Problem) where T : class;

/// <summary>
/// Lê o conteúdo (payload, sem o marcador e o campo de tamanho) dos segmentos SOF, SOS, DRI,
/// DQT e DHT.
/// Como o parser, nunca lê além do payload recebido e nunca lança exceção por dado malformado.
/// </summary>
public static class JpegSegmentContentReader
{
    // SOF (T.81, B.2.2): P (1), Y (2), X (2), Nf (1) e 3 bytes por componente.
    public static SegmentContent<JpegFrameHeader> ReadFrameHeader(byte marker, int segmentOffset, ReadOnlySpan<byte> payload)
    {
        var name = JpegMarkers.Name(marker);

        if (payload.Length < 6)
            return new(null, $"O segmento {name} tem {payload.Length} bytes de conteúdo, menos que os 6 do cabeçalho do quadro.");

        var precision = payload[0];
        var height = BinaryPrimitives.ReadUInt16BigEndian(payload[1..]);
        var width = BinaryPrimitives.ReadUInt16BigEndian(payload[3..]);
        var componentCount = payload[5];
        var expected = 6 + 3 * componentCount;

        if (payload.Length < expected)
            return new(null, $"O segmento {name} declara {componentCount} componente(s), que exigem {expected} bytes de conteúdo, mas tem {payload.Length}.");

        var components = new JpegFrameComponent[componentCount];
        for (var i = 0; i < componentCount; i++)
        {
            var c = payload.Slice(6 + 3 * i, 3);
            components[i] = new JpegFrameComponent(c[0], c[1] >> 4, c[1] & 0x0F, c[2]);
        }

        var frame = new JpegFrameHeader(segmentOffset, marker, precision, height, width, components);
        return new(frame, FindFrameProblem(frame, name, payload.Length, expected));
    }

    // SOS (T.81, B.2.3): Ns (1), 2 bytes por componente, Ss, Se e Ah/Al.
    public static SegmentContent<JpegScanHeader> ReadScanHeader(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 1)
            return new(null, "O segmento SOS não tem conteúdo.");

        var componentCount = payload[0];
        var expected = 4 + 2 * componentCount;

        if (payload.Length != expected)
            return new(null, $"O segmento SOS declara {componentCount} componente(s), que exigem {expected} bytes de conteúdo, mas tem {payload.Length}.");

        var components = new JpegScanComponent[componentCount];
        for (var i = 0; i < componentCount; i++)
        {
            var c = payload.Slice(1 + 2 * i, 2);
            components[i] = new JpegScanComponent(c[0], (byte)(c[1] >> 4), (byte)(c[1] & 0x0F));
        }

        var tail = payload[(1 + 2 * componentCount)..];
        var header = new JpegScanHeader(components, tail[0], tail[1], tail[2] >> 4, tail[2] & 0x0F);

        return new(header, FindScanProblem(header));
    }

    // DRI (T.81, B.2.4.4): só o intervalo, em 2 bytes. Zero desliga os restarts.
    public static SegmentContent<RestartInterval> ReadRestartInterval(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 2)
            return new(null, $"O segmento DRI tem {payload.Length} bytes de conteúdo; o esperado são 2.");

        return new(new RestartInterval(BinaryPrimitives.ReadUInt16BigEndian(payload)), null);
    }

    // DQT (T.81, B.2.4.1): uma ou mais tabelas, cada uma com Pq/Tq (1) e 64 valores de 1 ou
    // 2 bytes. Value traz as tabelas lidas até o primeiro problema que impede continuar; é null
    // só quando nenhuma pôde ser lida.
    public static SegmentContent<IReadOnlyList<JpegQuantizationTable>> ReadQuantizationTables(int segmentOffset, ReadOnlySpan<byte> payload)
    {
        var tables = new List<JpegQuantizationTable>();
        string? problem = null;
        var position = 0;

        if (payload.Length == 0)
            return new(null, "O segmento DQT não tem conteúdo.");

        while (position < payload.Length)
        {
            var precisionCode = payload[position] >> 4;
            var id = (byte)(payload[position] & 0x0F);

            // Sem uma precisão válida não há como saber o tamanho da tabela nem onde a próxima começa.
            if (precisionCode > 1)
            {
                problem ??= $"Tabela de quantização {id} com código de precisão {precisionCode}; os válidos são 0 (8 bits) e 1 (16 bits).";
                break;
            }

            var valueSize = precisionCode + 1;
            var size = 1 + JpegQuantizationTable.ValueCount * valueSize;

            if (position + size > payload.Length)
            {
                problem ??= $"A tabela de quantização {id} exige {size} bytes, mas restam {payload.Length - position} no DQT.";
                break;
            }

            var values = new int[JpegQuantizationTable.ValueCount];
            var data = payload.Slice(position + 1, size - 1);
            for (var i = 0; i < values.Length; i++)
                values[i] = valueSize == 1 ? data[i] : BinaryPrimitives.ReadUInt16BigEndian(data[(2 * i)..]);

            var table = new JpegQuantizationTable(segmentOffset, id, 8 * valueSize, values);
            tables.Add(table);
            problem ??= FindQuantizationProblem(table);
            position += size;
        }

        return new(tables.Count > 0 ? tables : null, problem);
    }

    // DHT (T.81, B.2.4.2): uma ou mais tabelas, cada uma com Tc/Th (1), as 16 contagens de
    // códigos por comprimento e os símbolos. Mesma regra do DQT para Value e Problem.
    public static SegmentContent<IReadOnlyList<JpegHuffmanTable>> ReadHuffmanTables(int segmentOffset, ReadOnlySpan<byte> payload)
    {
        const int MaxCodeLength = 16;
        const int MaxSymbols = 256;

        var tables = new List<JpegHuffmanTable>();
        string? problem = null;
        var position = 0;

        if (payload.Length == 0)
            return new(null, "O segmento DHT não tem conteúdo.");

        while (position < payload.Length)
        {
            var classCode = payload[position] >> 4;
            var id = (byte)(payload[position] & 0x0F);

            if (position + 1 + MaxCodeLength > payload.Length)
            {
                problem ??= $"A tabela Huffman {id} precisa de {1 + MaxCodeLength} bytes de cabeçalho, mas restam {payload.Length - position} no DHT.";
                break;
            }

            var counts = new int[MaxCodeLength];
            var symbolCount = 0;
            for (var i = 0; i < MaxCodeLength; i++)
            {
                counts[i] = payload[position + 1 + i];
                symbolCount += counts[i];
            }

            // Com mais de 256 símbolos as contagens não são confiáveis para achar a próxima tabela.
            if (symbolCount > MaxSymbols)
            {
                problem ??= $"A tabela Huffman {id} declara {symbolCount} símbolos; o máximo é {MaxSymbols}.";
                break;
            }

            var size = 1 + MaxCodeLength + symbolCount;
            if (position + size > payload.Length)
            {
                problem ??= $"A tabela Huffman {id} declara {symbolCount} símbolos, mas restam {payload.Length - position - 1 - MaxCodeLength} bytes no DHT.";
                break;
            }

            var symbols = payload.Slice(position + 1 + MaxCodeLength, symbolCount).ToArray();

            if (classCode > 1)
            {
                problem ??= $"Tabela Huffman {id} com classe {classCode}; as válidas são 0 (DC) e 1 (AC).";
            }
            else
            {
                var table = new JpegHuffmanTable(segmentOffset, (JpegHuffmanTableClass)classCode, id, counts, symbols);
                tables.Add(table);
                problem ??= FindHuffmanProblem(table);
            }

            position += size;
        }

        return new(tables.Count > 0 ? tables : null, problem);
    }

    private static string? FindQuantizationProblem(JpegQuantizationTable table)
    {
        if (table.Id > 3)
            return $"Tabela de quantização com id {table.Id}; os ids vão de 0 a 3.";

        // Um divisor zero não tem sentido na quantização (T.81, B.2.4.1: Qk ≠ 0).
        for (var i = 0; i < table.Values.Count; i++)
        {
            if (table.Values[i] == 0)
                return $"A tabela de quantização {table.Id} tem valor zero na posição {i}.";
        }

        return null;
    }

    private static string? FindHuffmanProblem(JpegHuffmanTable table)
    {
        var name = $"{table.Class.ToString().ToUpperInvariant()} {table.Id}";

        if (table.Id > 3)
            return $"Tabela Huffman {name} com id fora de 0 a 3.";

        // Códigos canônicos (T.81, C.2): em cada comprimento, os códigos usados não podem passar
        // dos disponíveis, e o código só de bits 1 é reservado. "next" é o próximo código livre.
        var next = 0L;
        for (var length = 1; length <= table.CodeCounts.Count; length++)
        {
            next += table.CodeCounts[length - 1];
            if (next >= 1L << length)
                return $"A tabela Huffman {name} declara mais códigos de {length} bit(s) do que cabem nesse comprimento.";
            next <<= 1;
        }

        return null;
    }

    private static string? FindFrameProblem(JpegFrameHeader frame, string name, int payloadLength, int expected)
    {
        if (payloadLength > expected)
            return $"O segmento {name} tem {payloadLength - expected} byte(s) além do que os componentes declarados ocupam.";

        var validPrecision = frame.Process switch
        {
            JpegCodingProcess.Baseline => frame.Precision == 8,
            JpegCodingProcess.Lossless => frame.Precision is >= 2 and <= 16,
            _ => frame.Precision is 8 or 12
        };
        if (!validPrecision)
            return $"Precisão de {frame.Precision} bits não é permitida no processo {frame.Process} ({name}).";

        if (frame.Width == 0)
            return $"O segmento {name} declara largura zero.";

        if (frame.Components.Count == 0)
            return $"O segmento {name} não declara componentes.";

        var ids = new HashSet<byte>();
        foreach (var c in frame.Components)
        {
            if (!ids.Add(c.Id))
                return $"O componente {c.Id} aparece mais de uma vez no {name}.";
            if (c.HorizontalSampling is < 1 or > 4 || c.VerticalSampling is < 1 or > 4)
                return $"O componente {c.Id} declara amostragem {c.HorizontalSampling}×{c.VerticalSampling}; cada fator vai de 1 a 4.";
            if (c.QuantizationTableId > 3)
                return $"O componente {c.Id} usa a tabela de quantização {c.QuantizationTableId}; os ids vão de 0 a 3.";
        }

        return null;
    }

    private static string? FindScanProblem(JpegScanHeader header)
    {
        if (header.Components.Count is < 1 or > 4)
            return $"O SOS declara {header.Components.Count} componente(s); um scan tem de 1 a 4.";

        var ids = new HashSet<byte>();
        foreach (var c in header.Components)
        {
            if (!ids.Add(c.ComponentId))
                return $"O componente {c.ComponentId} aparece mais de uma vez no SOS.";
            if (c.DcTableId > 3 || c.AcTableId > 3)
                return $"O componente {c.ComponentId} usa as tabelas {c.DcTableId}/{c.AcTableId}; os ids vão de 0 a 3.";
        }

        return null;
    }
}

/// <summary>
/// Conteúdo de um DRI: número de MCUs entre marcadores RSTn; zero desliga os restarts.
/// </summary>
public sealed record RestartInterval(int Mcus);
