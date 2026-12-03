namespace ImageAnalysis.Application.JpegStructure;

/// <summary>
/// Tabela de quantização lida de um DQT (T.81, B.2.4.1). Um DQT pode trazer várias tabelas, e
/// uma tabela pode ser redefinida mais adiante no arquivo; cada definição vira um item.
/// </summary>
/// <param name="SegmentOffset">Posição do marcador DQT que contém a tabela.</param>
/// <param name="Id">Destino (Tq), de 0 a 3 numa tabela válida; os SOF referenciam por ele.</param>
/// <param name="Precision">Bits de cada valor: 8 ou 16.</param>
/// <param name="Values">
/// Os 64 valores na ordem em que estão gravados, que é a ordem zigue-zague dos coeficientes
/// (o primeiro é o do DC). A interpretação (ex.: estimar a qualidade) fica no CompressionAnalyzer.
/// </param>
public sealed record JpegQuantizationTable(int SegmentOffset, byte Id, int Precision, IReadOnlyList<int> Values)
{
    public const int ValueCount = 64;
}

public enum JpegHuffmanTableClass
{
    Dc = 0,
    Ac = 1
}

/// <summary>
/// Tabela Huffman lida de um DHT (T.81, B.2.4.2). Como nas de quantização, cada definição
/// vira um item: num progressivo é comum haver um DHT antes de cada scan.
/// </summary>
/// <param name="SegmentOffset">Posição do marcador DHT que contém a tabela.</param>
/// <param name="Class">DC ou AC.</param>
/// <param name="Id">Destino (Th), de 0 a 3 numa tabela válida; os SOS referenciam por ele.</param>
/// <param name="CodeCounts">Quantidade de códigos de cada comprimento, de 1 a 16 bits (16 itens).</param>
/// <param name="Symbols">Os símbolos, em ordem crescente de comprimento do código.</param>
public sealed record JpegHuffmanTable(
    int SegmentOffset,
    JpegHuffmanTableClass Class,
    byte Id,
    IReadOnlyList<int> CodeCounts,
    IReadOnlyList<byte> Symbols);
