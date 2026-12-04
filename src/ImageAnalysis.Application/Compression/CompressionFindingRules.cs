using System.Globalization;
using ImageAnalysis.Domain.Enums;
using ImageAnalysis.Domain.ValueObjects;

namespace ImageAnalysis.Application.Compression;

/// <summary>
/// Regras que transformam as medidas de compressão em achados. Funções puras sobre as avaliações
/// do QuantizationQualityEstimator: não leem arquivo, o que permite testá-las com tabelas montadas
/// à mão. Cada regra devolve null quando não há nada a relatar.
///
/// A tabela de quantização mostra só o último codificador que gravou o arquivo. Uma tabela da
/// libjpeg indica que o arquivo foi gravado por software, mas não que foi editado; uma tabela
/// própria não indica que ele veio de uma câmera (Photoshop e outros também usam tabelas
/// próprias). Por isso o perfil é registrado como fato (Neutral), e o cruzamento com os
/// metadados fica com o Evidence Aggregator (#43): este analisador não lê o metadata.json
/// (CLAUDE.md 8.1).
/// </summary>
public static class CompressionFindingRules
{
    /// <summary>
    /// Aplica todas as regras do nível 1 (tabelas de quantização) e junta os achados, em ordem fixa.
    /// </summary>
    public static AnalyzerResult Evaluate(IReadOnlyList<QuantizationTableAssessment> assessments)
    {
        ArgumentNullException.ThrowIfNull(assessments);

        AnalyzerFinding?[] findings =
        [
            QuantizationProfile(assessments),
            InconsistentQuantization(assessments)
        ];

        var found = findings.OfType<AnalyzerFinding>().ToArray();
        return found.Length == 0 ? AnalyzerResult.Empty : new AnalyzerResult(found);
    }

    /// <summary>
    /// Uma evidência por tabela usada pelo quadro: se ela é exatamente uma tabela da libjpeg, e em
    /// qual qualidade, ou a qualidade da libjpeg mais parecida e a diferença. Tabela toda de 1 é a
    /// qualidade máxima de qualquer codificador e não identifica a libjpeg. Tudo Low, Neutral.
    /// </summary>
    public static AnalyzerFinding? QuantizationProfile(IReadOnlyList<QuantizationTableAssessment> assessments)
    {
        ArgumentNullException.ThrowIfNull(assessments);

        if (assessments.Count == 0)
            return null;

        var evidences = assessments.Select(ProfileEvidence).ToList();

        return new AnalyzerFinding(
            CompressionFindingNames.QuantizationProfile,
            "Qualidade de compressão estimada pelas tabelas de quantização do arquivo.",
            evidences);
    }

    private static AnalyzerEvidence ProfileEvidence(QuantizationTableAssessment assessment)
    {
        var table = TableLabel(assessment);
        var estimate = assessment.Estimate;

        if (IsMaximumQuality(assessment))
            return Fact(
                CompressionEvidenceNames.MaximumQualityTable,
                $"{table} tem todos os passos iguais a 1, a qualidade máxima. Qualquer codificador grava essa " +
                "tabela na qualidade máxima, então ela não identifica o programa que salvou o arquivo.");

        if (estimate.IsExactMatch)
            return Fact(
                CompressionEvidenceNames.LibjpegQuantizationTable,
                $"{table} é exatamente a tabela que a libjpeg grava {Qualities(estimate)}. O arquivo foi salvo por " +
                "último por um programa da família libjpeg (por exemplo GIMP, Pillow, ImageMagick, navegadores e " +
                "serviços web), e não diretamente por uma câmera. Isso não indica edição: redimensionar, converter " +
                "ou reenviar a imagem produz o mesmo resultado.");

        return Fact(
            CompressionEvidenceNames.CustomQuantizationTable,
            $"{table} não é uma tabela da libjpeg. A mais parecida é a da qualidade {estimate.Quality}, com diferença " +
            $"média de {Number(estimate.MeanAbsoluteError)} e máxima de {estimate.MaxAbsoluteError} passo(s). Tabelas " +
            "próprias são usadas por câmeras, celulares, Photoshop e outros codificadores; isso não indica a origem " +
            "da imagem.");
    }

    /// <summary>
    /// Tabelas que um codificador comum não grava juntas:
    /// <list type="bullet">
    /// <item>Luminância e croma exatas da libjpeg em qualidades diferentes. A libjpeg usa a mesma
    /// qualidade nas duas, salvo configuração explícita (cjpeg -quality N,M): Low, Neutral.</item>
    /// <item>Uma tabela exata da libjpeg e a outra própria. A libjpeg só grava tabelas próprias sob
    /// configuração explícita, e outros codificadores não reproduzem a tabela dela por acaso: Low,
    /// Neutral.</item>
    /// <item>Passo zero, proibido pela norma (T.81, B.2.4.1), que nenhum codificador grava: Low, a
    /// favor de manipulação.</item>
    /// </list>
    /// Tabelas toda de 1 não contam nas duas primeiras: qualquer codificador as grava.
    /// </summary>
    public static AnalyzerFinding? InconsistentQuantization(IReadOnlyList<QuantizationTableAssessment> assessments)
    {
        ArgumentNullException.ThrowIfNull(assessments);

        var evidences = new List<AnalyzerEvidence>();

        var luminance = Identifying(assessments, QuantizationTableRole.Luminance);
        var chrominance = Identifying(assessments, QuantizationTableRole.Chrominance);

        if (luminance is not null && chrominance is not null)
        {
            var (luma, chroma) = (luminance.Estimate, chrominance.Estimate);

            if (luma.IsExactMatch && chroma.IsExactMatch && !QualitiesOverlap(luma, chroma))
                evidences.Add(Fact(
                    CompressionEvidenceNames.MixedLibjpegQualities,
                    $"A tabela de luminância é a da libjpeg {Qualities(luma)}, e a de croma {Qualities(chroma)}. " +
                    "A libjpeg usa a mesma qualidade nas duas, a menos que quem salvou configure qualidades " +
                    "separadas, o que é raro."));
            else if (luma.IsExactMatch != chroma.IsExactMatch)
            {
                var (exact, custom) = luma.IsExactMatch ? ("luminância", "croma") : ("croma", "luminância");
                evidences.Add(Fact(
                    CompressionEvidenceNames.PartialLibjpegTables,
                    $"A tabela de {exact} é exatamente uma tabela da libjpeg, mas a de {custom} não é. Os codificadores " +
                    "comuns gravam as duas do mesmo jeito: ou as da libjpeg, ou tabelas próprias."));
            }
        }

        foreach (var assessment in assessments)
        {
            var zeros = assessment.Table.Coefficients.Count(c => c == 0);
            if (zeros > 0)
                evidences.Add(new AnalyzerEvidence(
                    CompressionEvidenceNames.ZeroQuantizationStep,
                    $"{TableLabel(assessment)} tem passo zero em {zeros} posição(ões). A norma JPEG proíbe esse valor, " +
                    "e nenhum codificador o grava: a tabela foi escrita à mão ou alterada no arquivo.",
                    EvidenceStrength.Low,
                    EvidenceDirection.SupportsManipulation));
        }

        if (evidences.Count == 0)
            return null;

        return new AnalyzerFinding(
            CompressionFindingNames.InconsistentQuantization,
            "As tabelas de quantização não são as que um codificador comum grava.",
            evidences);
    }

    // Avaliação com o papel informado cuja tabela identifica o codificador (não é toda de 1).
    // Com mais de uma tabela no mesmo papel (ex.: Cb e Cr com tabelas diferentes), vale a primeira.
    private static QuantizationTableAssessment? Identifying(
        IReadOnlyList<QuantizationTableAssessment> assessments, QuantizationTableRole role) =>
        assessments.FirstOrDefault(a => a.Role == role && !IsMaximumQuality(a));

    private static bool IsMaximumQuality(QuantizationTableAssessment assessment) =>
        assessment.Table.Coefficients.All(c => c == 1);

    private static bool QualitiesOverlap(QualityEstimate a, QualityEstimate b) =>
        a.LowestEquivalentQuality <= b.Quality && b.LowestEquivalentQuality <= a.Quality;

    private static string Qualities(QualityEstimate estimate) =>
        estimate.LowestEquivalentQuality == estimate.Quality
            ? $"na qualidade {estimate.Quality}"
            : $"nas qualidades {estimate.LowestEquivalentQuality} a {estimate.Quality}, que geram a mesma tabela";

    private static string TableLabel(QuantizationTableAssessment assessment)
    {
        var components = assessment.ComponentIds.Count == 1
            ? $"componente {assessment.ComponentIds[0]}"
            : $"componentes {string.Join(", ", assessment.ComponentIds)}";

        var role = assessment.Role switch
        {
            QuantizationTableRole.Luminance => "de luminância",
            QuantizationTableRole.Chrominance => "de croma",
            _ => "de quantização"
        };

        return $"A tabela {role} {assessment.Table.Id} ({components})";
    }

    // Vírgula decimal fixa: a descrição não deve depender da cultura do servidor.
    private static readonly NumberFormatInfo DecimalComma = new() { NumberDecimalSeparator = "," };

    private static string Number(double value) => value.ToString("0.0", DecimalComma);

    private static AnalyzerEvidence Fact(string name, string description) =>
        new(name, description, EvidenceStrength.Low, EvidenceDirection.Neutral);
}
