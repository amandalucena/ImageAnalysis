namespace ImageAnalysis.Application.Compression;

public enum DoubleCompressionVerdict
{
    // Dados insuficientes: poucos blocos, quase tudo zero ou passos de quantização grandes demais.
    // Não diz nada sobre a imagem.
    NotEvaluable = 0,

    // O modelo de compressão simples explica os histogramas. Não prova compressão simples: uma
    // segunda compressão bem mais forte que a primeira, ou com o mesmo passo, não deixa rastro.
    NotDetected = 1,

    // Várias frequências têm o padrão de dupla quantização.
    Detected = 2
}

/// <summary>
/// Resultado de uma frequência.
/// </summary>
/// <param name="Position">Posição do coeficiente no bloco, na ordem natural.</param>
/// <param name="Step">Passo de quantização do arquivo (q₂) nessa posição.</param>
/// <param name="Samples">Coeficientes diferentes de zero usados no ajuste.</param>
/// <param name="Bins">Valores absolutos usados (1 até Bins).</param>
/// <param name="Score">
/// Estatística F da comparação entre os modelos: quanto o padrão da dupla quantização reduz o
/// desvio, em unidades da dispersão que sobra. Null quando a frequência não pôde ser usada.
/// </param>
/// <param name="PrimaryStep">Passo da primeira quantização (q₁) estimado, nas frequências positivas.</param>
public sealed record FrequencyAssessment(
    int Position,
    int Step,
    long Samples,
    int Bins,
    double? Score,
    int? PrimaryStep)
{
    public bool IsUsable => Score is not null;

    public bool IsPositive => Score >= DoubleCompressionDetector.PositiveScore;
}

/// <summary>
/// Resultado do detector para um conjunto de blocos (a imagem toda ou, na #82, uma janela).
/// </summary>
/// <param name="PrimaryQuality">
/// Qualidade da libjpeg cuja tabela de luminância bate com os passos q₁ estimados, quando bate.
/// Null quando a primeira compressão usou uma tabela própria ou há poucas frequências positivas.
/// </param>
public sealed record DoubleCompressionAssessment(
    DoubleCompressionVerdict Verdict,
    IReadOnlyList<FrequencyAssessment> Frequencies,
    int? PrimaryQuality,
    string? NotEvaluableReason)
{
    public int UsableFrequencies => Frequencies.Count(f => f.IsUsable);

    public int PositiveFrequencies => Frequencies.Count(f => f.IsPositive);

    // Soma dos scores das frequências positivas: quanto maior, mais nítido o padrão.
    public double Strength => Frequencies.Where(f => f.IsPositive).Sum(f => f.Score!.Value);
}

/// <summary>
/// Detecta dupla compressão JPEG alinhada pelos histogramas dos coeficientes quantizados.
///
/// Numa compressão simples, o histograma de |valor quantizado| de uma frequência tem um formato
/// suave. Se antes houve uma compressão com passo q₁ ≠ q₂, o coeficiente chega à segunda já em
/// múltiplos de q₁ (mais um ruído pequeno do arredondamento para pixels), e a segunda quantização
/// junta esses múltiplos de forma desigual: aparecem valores vazios (q₁ > q₂) ou picos periódicos
/// (q₁ &lt; q₂).
///
/// Para cada frequência, o detector ajusta duas regressões de Poisson às contagens: um envelope
/// log-quadrático flexível (compressão simples) e o mesmo envelope multiplicado pela ocupação que
/// a grade de q₁ imprime em cada valor (compressão dupla), testando cada q₁ e alguns níveis de
/// ruído. O envelope flexível absorve o formato irregular de imagens reais; só o padrão periódico
/// diferencia os modelos. A frequência é positiva quando a estatística F passa de PositiveScore.
///
/// Limitações: q₁ = q₂ não deixa padrão; q₁ divisor de q₂ deixa pouco; uma segunda compressão
/// muito mais forte apaga a primeira; recorte antes da segunda gravação desalinha a grade 8×8
/// (dupla compressão não alinhada, fora do escopo); frequências com passo 1 não são usadas, porque
/// nelas o histograma reflete o conteúdo e não a primeira tabela. Os limiares foram escolhidos
/// num conjunto pequeno de fotos e gráficos recomprimidos (0 falsos positivos em 112 imagens de
/// compressão simples) e devem ser recalibrados com o dataset de validação (#53, #54).
/// </summary>
public static class DoubleCompressionDetector
{
    // Ajuste dos histogramas.
    public const int MaxBins = 40;
    public const int MinBins = 6;
    public const int MinBinCount = 3;
    public const long MinSamples = 300;
    public const int MinStep = 2;

    // Decisão.
    public const double PositiveScore = 20.0;
    public const int MinUsableFrequencies = 3;
    public const int MinPositiveFrequencies = 3;
    public const double MinPositiveFraction = 0.4;

    // Desvios-padrão do ruído entre as duas quantizações, em unidades de coeficiente: o
    // arredondamento para pixels de 8 bits dá cerca de 0,3; conversão de cor e saturação, mais.
    private static readonly double[] NoiseLevels = [0.3, 0.6, 1.2];

    // Múltiplos de q₁ que precisam cair nos valores observados para que q₁ seja testado.
    private const int MinLatticePoints = 4;

    // Envelope log-quadrático: três parâmetros.
    private const int EnvelopeParameters = 3;
    private const int MaxIterations = 30;

    // Fração mínima da ocupação média atribuída a um valor que a primeira quantização deixaria vazio.
    private const double LatticeFloor = 0.02;

    /// <param name="histograms">Histogramas da luminância.</param>
    /// <param name="steps">Os 64 passos da tabela de quantização do componente, na ordem natural.</param>
    public static DoubleCompressionAssessment Assess(CoefficientHistograms histograms, IReadOnlyList<int> steps)
    {
        ArgumentNullException.ThrowIfNull(histograms);
        ArgumentNullException.ThrowIfNull(steps);

        if (steps.Count != 64)
            throw new ArgumentException("A tabela de quantização tem 64 passos.", nameof(steps));

        var frequencies = histograms.Positions
            .Select((position, index) => AssessFrequency(histograms, index, position, steps[position]))
            .ToList();

        var usable = frequencies.Count(f => f.IsUsable);
        if (usable < MinUsableFrequencies)
            return new DoubleCompressionAssessment(
                DoubleCompressionVerdict.NotEvaluable, frequencies, null,
                $"Só {usable} frequência(s) têm coeficientes suficientes para a análise; são necessárias {MinUsableFrequencies}.");

        var positives = frequencies.Count(f => f.IsPositive);
        var detected = positives >= MinPositiveFrequencies && positives >= MinPositiveFraction * usable;

        return new DoubleCompressionAssessment(
            detected ? DoubleCompressionVerdict.Detected : DoubleCompressionVerdict.NotDetected,
            frequencies,
            detected ? PrimaryQuality(frequencies) : null,
            null);
    }

    private static FrequencyAssessment AssessFrequency(CoefficientHistograms histograms, int index, int position, int step)
    {
        // Contagens de |valor| = 1..bins. O zero fica de fora: ele concentra a maior parte dos
        // coeficientes e não carrega o padrão de dupla quantização.
        var bins = 0;
        for (var k = 1; k <= Math.Min(MaxBins, CoefficientHistograms.MaxMagnitude); k++)
        {
            if (histograms.Count(index, k) >= MinBinCount)
                bins = k;
        }

        var counts = new double[bins];
        long samples = 0;
        for (var k = 1; k <= bins; k++)
        {
            counts[k - 1] = histograms.Count(index, k);
            samples += histograms.Count(index, k);
        }

        // Com passo 1 a segunda quantização não junta valores: o histograma reflete o conteúdo da
        // imagem (gradientes, gráficos, outra compressão da fonte) e não a primeira tabela.
        if (step < MinStep || bins < MinBins || samples < MinSamples)
            return new FrequencyAssessment(position, step, samples, bins, null, null);

        var noOffset = new double[bins];
        var single = PoissonDeviance(counts, noOffset);
        if (double.IsNaN(single))
            return new FrequencyAssessment(position, step, samples, bins, null, null);

        var bestDouble = double.PositiveInfinity;
        var bestPrimary = 0;
        var offset = new double[bins];
        foreach (var primary in PrimaryCandidates(step, bins))
        {
            foreach (var noise in NoiseLevels)
            {
                LatticeOffset(offset, step, primary, noise);
                var deviance = PoissonDeviance(counts, offset);
                if (deviance < bestDouble)
                {
                    bestDouble = deviance;
                    bestPrimary = primary;
                }
            }
        }

        if (double.IsInfinity(bestDouble))
            return new FrequencyAssessment(position, step, samples, bins, null, null);

        // Estatística F de modelos aninhados: a melhora do desvio dividida pela dispersão que
        // sobra no modelo duplo. Um histograma de compressão simples com formato irregular deixa
        // os dois modelos igualmente ruins, e a razão fica pequena.
        var freedom = bins - EnvelopeParameters - 1;
        var dispersion = Math.Max(1.0, bestDouble / freedom);
        var score = Math.Max(0, single - bestDouble) / dispersion;
        var positive = score >= PositiveScore;

        return new FrequencyAssessment(position, step, samples, bins, score, positive ? bestPrimary : null);
    }

    // q₁ de 1 em diante, sem o próprio q₂ (que é a compressão simples), enquanto pelo menos
    // MinLatticePoints múltiplos de q₁ caírem nos valores observados: um padrão com dois ou três
    // dentes só se ajusta a valores isolados, não a uma periodicidade.
    private static IEnumerable<int> PrimaryCandidates(int step, int bins)
    {
        var range = (bins + 0.5) * step;
        for (var primary = 1; primary <= 255 && MinLatticePoints * primary <= range; primary++)
        {
            if (primary != step)
                yield return primary;
        }
    }

    // Logaritmo de quantos múltiplos de q₁ caem em cada valor k da segunda quantização, com o
    // ruído gaussiano entre as duas: o padrão periódico que a primeira compressão imprime sobre o
    // envelope. Um piso evita log(0) e tolera o pouco de coeficiente que sempre cai nos vazios.
    private static void LatticeOffset(double[] offset, int step, int primary, double noise)
    {
        var mean = 0.0;
        for (var k = 1; k <= offset.Length; k++)
        {
            var low = (k - 0.5) * step;
            var high = (k + 0.5) * step;
            var first = (int)Math.Floor((low - 5 * noise) / primary);
            var last = (int)Math.Ceiling((high + 5 * noise) / primary);

            var weight = 0.0;
            for (var m = first; m <= last; m++)
            {
                var center = (double)m * primary;
                weight += Phi((high - center) / noise) - Phi((low - center) / noise);
            }

            offset[k - 1] = weight;
            mean += weight;
        }

        mean /= offset.Length;
        for (var i = 0; i < offset.Length; i++)
            offset[i] = Math.Log(Math.Max(offset[i], LatticeFloor * mean));
    }

    // Desvio de uma regressão de Poisson com envelope log-quadrático em k mais o offset
    // informado (zero no modelo simples), ajustada por mínimos quadrados reponderados (IRLS).
    // NaN se o sistema for singular.
    private static double PoissonDeviance(double[] counts, double[] offset)
    {
        var n = counts.Length;
        var x = new double[n];
        for (var i = 0; i < n; i++)
            x[i] = 2.0 * i / (n - 1) - 1;

        // Início: mínimos quadrados de log(contagem) com pesos iguais às contagens.
        var eta = new double[n];
        for (var i = 0; i < n; i++)
            eta[i] = Math.Log(counts[i] + 0.5);

        var beta = new double[EnvelopeParameters];
        var deviance = double.PositiveInfinity;

        for (var iteration = 0; iteration < MaxIterations; iteration++)
        {
            var matrix = new double[EnvelopeParameters, EnvelopeParameters + 1];
            for (var i = 0; i < n; i++)
            {
                double mu, z;
                if (iteration == 0)
                {
                    mu = counts[i] + 0.5;
                    z = eta[i] - offset[i];
                }
                else
                {
                    mu = Math.Exp(Math.Clamp(eta[i], -50, 50));
                    z = eta[i] - offset[i] + (counts[i] - mu) / mu;
                }

                Span<double> row = [1, x[i], x[i] * x[i]];
                for (var r = 0; r < EnvelopeParameters; r++)
                {
                    for (var c = 0; c < EnvelopeParameters; c++)
                        matrix[r, c] += mu * row[r] * row[c];

                    matrix[r, EnvelopeParameters] += mu * row[r] * z;
                }
            }

            if (!Solve(matrix, beta))
                return double.NaN;

            var next = 0.0;
            for (var i = 0; i < n; i++)
            {
                eta[i] = offset[i] + beta[0] + beta[1] * x[i] + beta[2] * x[i] * x[i];
                var mu = Math.Exp(Math.Clamp(eta[i], -50, 50));
                next += counts[i] > 0 ? counts[i] * Math.Log(counts[i] / mu) - (counts[i] - mu) : mu;
            }

            next *= 2;
            var converged = Math.Abs(deviance - next) < 1e-7 * (1 + next);
            deviance = next;
            if (converged)
                break;
        }

        return deviance;
    }

    // Eliminação de Gauss com pivoteamento parcial na matriz aumentada.
    private static bool Solve(double[,] matrix, double[] solution)
    {
        var size = solution.Length;
        for (var column = 0; column < size; column++)
        {
            var pivot = column;
            for (var row = column + 1; row < size; row++)
            {
                if (Math.Abs(matrix[row, column]) > Math.Abs(matrix[pivot, column]))
                    pivot = row;
            }

            if (Math.Abs(matrix[pivot, column]) < 1e-12)
                return false;

            for (var c = 0; c <= size; c++)
                (matrix[column, c], matrix[pivot, c]) = (matrix[pivot, c], matrix[column, c]);

            for (var row = column + 1; row < size; row++)
            {
                var factor = matrix[row, column] / matrix[column, column];
                for (var c = column; c <= size; c++)
                    matrix[row, c] -= factor * matrix[column, c];
            }
        }

        for (var row = size - 1; row >= 0; row--)
        {
            var sum = matrix[row, size];
            for (var c = row + 1; c < size; c++)
                sum -= matrix[row, c] * solution[c];

            solution[row] = sum / matrix[row, row];
        }

        return true;
    }

    // Qualidade da libjpeg cuja tabela de luminância bate com os q₁ estimados em pelo menos 75%
    // das frequências positivas (tolerância de 10% ou 1 passo, o que for maior).
    private static int? PrimaryQuality(IReadOnlyList<FrequencyAssessment> frequencies)
    {
        var estimates = frequencies.Where(f => f.PrimaryStep is not null).ToList();
        if (estimates.Count < MinPositiveFrequencies)
            return null;

        int? best = null;
        var bestMatches = 0;
        for (var quality = StandardQuantizationTables.MaxQuality; quality >= StandardQuantizationTables.MinQuality; quality--)
        {
            var table = StandardQuantizationTables.Scaled(QuantizationTableRole.Luminance, quality);
            var matches = estimates.Count(f =>
                Math.Abs(table[f.Position] - f.PrimaryStep!.Value) <= Math.Max(1, 0.1 * table[f.Position]));

            if (matches > bestMatches)
            {
                bestMatches = matches;
                best = quality;
            }
        }

        return bestMatches >= Math.Ceiling(0.75 * estimates.Count) ? best : null;
    }

    // Função de distribuição da normal padrão, pela aproximação de erf de Abramowitz e Stegun
    // (7.1.26, erro máximo 1,5e-7).
    private static double Phi(double x) => 0.5 * (1 + Erf(x / Math.Sqrt(2)));

    private static double Erf(double x)
    {
        var sign = Math.Sign(x);
        x = Math.Abs(x);

        var t = 1 / (1 + 0.3275911 * x);
        var y = 1 - ((((1.061405429 * t - 1.453152027) * t + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-x * x);

        return sign * y;
    }
}
