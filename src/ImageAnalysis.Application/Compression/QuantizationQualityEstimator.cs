using ImageAnalysis.Application.Jpeg;

namespace ImageAnalysis.Application.Compression;

/// <summary>
/// Papel de uma tabela de quantização na imagem, pelos componentes do quadro que a usam.
/// </summary>
public enum QuantizationTableRole
{
    Luminance = 0,
    Chrominance = 1,

    // Não dá para saber: tabela compartilhada por luminância e croma, quadro com 2 ou 4
    // componentes (ex.: CMYK) ou imagem RGB sem transformação de cor (Adobe transform 0).
    Unknown = 2
}

/// <summary>
/// Qualidade da escala da libjpeg que melhor explica uma tabela de quantização.
/// </summary>
/// <param name="Quality">A maior qualidade, de 1 a 100, com o menor erro.</param>
/// <param name="ComparedWith">Tabela-base usada: luminância ou crominância.</param>
/// <param name="MeanAbsoluteError">Diferença média, em passos de quantização, entre os 64 valores.</param>
/// <param name="MaxAbsoluteError">Maior diferença entre dois valores na mesma posição.</param>
/// <param name="LowestEquivalentQuality">
/// A menor qualidade com o mesmo erro. Igual a Quality, exceto quando várias qualidades geram a
/// mesma tabela: na crominância, de 1 a 3 todos os valores chegam ao limite de 255.
/// </param>
public sealed record QualityEstimate(
    int Quality,
    QuantizationTableRole ComparedWith,
    double MeanAbsoluteError,
    int MaxAbsoluteError,
    int LowestEquivalentQuality)
{
    // A tabela é exatamente a que a libjpeg grava para essa qualidade.
    public bool IsExactMatch => MaxAbsoluteError == 0;
}

/// <summary>
/// Avaliação de uma tabela usada pelo quadro: quais componentes a usam, o papel dela e a
/// qualidade estimada.
/// </summary>
public sealed record QuantizationTableAssessment(
    QuantizationTable Table,
    QuantizationTableRole Role,
    IReadOnlyList<byte> ComponentIds,
    QualityEstimate Estimate);

/// <summary>
/// Estima a qualidade de compressão de um JPEG pelas tabelas de quantização, comparando cada uma
/// com as tabelas que a libjpeg gera para as qualidades de 1 a 100. Funções puras sobre a
/// estrutura lida pelo JpegStructureParser: não decodificam a imagem.
///
/// O resultado diz a qual qualidade da libjpeg a tabela mais se parece e com que erro. Erro zero
/// indica uma tabela da libjpeg; erro alto, uma tabela própria (câmeras, celulares, Photoshop).
/// A interpretação disso fica nas regras de achados (23.2).
/// </summary>
public static class QuantizationQualityEstimator
{
    // Adobe APP14 com transform 0: um quadro de 3 componentes é RGB, sem luminância nem croma.
    private const byte AdobeTransformNone = 0;

    /// <summary>
    /// Avalia as tabelas referenciadas pelo primeiro quadro, na ordem do primeiro componente que
    /// usa cada uma. Sem quadro, o resultado é vazio. Tabela referenciada e não definida no
    /// arquivo fica de fora: esse problema já é reportado pelas regras da estrutura JPEG. Quando o
    /// mesmo id é definido mais de uma vez, vale a última definição.
    /// </summary>
    public static IReadOnlyList<QuantizationTableAssessment> Assess(JpegStructure structure)
    {
        ArgumentNullException.ThrowIfNull(structure);

        if (structure.Frames.FirstOrDefault() is not { } frame)
            return [];

        var colorTransformed = IsYCbCr(structure, frame);

        return frame.Components
            .Select((component, index) => (component, Role: ComponentRole(frame, index, colorTransformed)))
            .GroupBy(entry => entry.component.QuantizationTableId)
            .Select(group => (
                Table: structure.QuantizationTables.LastOrDefault(t => t.Id == group.Key),
                Roles: group.Select(entry => entry.Role).Distinct().ToList(),
                ComponentIds: group.Select(entry => entry.component.Id).ToList()))
            .Where(entry => entry.Table is not null)
            .Select(entry =>
            {
                var role = entry.Roles.Count == 1 ? entry.Roles[0] : QuantizationTableRole.Unknown;
                return new QuantizationTableAssessment(entry.Table!, role, entry.ComponentIds, Estimate(entry.Table!, role));
            })
            .ToList();
    }

    /// <summary>
    /// Qualidade da libjpeg mais próxima da tabela. Com papel desconhecido, compara com as duas
    /// tabelas-base e fica com o menor erro. Em empate, vale a maior qualidade, e a menor com o
    /// mesmo erro fica em LowestEquivalentQuality.
    /// Numa tabela de 16 bits, os valores de referência não são limitados a 255.
    /// </summary>
    public static QualityEstimate Estimate(QuantizationTable table, QuantizationTableRole role)
    {
        ArgumentNullException.ThrowIfNull(table);

        if (!Enum.IsDefined(role))
            throw new ArgumentOutOfRangeException(nameof(role), role, "Papel da tabela inválido.");

        QuantizationTableRole[] candidates = role == QuantizationTableRole.Unknown
            ? [QuantizationTableRole.Luminance, QuantizationTableRole.Chrominance]
            : [role];

        var maxValue = table.Precision == QuantizationPrecision.SixteenBit
            ? StandardQuantizationTables.MaxExtendedValue
            : StandardQuantizationTables.MaxBaselineValue;

        QualityEstimate? best = null;
        foreach (var candidate in candidates)
        {
            for (var quality = StandardQuantizationTables.MaxQuality; quality >= StandardQuantizationTables.MinQuality; quality--)
            {
                var estimate = Compare(table, StandardQuantizationTables.Scaled(candidate, quality, maxValue), quality, candidate);
                if (best is null || estimate.MeanAbsoluteError < best.MeanAbsoluteError)
                    best = estimate;
                else if (estimate.MeanAbsoluteError == best.MeanAbsoluteError && estimate.ComparedWith == best.ComparedWith)
                    best = best with { LowestEquivalentQuality = quality };
            }
        }

        return best!;
    }

    private static QualityEstimate Compare(QuantizationTable table, int[] reference, int quality, QuantizationTableRole role)
    {
        long total = 0;
        var max = 0;
        for (var i = 0; i < QuantizationTable.CoefficientCount; i++)
        {
            var difference = Math.Abs(table.Coefficients[i] - reference[i]);
            total += difference;
            max = Math.Max(max, difference);
        }

        return new QualityEstimate(quality, role, (double)total / QuantizationTable.CoefficientCount, max, quality);
    }

    // Luminância e croma só existem em imagens YCbCr: 1 componente (tons de cinza, só
    // luminância) ou 3 componentes sem o Adobe APP14 declarando RGB.
    private static bool IsYCbCr(JpegStructure structure, JpegFrameHeader frame)
    {
        if (frame.Components.Count == 1)
            return true;

        if (frame.Components.Count != 3)
            return false;

        var adobe = structure.ApplicationSegments.Select(a => a.Adobe).OfType<AdobeHeader>().FirstOrDefault();
        return adobe is null || adobe.Transform != AdobeTransformNone;
    }

    private static QuantizationTableRole ComponentRole(JpegFrameHeader frame, int index, bool colorTransformed)
    {
        if (!colorTransformed)
            return QuantizationTableRole.Unknown;

        return index == 0 ? QuantizationTableRole.Luminance : QuantizationTableRole.Chrominance;
    }
}
