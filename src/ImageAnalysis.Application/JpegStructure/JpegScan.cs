namespace ImageAnalysis.Application.JpegStructure;

/// <summary>
/// Componente de um scan, com as tabelas Huffman (ou de condicionamento aritmético) que usa.
/// </summary>
public sealed record JpegScanComponent(byte ComponentId, byte DcTableId, byte AcTableId);

/// <summary>
/// Cabeçalho de um segmento SOS (T.81, B.2.3). Nos processos DCT, SpectralStart/End delimitam
/// os coeficientes do scan (0–63 no sequencial) e Approximation* os bits do refinamento
/// progressivo. No lossless, SpectralStart é o preditor e ApproximationLow a transformação de ponto.
/// </summary>
public sealed record JpegScanHeader(
    IReadOnlyList<JpegScanComponent> Components,
    int SpectralStart,
    int SpectralEnd,
    int ApproximationHigh,
    int ApproximationLow);

/// <summary>
/// Um scan do arquivo: o cabeçalho do SOS e o que o parser mediu nos dados comprimidos que vêm
/// depois dele. A comparação dos restarts com o esperado pelo SOF fica nas regras de achados.
/// </summary>
/// <param name="SegmentOffset">Posição do marcador SOS.</param>
/// <param name="Header">Cabeçalho lido; null quando o SOS está malformado.</param>
/// <param name="RestartInterval">
/// MCUs entre restarts em vigor no scan, pelo último DRI anterior; 0 sem DRI (restarts
/// desligados) e null quando o último DRI está malformado e o intervalo é desconhecido.
/// </param>
/// <param name="EntropyDataLength">Bytes de dados comprimidos depois do cabeçalho.</param>
/// <param name="RestartMarkerCount">Marcadores RSTn encontrados nos dados do scan.</param>
/// <param name="RestartSequenceBreakOffset">
/// Posição do primeiro RSTn fora da sequência RST0, RST1, …, RST7, RST0 (que recomeça em
/// cada scan); null quando a sequência está contínua.
/// </param>
public sealed record JpegScan(
    int SegmentOffset,
    JpegScanHeader? Header,
    int? RestartInterval,
    int EntropyDataLength,
    int RestartMarkerCount,
    int? RestartSequenceBreakOffset);
