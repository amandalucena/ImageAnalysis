using System.Text;
using ImageAnalysis.Application.JpegStructure;

namespace ImageAnalysis.Tests.Application.JpegStructure;

/// <summary>
/// Monta JPEGs sintéticos byte a byte para os testes da estrutura. Não gera imagens decodificáveis:
/// o conteúdo dos segmentos é só o suficiente para o parser, que lê a sequência de segmentos.
/// </summary>
public sealed class JpegBuilder
{
    private readonly List<byte> _bytes = new();

    // Posição em que o próximo marcador será escrito, para conferir offsets nos testes.
    public int Position => _bytes.Count;

    public JpegBuilder Soi() => Marker(JpegMarkers.Soi);

    public JpegBuilder Eoi() => Marker(JpegMarkers.Eoi);

    // Marcador sem tamanho (SOI, EOI, RSTn, TEM).
    public JpegBuilder Marker(byte marker) => Raw(0xFF, marker);

    // Segmento com campo de tamanho: FF marker, tamanho (payload + 2) em big-endian, payload.
    public JpegBuilder Segment(byte marker, params byte[] payload)
    {
        var length = payload.Length + 2;
        return Raw(0xFF, marker, (byte)(length >> 8), (byte)length).Raw(payload);
    }

    // APPn com identificador terminado em nulo seguido de conteúdo.
    public JpegBuilder App(int n, string identifier, params byte[] content) =>
        Segment((byte)(JpegMarkers.App0 + n), [.. Encoding.ASCII.GetBytes(identifier), 0x00, .. content]);

    // DQT com uma tabela de 8 bits, id 0, todos os valores 1 (zero é proibido pela norma).
    public JpegBuilder Dqt() => Segment(JpegMarkers.Dqt, QuantizationTablePayload(0, 8, Enumerable.Repeat(1, 64).ToArray()));

    // Uma tabela de quantização: Pq/Tq e os valores com 1 byte (8 bits) ou 2 (16 bits).
    public static byte[] QuantizationTablePayload(byte id, int precision, int[] values) =>
    [
        (byte)(((precision == 16 ? 1 : 0) << 4) | id),
        .. values.SelectMany(v => precision == 16 ? new[] { (byte)(v >> 8), (byte)v } : new[] { (byte)v })
    ];

    // Uma tabela Huffman: Tc/Th, as 16 contagens e os símbolos.
    public static byte[] HuffmanTablePayload(int tableClass, byte id, int[] counts, byte[] symbols) =>
        [(byte)((tableClass << 4) | id), .. counts.Select(c => (byte)c), .. symbols];

    public JpegBuilder Sof0() => Segment(JpegMarkers.Sof0, 0x08, 0x00, 0x10, 0x00, 0x10, 0x01, 0x01, 0x11, 0x00);

    // SOF com os campos informados; cada componente é (id, H, V, tabela de quantização).
    public JpegBuilder Sof(byte marker, int precision, int height, int width, params (byte Id, int H, int V, byte Tq)[] components) =>
        Segment(marker, SofPayload(precision, height, width, components));

    public static byte[] SofPayload(int precision, int height, int width, params (byte Id, int H, int V, byte Tq)[] components) =>
    [
        (byte)precision, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)components.Length,
        .. components.SelectMany(c => new[] { c.Id, (byte)((c.H << 4) | c.V), c.Tq })
    ];

    public JpegBuilder Dri(int interval) => Segment(JpegMarkers.Dri, (byte)(interval >> 8), (byte)interval);

    // SOS com os componentes informados (id, tabela DC, tabela AC) e parâmetros sequenciais.
    public JpegBuilder SosWith((byte Id, byte Td, byte Ta)[] components, params byte[] entropyData) =>
        Segment(JpegMarkers.Sos, [
            (byte)components.Length,
            .. components.SelectMany(c => new[] { c.Id, (byte)((c.Td << 4) | c.Ta) }),
            0x00, 0x3F, 0x00
        ]).Raw(entropyData);

    public JpegBuilder Dht() => Segment(JpegMarkers.Dht, [0x00, .. new byte[16]]);

    // SOS com cabeçalho mínimo de um componente, seguido dos dados comprimidos informados.
    public JpegBuilder Sos(params byte[] entropyData) =>
        Segment(JpegMarkers.Sos, 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00).Raw(entropyData);

    public JpegBuilder Raw(params byte[] bytes)
    {
        _bytes.AddRange(bytes);
        return this;
    }

    public byte[] Build() => _bytes.ToArray();

    // Layout mínimo de um JPEG baseline: SOI, DQT, SOF0, DHT, SOS com dados, EOI.
    public static JpegBuilder Minimal(params byte[] entropyData) =>
        new JpegBuilder().Soi().Dqt().Sof0().Dht().Sos(entropyData.Length > 0 ? entropyData : [0x12, 0x34, 0x56]);
}
