using System.Buffers.Binary;

namespace ImageAnalysis.Application.JpegStructure;

/// <summary>
/// Resultado da leitura do conteúdo de um segmento. Value pode existir junto com Problem quando
/// o segmento é legível mas tem valores fora da norma; Value é null quando não dá para lê-lo.
/// Problem descreve só o primeiro problema, para que um segmento gere no máximo um registro.
/// </summary>
public readonly record struct SegmentContent<T>(T? Value, string? Problem) where T : class;

/// <summary>
/// Lê o conteúdo (payload, sem o marcador e o campo de tamanho) dos segmentos SOF, SOS e DRI.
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
