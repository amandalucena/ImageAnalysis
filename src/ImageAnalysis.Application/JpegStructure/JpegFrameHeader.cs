namespace ImageAnalysis.Application.JpegStructure;

/// <summary>
/// Processo de codificação declarado pelo SOF (ITU-T T.81, tabela B.1).
/// </summary>
public enum JpegCodingProcess
{
    // SOF0: DCT sequencial, 8 bits, até 2 tabelas Huffman de cada classe. O mais comum.
    Baseline = 0,

    // SOF1/SOF9 (e SOF5/SOF13 diferenciais): DCT sequencial, 8 ou 12 bits, até 4 tabelas
    // de cada classe e quantização de 16 bits.
    ExtendedSequential = 1,

    // SOF2/SOF10 (e SOF6/SOF14): DCT em vários scans que refinam a imagem.
    Progressive = 2,

    // SOF3/SOF11 (e SOF7/SOF15): predição sem DCT e sem quantização; reconstrução exata.
    Lossless = 3
}

public enum JpegEntropyCoding
{
    Huffman = 0,
    Arithmetic = 1
}

/// <summary>
/// Relação entre a amostragem da luminância e a do croma, nos quadros de 3 componentes.
/// </summary>
public enum JpegChromaSubsampling
{
    // Um componente (tons de cinza) ou 4 (CMYK/YCCK): não há croma para comparar.
    NotApplicable = 0,

    S444 = 1,
    S422 = 2,
    S420 = 3,
    S440 = 4,
    S411 = 5,

    // Combinação fora das usuais (ex.: croma com fatores diferentes entre si).
    Other = 6
}

/// <summary>
/// Componente declarado no SOF.
/// </summary>
/// <param name="Id">Identificador do componente, referenciado pelos scans.</param>
/// <param name="HorizontalSampling">Fator H, de 1 a 4 numa imagem válida.</param>
/// <param name="VerticalSampling">Fator V, de 1 a 4 numa imagem válida.</param>
/// <param name="QuantizationTableId">Tabela DQT usada pelo componente, de 0 a 3.</param>
public sealed record JpegFrameComponent(byte Id, int HorizontalSampling, int VerticalSampling, byte QuantizationTableId);

/// <summary>
/// Conteúdo de um segmento SOF: processo, precisão, dimensões e componentes. Os valores são os
/// gravados no arquivo, mesmo fora do permitido pela norma (o problema vai para a estrutura);
/// os cálculos de geometria tratam fatores inválidos como 1 para não dividir por zero.
/// </summary>
public sealed record JpegFrameHeader
{
    public int SegmentOffset { get; }
    public byte Marker { get; }
    public JpegCodingProcess Process { get; }
    public JpegEntropyCoding Coding { get; }

    // Quadro de um JPEG hierárquico (SOF5–7, SOF13–15). Praticamente extinto.
    public bool IsDifferential { get; }

    // Bits por amostra: 8 no baseline; 8 ou 12 no estendido e no progressivo; 2 a 16 no lossless.
    public int Precision { get; }

    // Zero quando a altura é definida depois, num segmento DNL; nesse caso as contagens
    // verticais ficam nulas.
    public int Height { get; }

    public int Width { get; }
    public IReadOnlyList<JpegFrameComponent> Components { get; }

    public JpegFrameHeader(int segmentOffset, byte marker, int precision, int height, int width, IEnumerable<JpegFrameComponent> components)
    {
        ArgumentNullException.ThrowIfNull(components);
        if (!JpegMarkers.IsStartOfFrame(marker))
            throw new ArgumentOutOfRangeException(nameof(marker), marker, "O marcador não é um SOF.");

        SegmentOffset = segmentOffset;
        Marker = marker;
        Precision = precision;
        Height = height;
        Width = width;
        Components = components.ToArray();

        // Os 4 bits baixos do código: bit 2 = diferencial, bit 3 = aritmética e os 2 bits
        // baixos = processo (0 só ocorre no SOF0; C4, C8 e CC não são quadros).
        var n = marker & 0x0F;
        IsDifferential = (n & 0x04) != 0;
        Coding = (n & 0x08) != 0 ? JpegEntropyCoding.Arithmetic : JpegEntropyCoding.Huffman;
        Process = (n & 0x03) switch
        {
            0 => JpegCodingProcess.Baseline,
            1 => JpegCodingProcess.ExtendedSequential,
            2 => JpegCodingProcess.Progressive,
            _ => JpegCodingProcess.Lossless
        };
    }

    public int MaxHorizontalSampling => Components.Count == 0 ? 1 : Components.Max(c => Factor(c.HorizontalSampling));

    public int MaxVerticalSampling => Components.Count == 0 ? 1 : Components.Max(c => Factor(c.VerticalSampling));

    // Unidade de dados: bloco de 8×8 nos processos DCT; uma amostra no lossless.
    public int DataUnitSize => Process == JpegCodingProcess.Lossless ? 1 : 8;

    // Com um único componente o scan não é intercalado e o MCU é uma unidade de dados, qualquer
    // que seja o fator declarado (T.81, A.2.2). Com mais de um, o MCU cobre Hmax × Vmax unidades.
    public int McuWidth => Components.Count == 1 ? DataUnitSize : DataUnitSize * MaxHorizontalSampling;

    public int McuHeight => Components.Count == 1 ? DataUnitSize : DataUnitSize * MaxVerticalSampling;

    public int McusPerLine => CeilDiv(Width, McuWidth);

    public int? McuRows => Height == 0 ? null : CeilDiv(Height, McuHeight);

    // MCUs de um scan com todos os componentes do quadro (o caso do baseline).
    public long? McuCount => McuRows is int rows ? (long)McusPerLine * rows : null;

    /// <summary>
    /// Grade de unidades de dados de um componente, que é o MCU de um scan não intercalado com
    /// só esse componente (ex.: os scans AC de um progressivo). As dimensões do componente
    /// são as da imagem reduzidas pela razão entre o seu fator e o máximo (T.81, A.1.1).
    /// </summary>
    public (int PerLine, int? Rows) GetComponentDataUnitGrid(JpegFrameComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);

        var componentWidth = CeilDiv(Width * Factor(component.HorizontalSampling), MaxHorizontalSampling);
        var perLine = CeilDiv(componentWidth, DataUnitSize);

        if (Height == 0)
            return (perLine, null);

        var componentHeight = CeilDiv(Height * Factor(component.VerticalSampling), MaxVerticalSampling);
        return (perLine, CeilDiv(componentHeight, DataUnitSize));
    }

    public JpegChromaSubsampling ChromaSubsampling
    {
        get
        {
            if (Components.Count != 3)
                return JpegChromaSubsampling.NotApplicable;

            var (luma, cb, cr) = (Components[0], Components[1], Components[2]);
            if (cb.HorizontalSampling != cr.HorizontalSampling || cb.VerticalSampling != cr.VerticalSampling)
                return JpegChromaSubsampling.Other;

            var (h, v) = (Factor(cb.HorizontalSampling), Factor(cb.VerticalSampling));
            if (Factor(luma.HorizontalSampling) % h != 0 || Factor(luma.VerticalSampling) % v != 0)
                return JpegChromaSubsampling.Other;

            return (Factor(luma.HorizontalSampling) / h, Factor(luma.VerticalSampling) / v) switch
            {
                (1, 1) => JpegChromaSubsampling.S444,
                (2, 1) => JpegChromaSubsampling.S422,
                (2, 2) => JpegChromaSubsampling.S420,
                (1, 2) => JpegChromaSubsampling.S440,
                (4, 1) => JpegChromaSubsampling.S411,
                _ => JpegChromaSubsampling.Other
            };
        }
    }

    private static int Factor(int value) => value < 1 ? 1 : value;

    private static int CeilDiv(int value, int divisor) => value <= 0 ? 0 : (int)(((long)value + divisor - 1) / divisor);
}
