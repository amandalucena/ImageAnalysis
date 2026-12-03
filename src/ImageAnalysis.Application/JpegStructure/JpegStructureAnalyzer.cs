using ImageAnalysis.Application.Exceptions;
using ImageAnalysis.Domain.Enums;
using ImageAnalysis.Domain.Interfaces;
using ImageAnalysis.Domain.ValueObjects;

namespace ImageAnalysis.Application.JpegStructure;

/// <summary>
/// Analisador da estrutura de segmentos do JPEG: lê a imagem original, monta a estrutura com o
/// JpegStructureParser e aplica as JpegStructureFindingRules. Como todo IImageAnalyzer, não acessa
/// o banco nem grava no storage (CLAUDE.md 8.1). Também não lê o metadata.json nem reaproveita os
/// avisos do ExifTool: a análise dos segmentos é própria, para que os analisadores continuem
/// independentes e o Evidence Aggregator possa cruzá-los.
///
/// Imagem que não é JPEG (pelo MIME detectado no upload ou por não começar com SOI) dá resultado
/// vazio: não há estrutura JPEG a analisar, e o formato já foi validado no upload.
/// </summary>
public sealed class JpegStructureAnalyzer : IImageAnalyzer
{
    public const string JpegMimeType = "image/jpeg";

    // O parser trabalha sobre o arquivo inteiro em memória, então a leitura é limitada. O upload
    // aceita até 20 MB (UploadLimits, na API); o limite daqui tem folga para não depender de os
    // dois serem mantidos iguais, e a Application não referencia a API.
    public const int MaxFileSizeInBytes = 32 * 1024 * 1024;

    private const int ReadChunkSize = 81_920;

    private readonly IImageStorage _storage;

    public JpegStructureAnalyzer(IImageStorage storage)
    {
        _storage = storage;
    }

    public SourceFindingType Source => SourceFindingType.JpegStructure;

    /// <exception cref="FileNotFoundException">A imagem original não está no storage.</exception>
    /// <exception cref="ImageTooLargeException">A imagem passa de MaxFileSizeInBytes.</exception>
    public async Task<AnalyzerResult> AnalyzeAsync(AnalyzerContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        if (!string.Equals(context.Image.MimeType, JpegMimeType, StringComparison.OrdinalIgnoreCase))
            return AnalyzerResult.Empty;

        byte[] buffer;
        int length;
        await using (var image = await _storage.OpenReadAsync(context.Image.StoragePath, cancellationToken))
        {
            (buffer, length) = await ReadLimitedAsync(image, cancellationToken);
        }

        var structure = JpegStructureParser.Parse(buffer.AsSpan(0, length));
        return JpegStructureFindingRules.Evaluate(structure);
    }

    // Lê o stream inteiro sem passar de MaxFileSizeInBytes, mesmo quando o stream não informa o
    // tamanho: a leitura para assim que o limite é ultrapassado, sem alocar o arquivo todo.
    private static async Task<(byte[] Buffer, int Length)> ReadLimitedAsync(Stream stream, CancellationToken cancellationToken)
    {
        if (stream.CanSeek && stream.Length - stream.Position > MaxFileSizeInBytes)
            throw new ImageTooLargeException(MaxFileSizeInBytes);

        var capacity = stream.CanSeek ? (int)(stream.Length - stream.Position) : ReadChunkSize;
        using var memory = new MemoryStream(capacity);
        var chunk = new byte[ReadChunkSize];

        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (memory.Length + read > MaxFileSizeInBytes)
                throw new ImageTooLargeException(MaxFileSizeInBytes);

            memory.Write(chunk, 0, read);
        }

        return (memory.GetBuffer(), (int)memory.Length);
    }
}
