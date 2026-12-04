using ImageAnalysis.Application.Jpeg;

namespace ImageAnalysis.Application.Compression;

/// <summary>
/// Histogramas do valor absoluto dos coeficientes quantizados de um componente, uma frequência por
/// histograma. Recebe os blocos do JpegCoefficientDecoder sem guardá-los: ocupa poucos KB mesmo
/// numa imagem grande. Também aceita blocos avulsos (Add), para que o mapa local (#82) monte um
/// histograma por janela.
/// </summary>
public sealed class CoefficientHistograms : IJpegBlockVisitor
{
    // Valores absolutos acima disso só são contados em Overflow: o detector usa os menores.
    public const int MaxMagnitude = 64;

    // As 14 primeiras frequências AC na ordem zigue-zague: as de mais baixa frequência, onde os
    // passos de quantização são menores e os histogramas têm mais valores diferentes de zero.
    public static IReadOnlyList<int> DefaultPositions { get; } =
        Enumerable.Range(1, 14).Select(k => (int)JpegSegmentDecoder.ZigzagToNatural[k]).ToArray();

    private readonly long[][] _counts;
    private readonly long[] _overflow;

    /// <param name="componentIndex">Componente acumulado (0 = luminância numa imagem YCbCr).</param>
    /// <param name="positions">Posições na ordem natural (0–63); por padrão, DefaultPositions.</param>
    public CoefficientHistograms(int componentIndex, IReadOnlyList<int>? positions = null)
    {
        positions ??= DefaultPositions;
        if (positions.Count == 0 || positions.Any(p => p is < 0 or > 63))
            throw new ArgumentException("As posições devem estar entre 0 e 63.", nameof(positions));

        ComponentIndex = componentIndex;
        Positions = positions.ToArray();
        _counts = Positions.Select(_ => new long[MaxMagnitude + 1]).ToArray();
        _overflow = new long[Positions.Count];
    }

    public int ComponentIndex { get; }

    public IReadOnlyList<int> Positions { get; }

    public long BlockCount { get; private set; }

    // Quantos coeficientes da frequência (índice em Positions) têm o valor absoluto informado.
    public long Count(int positionIndex, int magnitude) => _counts[positionIndex][magnitude];

    public long Overflow(int positionIndex) => _overflow[positionIndex];

    public void Visit(int componentIndex, int blockRow, int blockColumn, ReadOnlySpan<short> coefficients)
    {
        if (componentIndex == ComponentIndex)
            Add(coefficients);
    }

    public void Add(ReadOnlySpan<short> coefficients)
    {
        if (coefficients.Length != 64)
            throw new ArgumentException("Um bloco tem 64 coeficientes.", nameof(coefficients));

        BlockCount++;
        for (var i = 0; i < Positions.Count; i++)
        {
            var magnitude = Math.Abs((int)coefficients[Positions[i]]);
            if (magnitude <= MaxMagnitude)
                _counts[i][magnitude]++;
            else
                _overflow[i]++;
        }
    }
}
