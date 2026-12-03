namespace ImageAnalysis.Application.JpegStructure;

/// <summary>
/// Nomes estáveis das evidências dos achados de estrutura JPEG (ver JpegStructureFindingNames).
/// </summary>
public static class JpegStructureEvidenceNames
{
    // jpeg.malformed-structure: um por tipo de problema registrado pelo parser.
    public const string MissingEoi = "missing-eoi";
    public const string TruncatedSegment = "truncated-segment";
    public const string InvalidSegmentLength = "invalid-segment-length";
    public const string UnexpectedData = "unexpected-data";
    public const string UnexpectedMarker = "unexpected-marker";
    public const string InvalidSegmentContent = "invalid-segment-content";
    public const string ParseLimitExceeded = "parse-limit-exceeded";

    // jpeg.inconsistent-frame
    public const string MultipleFrames = "multiple-frames";
    public const string FrameMissing = "frame-missing";
    public const string ScanMissing = "scan-missing";
    public const string ScanComponentNotInFrame = "scan-component-not-in-frame";

    // jpeg.unusual-frame-type
    public const string ArithmeticCoding = "arithmetic-coding";
    public const string LosslessProcess = "lossless-process";
    public const string HierarchicalFrame = "hierarchical-frame";

    // jpeg.missing-tables
    public const string QuantizationTablesMissing = "quantization-tables-missing";
    public const string HuffmanTablesMissing = "huffman-tables-missing";

    // jpeg.unusual-segment-order
    public const string TablesAfterScan = "tables-after-scan";
    public const string AppAfterFrame = "app-after-frame";
    public const string JfifNotFirst = "jfif-not-first";

    // jpeg.restart-markers-mismatch
    public const string RestartCountMismatch = "restart-count-mismatch";
    public const string RestartSequenceBreak = "restart-sequence-break";
    public const string RestartMarkersWithoutInterval = "restart-markers-without-interval";

    // jpeg.embedded-jpeg-after-eoi / jpeg.trailing-data
    public const string EmbeddedJpeg = "embedded-jpeg";
    public const string UnknownTrailingData = "unknown-trailing-data";
    public const string TrailingPadding = "trailing-padding";
}
