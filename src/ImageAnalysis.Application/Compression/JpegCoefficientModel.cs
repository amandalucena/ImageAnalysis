namespace ImageAnalysis.Application.Compression;

/// <summary>
/// Recebe os blocos decodificados pelo JpegCoefficientDecoder, um de cada vez. Quem implementa
/// decide o que guardar: a grade inteira de um componente (JpegCoefficientGrid), só histogramas
/// (23.4) ou estatísticas por janela (#82), sem que o decodificador precise manter a imagem toda
/// na memória.
/// </summary>
public interface IJpegBlockVisitor
{
    /// <param name="componentIndex">Posição do componente no quadro (0 = primeiro, a luminância numa imagem YCbCr).</param>
    /// <param name="blockRow">Linha do bloco na grade do componente.</param>
    /// <param name="blockColumn">Coluna do bloco na grade do componente.</param>
    /// <param name="coefficients">
    /// Os 64 coeficientes quantizados, na ordem natural (linha a linha do bloco 8×8; o primeiro é o
    /// DC). Só valem durante a chamada: o decodificador reaproveita o buffer.
    /// </param>
    void Visit(int componentIndex, int blockRow, int blockColumn, ReadOnlySpan<short> coefficients);
}

public enum JpegCoefficientDecodeStatus
{
    // Todos os scans foram decodificados sem problemas.
    Complete = 0,

    // Parte dos blocos foi decodificada; Problems diz onde a decodificação parou.
    Partial = 1,

    // O arquivo não é do tipo que o decodificador lê (ver UnsupportedReason); nenhum bloco foi lido.
    Unsupported = 2
}

/// <summary>
/// Geometria de um componente: a grade de blocos 8×8 que cobre a imagem nele.
/// </summary>
/// <param name="Index">Posição no quadro.</param>
/// <param name="Id">Identificador do componente, referenciado pelos scans.</param>
/// <param name="BlocksPerLine">Blocos por linha, sem os blocos de enchimento do fim do MCU.</param>
/// <param name="BlocksPerColumn">Linhas de blocos, sem os blocos de enchimento.</param>
public sealed record JpegCoefficientComponent(
    int Index,
    byte Id,
    int HorizontalSampling,
    int VerticalSampling,
    byte QuantizationTableId,
    int BlocksPerLine,
    int BlocksPerColumn)
{
    public long BlockCount => (long)BlocksPerLine * BlocksPerColumn;
}

/// <summary>
/// Problema nos dados comprimidos, com a posição no arquivo. A descrição é do decodificador e não
/// traz bytes do arquivo.
/// </summary>
public sealed record JpegCoefficientProblem(long Offset, string Description);

/// <summary>
/// Como os componentes de uma imagem se dispõem em blocos, ou por que o decodificador não a lê.
/// </summary>
public sealed record JpegCoefficientLayout(IReadOnlyList<JpegCoefficientComponent> Components, string? UnsupportedReason)
{
    public bool IsSupported => UnsupportedReason is null;
}

/// <summary>
/// Resultado da decodificação: os blocos em si foram entregues ao IJpegBlockVisitor.
/// </summary>
public sealed record JpegCoefficientDecodeResult(
    JpegCoefficientDecodeStatus Status,
    JpegCoefficientLayout Layout,
    long DecodedBlocks,
    IReadOnlyList<JpegCoefficientProblem> Problems)
{
    public string? UnsupportedReason => Layout.UnsupportedReason;
}

/// <summary>
/// Guarda todos os blocos de um componente. Para o detector de dupla compressão (23.4) e para os
/// testes; quem só precisa de estatísticas deve implementar o próprio IJpegBlockVisitor, sem
/// alocar a grade.
/// </summary>
public sealed class JpegCoefficientGrid : IJpegBlockVisitor
{
    private readonly short[] _coefficients;
    private readonly bool[] _decoded;

    public JpegCoefficientGrid(JpegCoefficientComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);

        Component = component;
        _coefficients = new short[checked((int)component.BlockCount * 64)];
        _decoded = new bool[component.BlockCount];
    }

    public JpegCoefficientComponent Component { get; }

    public long DecodedBlockCount { get; private set; }

    public bool IsDecoded(int blockRow, int blockColumn) => _decoded[Index(blockRow, blockColumn)];

    // Os 64 coeficientes quantizados do bloco, na ordem natural; zeros se o bloco não foi decodificado.
    public ReadOnlySpan<short> Block(int blockRow, int blockColumn) =>
        _coefficients.AsSpan(Index(blockRow, blockColumn) * 64, 64);

    public void Visit(int componentIndex, int blockRow, int blockColumn, ReadOnlySpan<short> coefficients)
    {
        if (componentIndex != Component.Index)
            return;

        var index = Index(blockRow, blockColumn);
        coefficients.CopyTo(_coefficients.AsSpan(index * 64, 64));

        if (!_decoded[index])
        {
            _decoded[index] = true;
            DecodedBlockCount++;
        }
    }

    private int Index(int blockRow, int blockColumn)
    {
        if ((uint)blockRow >= (uint)Component.BlocksPerColumn || (uint)blockColumn >= (uint)Component.BlocksPerLine)
            throw new ArgumentOutOfRangeException(nameof(blockRow), "O bloco está fora da grade do componente.");

        return blockRow * Component.BlocksPerLine + blockColumn;
    }
}
