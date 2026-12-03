using ImageAnalysis.Domain.Enums;
using ImageAnalysis.Domain.ValueObjects;

namespace ImageAnalysis.Application.JpegStructure;

/// <summary>
/// Regras que transformam a estrutura lida pelo JpegStructureParser em achados. Funções puras:
/// não leem arquivo, o que permite testá-las com JPEGs sintéticos. Cada regra devolve null
/// quando não há nada a relatar.
///
/// A força é conservadora: um arquivo malformado ou incomum indica que ele não saiu de um
/// codificador comum, mas corrupção na transferência e codificadores pouco usados explicam a
/// maior parte desses casos. Nenhuma evidência daqui é High; quem cruza estes achados com os de
/// outros analisadores é o Evidence Aggregator (#43).
/// </summary>
public static class JpegStructureFindingRules
{
    /// <summary>
    /// Aplica todas as regras e junta os achados. A ordem é fixa para que o laudo e os testes
    /// sejam estáveis; uma regra nova entra aqui. Um arquivo sem SOI não é JPEG e não tem
    /// estrutura a interpretar: o resultado é vazio.
    /// </summary>
    public static AnalyzerResult Evaluate(JpegFileStructure structure)
    {
        ArgumentNullException.ThrowIfNull(structure);

        if (!structure.HasSoi)
            return AnalyzerResult.Empty;

        AnalyzerFinding?[] findings =
        [
            MalformedStructure(structure),
            InconsistentFrame(structure),
            UnusualFrameType(structure),
            MissingTables(structure),
            UnusualSegmentOrder(structure),
            RestartMarkersMismatch(structure),
            EmbeddedJpegAfterEoi(structure),
            TrailingData(structure)
        ];

        var found = findings.OfType<AnalyzerFinding>().ToArray();
        return found.Length == 0 ? AnalyzerResult.Empty : new AnalyzerResult(found);
    }

    /// <summary>
    /// Problemas registrados pelo parser, uma evidência por tipo (o parser registra até 100, e um
    /// laudo com uma evidência por byte ruim não ajudaria ninguém). Arquivo truncado e limite de
    /// leitura são Neutral: o mais comum é envio ou download interrompido. Tamanho impossível e
    /// bytes soltos são Low. Marcador fora do lugar e conteúdo fora da norma são Medium: um
    /// codificador não os produz, e eles aparecem quando bytes de arquivos diferentes são juntados
    /// ou o arquivo é editado byte a byte. MissingSoi não entra: sem SOI o arquivo não é JPEG.
    /// </summary>
    public static AnalyzerFinding? MalformedStructure(JpegFileStructure structure)
    {
        ArgumentNullException.ThrowIfNull(structure);

        var evidences = structure.Issues
            .Where(issue => issue.Type != JpegStructureIssueType.MissingSoi)
            .GroupBy(issue => issue.Type)
            .OrderBy(group => group.Key)
            .Select(group => IssueEvidence(group.Key, group.ToList()))
            .ToList();

        if (evidences.Count == 0)
            return null;

        return new AnalyzerFinding(
            JpegStructureFindingNames.MalformedStructure,
            "A estrutura de segmentos do arquivo JPEG tem problemas.",
            evidences);
    }

    private static AnalyzerEvidence IssueEvidence(JpegStructureIssueType type, IReadOnlyList<JpegStructureIssue> issues)
    {
        var (name, summary, strength, direction) = type switch
        {
            JpegStructureIssueType.MissingEoi => (
                JpegStructureEvidenceNames.MissingEoi,
                "O arquivo termina sem o marcador de fim de imagem (EOI). O mais comum é um envio ou download interrompido.",
                EvidenceStrength.Low, EvidenceDirection.Neutral),
            JpegStructureIssueType.TruncatedSegment => (
                JpegStructureEvidenceNames.TruncatedSegment,
                "O arquivo termina no meio de um segmento. O mais comum é um envio ou download interrompido.",
                EvidenceStrength.Low, EvidenceDirection.Neutral),
            JpegStructureIssueType.InvalidSegmentLength => (
                JpegStructureEvidenceNames.InvalidSegmentLength,
                "Um segmento declara um tamanho impossível, e o restante do arquivo não pôde ser lido.",
                EvidenceStrength.Low, EvidenceDirection.SupportsManipulation),
            JpegStructureIssueType.UnexpectedData => (
                JpegStructureEvidenceNames.UnexpectedData,
                "Há bytes entre segmentos que não pertencem a nenhum deles.",
                EvidenceStrength.Low, EvidenceDirection.SupportsManipulation),
            JpegStructureIssueType.UnexpectedMarker => (
                JpegStructureEvidenceNames.UnexpectedMarker,
                "Há marcadores fora do lugar em que a norma os permite, o que um codificador não produz.",
                EvidenceStrength.Medium, EvidenceDirection.SupportsManipulation),
            JpegStructureIssueType.InvalidSegmentContent => (
                JpegStructureEvidenceNames.InvalidSegmentContent,
                "O conteúdo de segmentos de quadro, scan ou tabelas está fora da norma, o que um codificador não produz.",
                EvidenceStrength.Medium, EvidenceDirection.SupportsManipulation),
            JpegStructureIssueType.LimitExceeded => (
                JpegStructureEvidenceNames.ParseLimitExceeded,
                "O arquivo tem segmentos ou problemas demais, e o restante dele não foi analisado.",
                EvidenceStrength.Low, EvidenceDirection.Neutral),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Tipo de problema sem evidência correspondente.")
        };

        return new AnalyzerEvidence(name, $"{summary} {Occurrences(issues)}", strength, direction);
    }

    // Até MaxListedOccurrences problemas citados com posição e detalhe; os demais só contados.
    // As descrições vêm do parser, são curtas e não trazem bytes do arquivo.
    public const int MaxListedOccurrences = 5;

    private static string Occurrences(IReadOnlyList<JpegStructureIssue> issues)
    {
        var listed = string.Join(" ", issues
            .Take(MaxListedOccurrences)
            .Select(issue => $"[{At(issue.Offset)}] {issue.Description}"));

        var rest = issues.Count - MaxListedOccurrences;
        return rest > 0 ? $"{listed} (e mais {rest} ocorrência(s))" : listed;
    }

    /// <summary>
    /// Quadro e scans que não combinam: mais de um SOF fora de um JPEG hierárquico, scans sem
    /// SOF antes deles, imagem sem scan ou scan que usa um componente que o quadro não declara.
    /// Medium: um codificador não produz nenhum desses casos, e dois quadros num arquivo
    /// aparecem quando partes de imagens diferentes são juntadas.
    /// Um SOF ilegível já é InvalidSegmentContent; aqui conta a presença do marcador.
    /// </summary>
    public static AnalyzerFinding? InconsistentFrame(JpegFileStructure structure)
    {
        ArgumentNullException.ThrowIfNull(structure);

        var evidences = new List<AnalyzerEvidence>();
        var frameSegments = structure.Segments.Where(s => JpegMarkers.IsStartOfFrame(s.Marker)).ToList();

        if (frameSegments.Count > 1 && !IsHierarchical(structure))
            evidences.Add(Inconsistency(
                JpegStructureEvidenceNames.MultipleFrames,
                $"O arquivo tem {frameSegments.Count} cabeçalhos de quadro (SOF) " +
                $"({string.Join(", ", frameSegments.Take(MaxListedOccurrences).Select(s => $"{s.Name} na {At(s.Offset)}"))}); " +
                "um JPEG comum tem exatamente um."));

        var firstScan = structure.Scans.Count > 0 ? structure.Scans[0] : null;

        if (firstScan is not null && !frameSegments.Any(s => s.Offset < firstScan.SegmentOffset))
            evidences.Add(Inconsistency(
                JpegStructureEvidenceNames.FrameMissing,
                $"O primeiro scan (SOS na {At(firstScan.SegmentOffset)}) não é precedido por um cabeçalho de quadro (SOF): " +
                "sem ele, a imagem não tem dimensões nem componentes definidos."));

        // Só com o arquivo completo: num arquivo truncado antes do SOS, a falta do scan já está no
        // achado de estrutura malformada e não deve contar de novo.
        if (firstScan is null && structure.HasEoi)
            evidences.Add(Inconsistency(
                JpegStructureEvidenceNames.ScanMissing,
                "O arquivo vai do início ao fim da imagem sem nenhum scan (SOS): não há dados de imagem comprimidos."));

        var mismatched = structure.Scans
            .Select(scan => (Scan: scan, Missing: ComponentsNotInFrame(structure, scan)))
            .Where(entry => entry.Missing.Count > 0)
            .ToList();

        if (mismatched.Count > 0)
        {
            var (scan, missing) = mismatched[0];
            evidences.Add(Inconsistency(
                JpegStructureEvidenceNames.ScanComponentNotInFrame,
                $"{mismatched.Count} scan(s) usam componentes que o cabeçalho de quadro não declara; o primeiro, " +
                $"SOS na {At(scan.SegmentOffset)}, usa o(s) componente(s) {string.Join(", ", missing)}."));
        }

        if (evidences.Count == 0)
            return null;

        return new AnalyzerFinding(
            JpegStructureFindingNames.InconsistentFrame,
            "O cabeçalho de quadro e os scans do arquivo não são consistentes entre si.",
            evidences);
    }

    // Quadros diferenciais ou DHP indicam JPEG hierárquico, em que vários SOF são esperados.
    private static bool IsHierarchical(JpegFileStructure structure) =>
        structure.Frames.Any(f => f.IsDifferential) || structure.Segments.Any(s => s.Marker == JpegMarkers.Dhp);

    // Componentes do scan ausentes do último quadro antes dele. Sem quadro ou sem cabeçalho legível
    // não há o que comparar: esses casos já são FrameMissing ou InvalidSegmentContent.
    private static IReadOnlyList<byte> ComponentsNotInFrame(JpegFileStructure structure, JpegScan scan)
    {
        if (scan.Header is null || FrameOf(structure, scan) is not { } frame)
            return [];

        return scan.Header.Components
            .Select(c => c.ComponentId)
            .Where(id => frame.Components.All(fc => fc.Id != id))
            .Distinct()
            .ToList();
    }

    private static JpegFrameHeader? FrameOf(JpegFileStructure structure, JpegScan scan) =>
        structure.Frames.LastOrDefault(f => f.SegmentOffset < scan.SegmentOffset);

    private static AnalyzerEvidence Inconsistency(string name, string description) =>
        new(name, description, EvidenceStrength.Medium, EvidenceDirection.SupportsManipulation);

    /// <summary>
    /// Processos de codificação que câmeras, celulares e editores comuns não usam: codificação
    /// aritmética, lossless e hierárquico. Registrados como fato (Low, Neutral): são válidos pela
    /// norma e não indicam manipulação, mas mostram que o arquivo veio de um codificador incomum,
    /// o que o Evidence Aggregator pode cruzar com os metadados. Progressivo é comum e não entra.
    /// </summary>
    public static AnalyzerFinding? UnusualFrameType(JpegFileStructure structure)
    {
        ArgumentNullException.ThrowIfNull(structure);

        var evidences = new List<AnalyzerEvidence>();

        if (structure.Frames.FirstOrDefault(f => f.Coding == JpegEntropyCoding.Arithmetic) is { } arithmetic)
            evidences.Add(Unusual(
                JpegStructureEvidenceNames.ArithmeticCoding,
                $"O quadro {JpegMarkers.Name(arithmetic.Marker)} usa codificação aritmética, " +
                "que praticamente nenhuma câmera ou editor de imagem grava."));

        if (structure.Frames.FirstOrDefault(f => f.Process == JpegCodingProcess.Lossless) is { } lossless)
            evidences.Add(Unusual(
                JpegStructureEvidenceNames.LosslessProcess,
                $"O quadro {JpegMarkers.Name(lossless.Marker)} usa o processo lossless (sem DCT), " +
                "restrito a aplicações específicas, como imagens médicas."));

        if (IsHierarchical(structure))
            evidences.Add(Unusual(
                JpegStructureEvidenceNames.HierarchicalFrame,
                "O arquivo usa o modo hierárquico (quadros diferenciais ou segmento DHP), que caiu em desuso."));

        if (evidences.Count == 0)
            return null;

        return new AnalyzerFinding(
            JpegStructureFindingNames.UnusualFrameType,
            "O arquivo usa um tipo de codificação JPEG incomum.",
            evidences);
    }

    private static AnalyzerEvidence Unusual(string name, string description) =>
        new(name, description, EvidenceStrength.Low, EvidenceDirection.Neutral);

    /// <summary>
    /// Imagem com dados comprimidos, mas sem as tabelas necessárias para decodificá-los. Sem DQT
    /// (fora do lossless, que não quantiza) a imagem não pode ser decodificada: Low,
    /// SupportsManipulation. Sem DHT (com codificação Huffman) é Neutral, porque quadros de Motion
    /// JPEG omitem as tabelas Huffman e usam as padrão da norma.
    /// </summary>
    public static AnalyzerFinding? MissingTables(JpegFileStructure structure)
    {
        ArgumentNullException.ThrowIfNull(structure);

        if (structure.Scans.Count == 0)
            return null;

        var frame = structure.Frame;
        var evidences = new List<AnalyzerEvidence>();

        if (frame?.Process != JpegCodingProcess.Lossless && !HasSegment(structure, JpegMarkers.Dqt))
            evidences.Add(new AnalyzerEvidence(
                JpegStructureEvidenceNames.QuantizationTablesMissing,
                "O arquivo tem dados de imagem, mas nenhuma tabela de quantização (DQT): " +
                "sem elas, a imagem não pode ser decodificada.",
                EvidenceStrength.Low,
                EvidenceDirection.SupportsManipulation));

        if (frame?.Coding != JpegEntropyCoding.Arithmetic && !HasSegment(structure, JpegMarkers.Dht))
            evidences.Add(new AnalyzerEvidence(
                JpegStructureEvidenceNames.HuffmanTablesMissing,
                "O arquivo tem dados de imagem, mas nenhuma tabela Huffman (DHT). Isso é comum em quadros " +
                "extraídos de vídeo Motion JPEG, que usam as tabelas padrão da norma, e raro em fotografias.",
                EvidenceStrength.Low,
                EvidenceDirection.Neutral));

        if (evidences.Count == 0)
            return null;

        return new AnalyzerFinding(
            JpegStructureFindingNames.MissingTables,
            "O arquivo não define tabelas necessárias para decodificar a imagem.",
            evidences);
    }

    private static bool HasSegment(JpegFileStructure structure, byte marker) =>
        structure.Segments.Any(s => s.Marker == marker);

    /// <summary>
    /// Segmentos válidos em posição incomum. Tabelas só depois do primeiro scan impedem a
    /// decodificação dele. APPn depois do SOF e JFIF que não vem logo depois do SOI são aceitos
    /// pelos decodificadores, mas os codificadores e editores comuns não os gravam assim: indicam
    /// que o arquivo foi montado ou alterado por uma ferramenta que mexe nos segmentos. Low.
    /// Tabelas entre scans são normais no progressivo e não entram.
    /// </summary>
    public static AnalyzerFinding? UnusualSegmentOrder(JpegFileStructure structure)
    {
        ArgumentNullException.ThrowIfNull(structure);

        var evidences = new List<AnalyzerEvidence>();

        if (structure.Scans.Count > 0)
        {
            var firstScanOffset = structure.Scans[0].SegmentOffset;
            var lateTables = new[] { JpegMarkers.Dqt, JpegMarkers.Dht }
                .Where(marker => HasSegment(structure, marker)
                    && !structure.Segments.Any(s => s.Marker == marker && s.Offset < firstScanOffset))
                .Select(JpegMarkers.Name)
                .ToList();

            if (lateTables.Count > 0)
                evidences.Add(Order(
                    JpegStructureEvidenceNames.TablesAfterScan,
                    $"As tabelas {string.Join(" e ", lateTables)} só aparecem depois do primeiro scan " +
                    $"(SOS na {At(firstScanOffset)}), que precisa delas para ser decodificado."));
        }

        var firstFrame = structure.Segments.FirstOrDefault(s => JpegMarkers.IsStartOfFrame(s.Marker));
        if (firstFrame is not null)
        {
            var lateApps = structure.Segments
                .Where(s => JpegMarkers.IsApp(s.Marker) && s.Offset > firstFrame.Offset)
                .ToList();

            if (lateApps.Count > 0)
                evidences.Add(Order(
                    JpegStructureEvidenceNames.AppAfterFrame,
                    $"{lateApps.Count} segmento(s) de aplicação aparecem depois do cabeçalho de quadro " +
                    $"({firstFrame.Name} na {At(firstFrame.Offset)}): " +
                    $"{string.Join(", ", lateApps.Take(MaxListedOccurrences).Select(AppLabel))}. " +
                    "Codificadores e editores comuns gravam esses segmentos antes do quadro."));
        }

        var jfif = structure.Segments.FirstOrDefault(s => s.Marker == JpegMarkers.App0 && s.AppIdentifier == "JFIF");
        if (jfif is not null && structure.Segments.Count > 1 && !ReferenceEquals(structure.Segments[1], jfif))
            evidences.Add(Order(
                JpegStructureEvidenceNames.JfifNotFirst,
                $"O segmento JFIF ({At(jfif.Offset)}) não vem logo depois do início da imagem, " +
                "como a especificação JFIF exige e os codificadores fazem."));

        if (evidences.Count == 0)
            return null;

        return new AnalyzerFinding(
            JpegStructureFindingNames.UnusualSegmentOrder,
            "Segmentos do arquivo aparecem em uma ordem incomum.",
            evidences);
    }

    private static string AppLabel(JpegSegment segment) =>
        segment.AppIdentifier is { } id ? $"{segment.Name} ({id}) na {At(segment.Offset)}" : $"{segment.Name} na {At(segment.Offset)}";

    private static AnalyzerEvidence Order(string name, string description) =>
        new(name, description, EvidenceStrength.Low, EvidenceDirection.SupportsManipulation);

    /// <summary>
    /// Marcadores de restart que não batem com o intervalo do DRI. Com intervalo N, um scan de M
    /// MCUs tem ceil(M / N) − 1 restarts; num scan de um só componente, o MCU é uma unidade de
    /// dados desse componente. Diferença na contagem, sequência RST0…RST7 quebrada ou RSTn sem
    /// DRI indicam dados comprimidos cortados, colados ou corrompidos. Low: corrupção é a causa
    /// mais comum, e o mesmo fato pode já estar no achado de estrutura malformada.
    /// Na contagem, o último scan de um arquivo sem EOI fica de fora: ele foi cortado, e o corte
    /// só reduz o número de RSTn, o que já está no achado de estrutura. A sequência quebrada e os
    /// RSTn sem DRI continuam valendo para ele, porque um corte não cria marcadores.
    /// Sem altura no SOF (definida por DNL) não há como calcular o esperado.
    /// </summary>
    public static AnalyzerFinding? RestartMarkersMismatch(JpegFileStructure structure)
    {
        ArgumentNullException.ThrowIfNull(structure);

        var evidences = new List<AnalyzerEvidence>();
        var scans = structure.HasEoi ? structure.Scans : structure.Scans.Take(structure.Scans.Count - 1).ToList();

        var countMismatches = scans
            .Select(scan => (Scan: scan, Expected: ExpectedRestarts(structure, scan)))
            .Where(entry => entry.Expected is long expected && expected != entry.Scan.RestartMarkerCount)
            .ToList();

        if (countMismatches.Count > 0)
        {
            var (scan, expected) = countMismatches[0];
            evidences.Add(Restart(
                JpegStructureEvidenceNames.RestartCountMismatch,
                $"{countMismatches.Count} scan(s) têm um número de marcadores de restart diferente do que o intervalo " +
                $"do DRI exige; o primeiro, SOS na {At(scan.SegmentOffset)}, tem {scan.RestartMarkerCount} " +
                $"e deveria ter {expected} (intervalo de {scan.RestartInterval} MCUs)."));
        }

        var breaks = structure.Scans.Where(scan => scan.RestartSequenceBreakOffset is not null).ToList();
        if (breaks.Count > 0)
            evidences.Add(Restart(
                JpegStructureEvidenceNames.RestartSequenceBreak,
                $"Em {breaks.Count} scan(s) a sequência dos marcadores de restart (RST0 a RST7) é interrompida; " +
                $"a primeira quebra está na {At(breaks[0].RestartSequenceBreakOffset!.Value)}."));

        var withoutInterval = structure.Scans.Where(scan => scan.RestartInterval == 0 && scan.RestartMarkerCount > 0).ToList();
        if (withoutInterval.Count > 0)
            evidences.Add(Restart(
                JpegStructureEvidenceNames.RestartMarkersWithoutInterval,
                $"{withoutInterval.Count} scan(s) têm marcadores de restart sem que um DRI os tenha habilitado; " +
                $"o primeiro é o SOS na {At(withoutInterval[0].SegmentOffset)}."));

        if (evidences.Count == 0)
            return null;

        return new AnalyzerFinding(
            JpegStructureFindingNames.RestartMarkersMismatch,
            "Os marcadores de restart dos dados comprimidos não correspondem ao intervalo declarado.",
            evidences);
    }

    // Null quando não há restarts habilitados ou não há como calcular os MCUs do scan.
    private static long? ExpectedRestarts(JpegFileStructure structure, JpegScan scan)
    {
        if (scan.RestartInterval is not int interval || interval <= 0 || scan.Header is null)
            return null;

        if (FrameOf(structure, scan) is not { } frame)
            return null;

        long? mcus;
        if (scan.Header.Components.Count == 1)
        {
            var component = frame.Components.FirstOrDefault(c => c.Id == scan.Header.Components[0].ComponentId);
            if (component is null)
                return null;

            var (perLine, rows) = frame.GetComponentDataUnitGrid(component);
            mcus = rows is int r ? (long)perLine * r : null;
        }
        else
        {
            mcus = frame.McuCount;
        }

        if (mcus is not long count || count <= 0)
            return null;

        return (count + interval - 1) / interval - 1;
    }

    private static AnalyzerEvidence Restart(string name, string description) =>
        new(name, description, EvidenceStrength.Low, EvidenceDirection.SupportsManipulation);

    /// <summary>
    /// Outro JPEG depois do fim da imagem. Câmeras e celulares gravam assim pré-visualizações
    /// (MPF) e motion photos, então o fato é registrado como Neutral. A imagem anexada não é
    /// analisada aqui.
    /// </summary>
    public static AnalyzerFinding? EmbeddedJpegAfterEoi(JpegFileStructure structure)
    {
        ArgumentNullException.ThrowIfNull(structure);

        if (structure.TrailingDataLength == 0 || !structure.TrailingDataStartsWithJpeg)
            return null;

        return new AnalyzerFinding(
            JpegStructureFindingNames.EmbeddedJpegAfterEoi,
            "Há outra imagem JPEG anexada depois do fim da imagem principal.",
            [
                new AnalyzerEvidence(
                    JpegStructureEvidenceNames.EmbeddedJpeg,
                    $"{structure.TrailingDataLength} byte(s) depois do EOI, a partir da {At(structure.TrailingDataOffset!.Value)}, " +
                    "começam com a assinatura de outro JPEG. Câmeras e celulares gravam assim pré-visualizações (MPF) " +
                    "e motion photos; também pode ser uma imagem concatenada ao arquivo.",
                    EvidenceStrength.Low,
                    EvidenceDirection.Neutral)
            ]);
    }

    /// <summary>
    /// Bytes depois do fim da imagem que não são outro JPEG. Os decodificadores os ignoram, então
    /// podem esconder conteúdo ou sobrar de uma edição que regravou o arquivo sem truncá-lo. Low:
    /// alguns fabricantes também anexam dados próprios depois do EOI. Só bytes 00 ou só FF são
    /// enchimento deixado por codificadores, sem conteúdo: registrados como fato (Neutral).
    /// </summary>
    public static AnalyzerFinding? TrailingData(JpegFileStructure structure)
    {
        ArgumentNullException.ThrowIfNull(structure);

        if (structure.TrailingDataLength == 0 || structure.TrailingDataStartsWithJpeg)
            return null;

        if (structure.TrailingDataIsPadding)
            return new AnalyzerFinding(
                JpegStructureFindingNames.TrailingData,
                "Há bytes de enchimento depois do fim da imagem.",
                [
                    new AnalyzerEvidence(
                        JpegStructureEvidenceNames.TrailingPadding,
                        $"{structure.TrailingDataLength} byte(s) depois do EOI, a partir da {At(structure.TrailingDataOffset!.Value)}, " +
                        "são todos iguais (00 ou FF). Alguns codificadores deixam esse enchimento no fim do arquivo; " +
                        "ele não tem conteúdo e não indica manipulação.",
                        EvidenceStrength.Low,
                        EvidenceDirection.Neutral)
                ]);

        return new AnalyzerFinding(
            JpegStructureFindingNames.TrailingData,
            "Há dados desconhecidos depois do fim da imagem.",
            [
                new AnalyzerEvidence(
                    JpegStructureEvidenceNames.UnknownTrailingData,
                    $"{structure.TrailingDataLength} byte(s) depois do EOI, a partir da {At(structure.TrailingDataOffset!.Value)}, " +
                    "não pertencem à imagem. Decodificadores os ignoram; podem ser dados de um fabricante, sobras " +
                    "de uma edição que regravou o arquivo ou conteúdo escondido.",
                    EvidenceStrength.Low,
                    EvidenceDirection.SupportsManipulation)
            ]);
    }

    private static string At(int offset) => $"posição {offset}";
}
