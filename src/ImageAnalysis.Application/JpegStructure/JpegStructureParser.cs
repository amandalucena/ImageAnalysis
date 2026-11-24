using System.Buffers.Binary;
using System.Text;

namespace ImageAnalysis.Application.JpegStructure;

/// <summary>
/// Lê a sequência de segmentos de um arquivo JPEG byte a byte, sem biblioteca externa. A entrada
/// vem de terceiros e pode ser hostil, então nenhuma leitura passa do fim do arquivo, o número de
/// segmentos e de problemas é limitado e todo laço avança pelo menos um byte. Um arquivo
/// malformado nunca lança exceção: vira problemas registrados na estrutura.
///
/// Escopo: só a sequência de segmentos (marcadores, posições, tamanhos, identificadores APPn,
/// extensão dos scans e dados depois do EOI). O conteúdo de SOF, DQT, DHT etc. é lido à parte.
/// </summary>
public static class JpegStructureParser
{
    // Um JPEG comum tem algumas dezenas de segmentos; um progressivo, pouco mais de cem.
    public const int MaxSegments = 1_000;
    public const int MaxIssues = 100;

    // Os identificadores APPn conhecidos têm até ~30 caracteres (o do XMP é o maior).
    private const int MaxAppIdentifierLength = 64;

    public static JpegFileStructure Parse(ReadOnlySpan<byte> data)
    {
        var segments = new List<JpegSegment>();
        var issues = new List<JpegStructureIssue>();

        if (data.Length < 2 || data[0] != 0xFF || data[1] != JpegMarkers.Soi)
        {
            issues.Add(new(JpegStructureIssueType.MissingSoi, 0, "O arquivo não começa com o marcador SOI (FF D8)."));
            return new JpegFileStructure(data.Length, segments, issues, eoiOffset: null);
        }

        segments.Add(new JpegSegment(JpegMarkers.Soi, JpegMarkers.Name(JpegMarkers.Soi), 0, 0));

        var position = 2;
        int? eoiOffset = null;

        while (position < data.Length)
        {
            if (segments.Count >= MaxSegments || issues.Count >= MaxIssues)
            {
                issues.Add(new(JpegStructureIssueType.LimitExceeded, position,
                    $"Limite de {MaxSegments} segmentos ou {MaxIssues} problemas atingido; o restante do arquivo não foi lido."));
                break;
            }

            if (data[position] != 0xFF)
            {
                var resumeAt = data[position..].IndexOf((byte)0xFF);
                var skipped = resumeAt < 0 ? data.Length - position : resumeAt;

                issues.Add(new(JpegStructureIssueType.UnexpectedData, position,
                    $"{skipped} byte(s) entre segmentos que não formam um marcador."));

                position += skipped;
                continue;
            }

            // Bytes FF repetidos antes do código do marcador são enchimento permitido pela norma.
            while (position + 1 < data.Length && data[position + 1] == 0xFF)
                position++;

            if (position + 1 >= data.Length)
            {
                issues.Add(new(JpegStructureIssueType.TruncatedSegment, position, "O arquivo termina no meio de um marcador."));
                break;
            }

            var offset = position;
            var marker = data[position + 1];
            position += 2;

            if (marker == 0x00)
            {
                issues.Add(new(JpegStructureIssueType.UnexpectedMarker, offset, "Byte escapado FF 00 fora de um scan."));
                continue;
            }

            var name = JpegMarkers.Name(marker);

            if (marker == JpegMarkers.Eoi)
            {
                segments.Add(new JpegSegment(marker, name, offset, 0));
                eoiOffset = offset;
                break;
            }

            if (JpegMarkers.IsStandalone(marker))
            {
                segments.Add(new JpegSegment(marker, name, offset, 0));

                if (marker == JpegMarkers.Soi)
                    issues.Add(new(JpegStructureIssueType.UnexpectedMarker, offset, "Marcador SOI repetido antes do fim da imagem."));
                else if (JpegMarkers.IsRestart(marker))
                    issues.Add(new(JpegStructureIssueType.UnexpectedMarker, offset, $"Marcador {name} fora de um scan."));

                continue;
            }

            if (position + 2 > data.Length)
            {
                issues.Add(new(JpegStructureIssueType.TruncatedSegment, offset,
                    $"O arquivo termina antes do campo de tamanho do segmento {name}."));
                break;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(position, 2));

            if (length < 2)
            {
                // Sem um tamanho válido não há como saber onde o próximo segmento começa.
                issues.Add(new(JpegStructureIssueType.InvalidSegmentLength, offset,
                    $"O segmento {name} declara tamanho {length}, menor que o mínimo de 2."));
                break;
            }

            if (position + length > data.Length)
            {
                issues.Add(new(JpegStructureIssueType.TruncatedSegment, offset,
                    $"O segmento {name} declara {length} bytes, mas restam {data.Length - position}."));
                break;
            }

            var payload = data.Slice(position + 2, length - 2);
            var appIdentifier = JpegMarkers.IsApp(marker) ? ReadAppIdentifier(payload) : null;
            position += length;

            int? entropyDataLength = null;
            if (marker == JpegMarkers.Sos)
            {
                var scanEnd = FindScanEnd(data, position);
                entropyDataLength = scanEnd - position;
                position = scanEnd;
            }

            segments.Add(new JpegSegment(marker, name, offset, length, appIdentifier, entropyDataLength));
        }

        if (eoiOffset is null)
            issues.Add(new(JpegStructureIssueType.MissingEoi, data.Length, "O arquivo termina sem o marcador EOI (FF D9)."));

        var trailingStart = eoiOffset + 2;
        var trailingStartsWithJpeg = trailingStart is int start
            && data.Length - start >= 3
            && data[start] == 0xFF && data[start + 1] == JpegMarkers.Soi && data[start + 2] == 0xFF;

        return new JpegFileStructure(data.Length, segments, issues, eoiOffset)
        {
            TrailingDataStartsWithJpeg = trailingStartsWithJpeg
        };
    }

    // Avança pelos dados comprimidos de um scan até o próximo marcador de verdade. Dentro do scan,
    // FF 00 é um byte FF dos dados, FF D0–D7 são marcadores de restart que fazem parte do scan e
    // FF FF é enchimento antes de um marcador. Devolve a posição do FF do marcador seguinte, ou o
    // fim do arquivo se o scan não terminar.
    private static int FindScanEnd(ReadOnlySpan<byte> data, int position)
    {
        while (position < data.Length)
        {
            var next = data[position..].IndexOf((byte)0xFF);
            if (next < 0)
                return data.Length;

            position += next;
            if (position + 1 >= data.Length)
                return data.Length;

            var following = data[position + 1];

            if (following == 0x00 || JpegMarkers.IsRestart(following))
                position += 2;
            else if (following == 0xFF)
                position++;
            else
                return position;
        }

        return data.Length;
    }

    // Texto ASCII até o primeiro byte nulo, no início do conteúdo do APPn. Null quando não há
    // nulo dentro do limite ou quando o texto tem bytes não imprimíveis: nesse caso o segmento
    // não segue o formato usual e um texto inventado confundiria as regras.
    private static string? ReadAppIdentifier(ReadOnlySpan<byte> payload)
    {
        var window = payload[..Math.Min(payload.Length, MaxAppIdentifierLength + 1)];
        var terminator = window.IndexOf((byte)0x00);
        if (terminator <= 0)
            return null;

        var text = window[..terminator];
        foreach (var b in text)
        {
            if (b is < 0x20 or > 0x7E)
                return null;
        }

        return Encoding.ASCII.GetString(text);
    }
}
