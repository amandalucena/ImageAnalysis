namespace ImageAnalysis.Application.Compression;

/// <summary>
/// Nomes estáveis dos achados do CompressionAnalyzer. São gravados em Finding.Name e usados pelas
/// regras do Evidence Aggregator (#43), então não devem mudar. O texto exibido ao usuário fica na
/// descrição do achado, não aqui.
/// </summary>
public static class CompressionFindingNames
{
    public const string QuantizationProfile = "compression.quantization-profile";
    public const string InconsistentQuantization = "compression.inconsistent-quantization";
    public const string DoubleCompression = "compression.double-compression";
}

/// <summary>
/// Nomes estáveis das evidências dos achados de compressão (ver CompressionFindingNames).
/// </summary>
public static class CompressionEvidenceNames
{
    // compression.quantization-profile: uma por tabela usada pelo quadro.
    public const string LibjpegQuantizationTable = "libjpeg-quantization-table";
    public const string CustomQuantizationTable = "custom-quantization-table";
    public const string MaximumQualityTable = "maximum-quality-table";

    // compression.inconsistent-quantization
    public const string MixedLibjpegQualities = "mixed-libjpeg-qualities";
    public const string PartialLibjpegTables = "partial-libjpeg-tables";
    public const string ZeroQuantizationStep = "zero-quantization-step";

    // compression.double-compression: exatamente uma das três.
    public const string DoubleCompressionDetected = "double-compression-detected";
    public const string DoubleCompressionNotDetected = "double-compression-not-detected";
    public const string DoubleCompressionNotEvaluable = "double-compression-not-evaluable";
}
