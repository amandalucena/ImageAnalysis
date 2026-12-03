namespace ImageAnalysis.Application.Exceptions;

/// <summary>
/// A imagem no storage passa do tamanho que um analisador aceita ler para a memória. O upload já
/// limita o tamanho, então isso indica um arquivo que não passou pelo upload ou um limite
/// desalinhado. A mensagem é técnica e vai para o log; não deve ser exibida ao usuário.
/// </summary>
public class ImageTooLargeException : Exception
{
    public long MaxSizeInBytes { get; }

    public ImageTooLargeException(long maxSizeInBytes)
        : base($"A imagem passa do limite de {maxSizeInBytes} bytes aceito pelo analisador.")
    {
        MaxSizeInBytes = maxSizeInBytes;
    }
}
