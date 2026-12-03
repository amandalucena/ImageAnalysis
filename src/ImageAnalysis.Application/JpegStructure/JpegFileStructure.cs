namespace ImageAnalysis.Application.JpegStructure;

/// <summary>
/// Um segmento do arquivo, na ordem em que aparece.
/// </summary>
/// <param name="Marker">Código do marcador (o xx de FF xx).</param>
/// <param name="Name">Nome do marcador segundo a norma (SOI, APP1, DQT, SOF0...).</param>
/// <param name="Offset">Posição do byte FF que antecede o código do marcador.</param>
/// <param name="Length">
/// Valor do campo de tamanho, que inclui os 2 bytes do próprio campo e exclui o marcador.
/// Zero nos marcadores sem tamanho (SOI, EOI, RSTn, TEM).
/// </param>
/// <param name="AppIdentifier">
/// Nos APPn, o texto que identifica o conteúdo (ex.: "JFIF", "Exif", "Adobe",
/// "http://ns.adobe.com/xap/1.0/"); null nos demais ou quando não há texto legível.
/// </param>
/// <param name="EntropyDataLength">
/// No SOS, quantidade de bytes de dados comprimidos depois do cabeçalho do scan, até o próximo
/// marcador (incluindo bytes escapados FF 00 e marcadores RSTn). Null nos demais.
/// </param>
public sealed record JpegSegment(
    byte Marker,
    string Name,
    int Offset,
    int Length,
    string? AppIdentifier = null,
    int? EntropyDataLength = null)
{
    // O conteúdo começa depois do marcador (2 bytes) e do campo de tamanho (2 bytes).
    public int PayloadOffset => Offset + 4;

    public int PayloadLength => Length > 2 ? Length - 2 : 0;
}

public enum JpegStructureIssueType
{
    // O arquivo não começa com FF D8: não é um JPEG, e nada mais é lido.
    MissingSoi = 0,

    // O arquivo acabou sem o marcador EOI (FF D9).
    MissingEoi = 1,

    // Um segmento declara mais bytes do que restam no arquivo, ou o arquivo acaba no meio dele.
    TruncatedSegment = 2,

    // Campo de tamanho menor que 2, o que é impossível: a leitura não tem como continuar.
    InvalidSegmentLength = 3,

    // Bytes entre segmentos que não começam um marcador; a leitura pula até o próximo FF.
    UnexpectedData = 4,

    // Marcador válido fora do lugar: SOI repetido, RSTn fora de um scan, FF 00 fora de um scan.
    UnexpectedMarker = 5,

    // Limite de segmentos ou de problemas atingido; o restante do arquivo não foi lido.
    LimitExceeded = 6,

    // Conteúdo de um SOF, SOS, DRI, DQT ou DHT fora da norma: tamanho incompatível com o que o próprio
    // segmento declara ou valores fora do permitido. A leitura dos segmentos continua.
    InvalidSegmentContent = 7
}

/// <summary>
/// Problema na estrutura do arquivo, com a posição em que foi encontrado.
/// </summary>
public sealed record JpegStructureIssue(JpegStructureIssueType Type, int Offset, string Description);

/// <summary>
/// Estrutura de segmentos de um arquivo JPEG, como o JpegStructureParser a leu. Um arquivo
/// malformado não impede a leitura: a estrutura traz os segmentos até onde foi possível ler e
/// os problemas encontrados. A interpretação desses dados fica nas regras de achados.
/// </summary>
public sealed record JpegFileStructure
{
    public int FileLength { get; }
    public IReadOnlyList<JpegSegment> Segments { get; }
    public IReadOnlyList<JpegStructureIssue> Issues { get; }

    // Posição do EOI que encerra a imagem; null se o arquivo não tem EOI.
    public int? EoiOffset { get; }

    public JpegFileStructure(int fileLength, IEnumerable<JpegSegment> segments, IEnumerable<JpegStructureIssue> issues, int? eoiOffset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fileLength);
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(issues);

        FileLength = fileLength;
        Segments = segments.ToArray();
        Issues = issues.ToArray();
        EoiOffset = eoiOffset;
    }

    public bool HasSoi => Segments.Count > 0 && Segments[0].Marker == JpegMarkers.Soi;

    public bool HasEoi => EoiOffset is not null;

    // Bytes depois do EOI. Zero quando não há EOI: sem fim de imagem, não há como separar
    // dados anexados de dados da própria imagem.
    public int TrailingDataLength => EoiOffset is int eoi ? FileLength - (eoi + 2) : 0;

    public int? TrailingDataOffset => TrailingDataLength > 0 ? EoiOffset + 2 : null;

    // Os dados depois do EOI começam com a assinatura de outro JPEG (FF D8 FF), como em
    // miniaturas MPF, motion photos ou imagens concatenadas.
    public bool TrailingDataStartsWithJpeg { get; init; }

    // Os dados depois do EOI são só bytes 00 ou só bytes FF: enchimento que alguns codificadores
    // e gravadores de MPF deixam no fim do arquivo, sem conteúdo.
    public bool TrailingDataIsPadding { get; init; }

    // Cabeçalhos SOF legíveis, na ordem do arquivo. Um JPEG comum tem exatamente um.
    public IReadOnlyList<JpegFrameHeader> Frames { get; init; } = [];

    // Um item por SOS, inclusive os de cabeçalho malformado (Header nulo).
    public IReadOnlyList<JpegScan> Scans { get; init; } = [];

    // Todas as definições de tabelas, na ordem do arquivo, inclusive redefinições do mesmo id.
    public IReadOnlyList<JpegQuantizationTable> QuantizationTables { get; init; } = [];

    public IReadOnlyList<JpegHuffmanTable> HuffmanTables { get; init; } = [];

    public JpegFrameHeader? Frame => Frames.Count > 0 ? Frames[0] : null;
}
