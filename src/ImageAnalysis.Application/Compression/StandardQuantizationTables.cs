namespace ImageAnalysis.Application.Compression;

/// <summary>
/// Tabelas de quantização de referência do Anexo K da T.81 (tabelas K.1 e K.2), na ordem natural
/// (linha a linha do bloco 8×8), e a escala por qualidade da libjpeg (jcparam.c). Juntas, elas
/// geram as tabelas que a libjpeg e os seus derivados (Pillow, GIMP, ImageMagick, navegadores e
/// boa parte dos serviços web) gravam para cada qualidade de 1 a 100.
/// </summary>
public static class StandardQuantizationTables
{
    public const int MinQuality = 1;
    public const int MaxQuality = 100;

    // Maior valor de uma tabela de 8 bits. A libjpeg limita a ele por padrão (force_baseline).
    public const int MaxBaselineValue = 255;

    // Maior valor que a libjpeg grava numa tabela de 16 bits.
    public const int MaxExtendedValue = 32767;

    public static IReadOnlyList<int> Luminance { get; } =
    [
        16, 11, 10, 16, 24, 40, 51, 61,
        12, 12, 14, 19, 26, 58, 60, 55,
        14, 13, 16, 24, 40, 57, 69, 56,
        14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77,
        24, 35, 55, 64, 81, 104, 113, 92,
        49, 64, 78, 87, 103, 121, 120, 101,
        72, 92, 95, 98, 112, 100, 103, 99
    ];

    public static IReadOnlyList<int> Chrominance { get; } =
    [
        17, 18, 24, 47, 99, 99, 99, 99,
        18, 21, 26, 66, 99, 99, 99, 99,
        24, 26, 56, 99, 99, 99, 99, 99,
        47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99
    ];

    public static IReadOnlyList<int> Base(QuantizationTableRole role) => role switch
    {
        QuantizationTableRole.Luminance => Luminance,
        QuantizationTableRole.Chrominance => Chrominance,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Só luminância e crominância têm tabela de referência.")
    };

    /// <summary>
    /// Fator de escala da libjpeg (jpeg_quality_scaling), em porcentagem da tabela-base:
    /// 5000 / q abaixo de 50 e 200 − 2q a partir de 50.
    /// </summary>
    public static int ScaleFactor(int quality)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, MinQuality);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, MaxQuality);

        return quality < 50 ? 5000 / quality : 200 - quality * 2;
    }

    /// <summary>
    /// Tabela que a libjpeg grava para a qualidade e o papel informados (jpeg_add_quant_table):
    /// cada valor da base escalado e arredondado, no mínimo 1 e no máximo maxValue.
    /// </summary>
    public static int[] Scaled(QuantizationTableRole role, int quality, int maxValue = MaxBaselineValue)
    {
        var scale = ScaleFactor(quality);

        return Base(role)
            .Select(value => (int)Math.Clamp(((long)value * scale + 50) / 100, 1, maxValue))
            .ToArray();
    }
}
