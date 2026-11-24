namespace ImageAnalysis.Application.JpegStructure;

/// <summary>
/// Códigos dos marcadores JPEG (ITU-T T.81, tabela B.1). No arquivo cada marcador é só o par
/// FF xx; o nome (SOI, DQT, SOF0...) vem da norma e é atribuído aqui pelo parser.
/// </summary>
public static class JpegMarkers
{
    public const byte Tem = 0x01;
    public const byte Sof0 = 0xC0;
    public const byte Sof2 = 0xC2;
    public const byte Dht = 0xC4;
    public const byte Jpg = 0xC8;
    public const byte Dac = 0xCC;
    public const byte Rst0 = 0xD0;
    public const byte Rst7 = 0xD7;
    public const byte Soi = 0xD8;
    public const byte Eoi = 0xD9;
    public const byte Sos = 0xDA;
    public const byte Dqt = 0xDB;
    public const byte Dnl = 0xDC;
    public const byte Dri = 0xDD;
    public const byte Dhp = 0xDE;
    public const byte Exp = 0xDF;
    public const byte App0 = 0xE0;
    public const byte App15 = 0xEF;
    public const byte Com = 0xFE;

    // Marcadores sem campo de tamanho: o segmento é só o par FF xx.
    public static bool IsStandalone(byte marker) =>
        marker is Tem or Soi or Eoi || IsRestart(marker);

    public static bool IsRestart(byte marker) => marker is >= Rst0 and <= Rst7;

    public static bool IsApp(byte marker) => marker is >= App0 and <= App15;

    // SOF0–SOF15, exceto os três códigos da mesma faixa que não são quadros (DHT, JPG, DAC).
    public static bool IsStartOfFrame(byte marker) =>
        marker is >= 0xC0 and <= 0xCF and not (Dht or Jpg or Dac);

    public static string Name(byte marker) => marker switch
    {
        Tem => "TEM",
        Dht => "DHT",
        Jpg => "JPG",
        Dac => "DAC",
        Soi => "SOI",
        Eoi => "EOI",
        Sos => "SOS",
        Dqt => "DQT",
        Dnl => "DNL",
        Dri => "DRI",
        Dhp => "DHP",
        Exp => "EXP",
        Com => "COM",
        _ when IsStartOfFrame(marker) => $"SOF{marker - Sof0}",
        _ when IsRestart(marker) => $"RST{marker - Rst0}",
        _ when IsApp(marker) => $"APP{marker - App0}",
        >= 0xF0 and <= 0xFD => $"JPG{marker - 0xF0}",
        // 02–BF: reservados pela norma, sem uso em arquivos comuns.
        _ => "RES"
    };
}
