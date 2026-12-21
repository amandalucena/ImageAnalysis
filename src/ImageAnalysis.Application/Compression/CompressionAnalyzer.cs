using ImageAnalysis.Application.Jpeg;
using ImageAnalysis.Domain.Enums;
using ImageAnalysis.Domain.Interfaces;
using ImageAnalysis.Domain.ValueObjects;

namespace ImageAnalysis.Application.Compression;

/// <summary>
/// Entrada da regra de dupla compressão (nível 2).
/// </summary>
/// <param name="Assessment">Resultado do detector; null quando os coeficientes não foram lidos.</param>
/// <param name="UnavailableReason">Por que os coeficientes não foram lidos, quando Assessment é null.</param>
/// <param name="DecodeProblems">Problemas registrados pelo decodificador (dados corrompidos ou truncados).</param>
/// <param name="IsLuminance">
/// O componente analisado é a luminância de uma imagem YCbCr: só então a qualidade da primeira
/// compressão, estimada pela tabela de luminância da libjpeg, é relatada.
/// </param>
public sealed record CoefficientEvaluation(
    DoubleCompressionAssessment? Assessment,
    string? UnavailableReason,
    int DecodeProblems,
    bool IsLuminance)
{
    public static CoefficientEvaluation Unavailable(string reason) => new(null, reason, 0, false);
}

/// <summary>
/// Analisador de compressão JPEG (#23):
/// <list type="bullet">
/// <item>nível 1, as tabelas de quantização: qualidade estimada e tabelas que um codificador
/// comum não grava;</item>
/// <item>nível 2, os coeficientes DCT do primeiro componente: dupla compressão alinhada.</item>
/// </list>
/// Como todo IImageAnalyzer, não acessa o banco nem o metadata.json e não altera a Analysis
/// (CLAUDE.md 8.1). Um arquivo que o parser ou o decodificador não conseguem ler não lança
/// exceção: gera os achados possíveis, e o nível 2 fica não avaliável, com o motivo.
/// </summary>
public sealed class CompressionAnalyzer : IImageAnalyzer
{
    // Acima do limite de upload (20 MB), para não recusar um arquivo aceito; protege o Worker de
    // um arquivo maior gravado no storage por outro caminho.
    public const long MaxImageBytes = 32 * 1024 * 1024;

    private readonly IImageStorage _storage;

    public CompressionAnalyzer(IImageStorage storage)
    {
        _storage = storage;
    }

    public SourceFindingType Source => SourceFindingType.Compression;

    /// <summary>
    /// Uma imagem que não é JPEG devolve AnalyzerResult.Empty sem abrir o arquivo. A verificação
    /// de PNG que já foi JPEG é a #83.
    /// </summary>
    /// <exception cref="FileNotFoundException">A imagem original não está no storage.</exception>
    public async Task<AnalyzerResult> AnalyzeAsync(AnalyzerContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!string.Equals(context.Image.MimeType, JpegStructureAnalyzer.JpegMimeType, StringComparison.OrdinalIgnoreCase))
            return AnalyzerResult.Empty;

        var bytes = await ReadImageAsync(context.Image, cancellationToken);
        if (bytes is null)
            return CompressionFindingRules.Evaluate([], CoefficientEvaluation.Unavailable(
                $"O arquivo passa do limite de {MaxImageBytes / (1024 * 1024)} MB da análise de compressão."));

        cancellationToken.ThrowIfCancellationRequested();
        return Analyze(bytes);
    }

    /// <summary>
    /// Análise completa de um JPEG em memória. Pura: não lê arquivo nem storage.
    /// </summary>
    public static AnalyzerResult Analyze(ReadOnlySpan<byte> data)
    {
        var structure = JpegStructureParser.Parse(data);
        var assessments = QuantizationQualityEstimator.Assess(structure);

        return CompressionFindingRules.Evaluate(assessments, EvaluateCoefficients(data, structure, assessments));
    }

    /// <summary>
    /// Decodifica o primeiro componente (a luminância numa imagem YCbCr) e roda o detector de dupla
    /// compressão com a tabela de quantização desse componente.
    /// </summary>
    public static CoefficientEvaluation EvaluateCoefficients(
        ReadOnlySpan<byte> data, JpegStructure structure, IReadOnlyList<QuantizationTableAssessment> assessments)
    {
        ArgumentNullException.ThrowIfNull(structure);
        ArgumentNullException.ThrowIfNull(assessments);

        var layout = JpegCoefficientDecoder.Layout(structure);
        if (!layout.IsSupported)
            return CoefficientEvaluation.Unavailable(layout.UnsupportedReason!);

        var component = layout.Components[0];
        var table = assessments.FirstOrDefault(a => a.ComponentIds.Contains(component.Id));
        if (table is null)
            return CoefficientEvaluation.Unavailable(
                $"A tabela de quantização {component.QuantizationTableId}, usada pelo componente {component.Id}, não está definida no arquivo.");

        var histograms = new CoefficientHistograms(component.Index);
        var decoded = JpegCoefficientDecoder.Decode(data, structure, histograms);
        var steps = table.Table.Coefficients.Select(c => (int)c).ToArray();

        return new CoefficientEvaluation(
            DoubleCompressionDetector.Assess(histograms, steps),
            null,
            decoded.Problems.Count,
            table.Role == QuantizationTableRole.Luminance);
    }

    // O arquivo inteiro, ou null se passar de MaxImageBytes. Lê aos pedaços, sem confiar no
    // tamanho registrado.
    private async Task<byte[]?> ReadImageAsync(ImageFile image, CancellationToken cancellationToken)
    {
        if (image.SizeInBytes > MaxImageBytes)
            return null;

        await using var stream = await _storage.OpenReadAsync(image.StoragePath, cancellationToken);

        using var buffer = new MemoryStream((int)Math.Min(image.SizeInBytes, MaxImageBytes));
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxImageBytes)
                return null;

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
