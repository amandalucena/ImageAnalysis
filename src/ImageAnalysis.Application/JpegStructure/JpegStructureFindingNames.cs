namespace ImageAnalysis.Application.JpegStructure;

/// <summary>
/// Nomes estáveis dos achados do JpegStructureAnalyzer. São gravados em Finding.Name
/// e usados pelas regras do Evidence Aggregator (#43), então não devem mudar.
/// O texto exibido ao usuário fica na descrição do achado, não aqui.
/// </summary>
public static class JpegStructureFindingNames
{
    public const string MalformedStructure = "jpeg.malformed-structure";
    public const string InconsistentFrame = "jpeg.inconsistent-frame";
    public const string UnusualFrameType = "jpeg.unusual-frame-type";
    public const string MissingTables = "jpeg.missing-tables";
    public const string UnusualSegmentOrder = "jpeg.unusual-segment-order";
    public const string RestartMarkersMismatch = "jpeg.restart-markers-mismatch";
    public const string EmbeddedJpegAfterEoi = "jpeg.embedded-jpeg-after-eoi";
    public const string TrailingData = "jpeg.trailing-data";
}
