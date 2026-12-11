using System;
using System.Collections.Generic;
using RoboTrader.Models;
using RoboTrader.Trading;

namespace RoboTrader.Indicators
{
    public static class TechnicalIndicators
    {
        /// <summary>
        /// Valida o período (evita divisão por zero e índices negativos).
        /// </summary>
        private static void ValidatePeriod(int period, string paramName = "period")
        {
            if (period <= 0)
                throw new ArgumentOutOfRangeException(paramName, period, "O período deve ser maior que zero.");
        }

        /// <summary>
        /// Retorna true quando não há candles; rejeita velas nulas com erro explícito.
        /// </summary>
        private static bool IsEmptyOrInvalid(List<Candle> candles)
        {
            if (candles == null) return true;

            for (int i = 0; i < candles.Count; i++)
            {
                if (candles[i] == null)
                    throw new ArgumentException("A lista de candles contém velas nulas.", nameof(candles));
            }

            return candles.Count == 0;
        }

        /// <summary>
        /// Converte médias de ganho/perda em RSI. Mercado totalmente plano (sem ganhos e sem perdas)
        /// é neutro (50), não 100.
        /// </summary>
        private static decimal RsiFromAverages(decimal avgGain, decimal avgLoss)
        {
            if (avgGain == 0 && avgLoss == 0) return 50m; // Sem variação: RSI neutro
            if (avgLoss == 0) return 100m;                 // Somente ganhos
            if (avgGain == 0) return 0m;                   // Somente perdas

            decimal rs = avgGain / avgLoss;
            return 100m - (100m / (1m + rs));
        }

        /// <summary>
        /// Calcula a Média Móvel Simples (SMA).
        /// </summary>
        public static List<decimal?> CalculateSMA(List<Candle> candles, int period)
        {
            ValidatePeriod(period);

            var smas = new List<decimal?>();
            if (IsEmptyOrInvalid(candles)) return smas;

            for (int i = 0; i < candles.Count; i++)
            {
                if (i < period - 1)
                {
                    smas.Add(null); // Sem dados suficientes
                    continue;
                }

                decimal sum = 0;
                // Janela [i - period + 1, i]: somente candles até o índice atual
                for (int j = i - period + 1; j <= i; j++)
                {
                    sum += candles[j].Close;
                }
                smas.Add(sum / period);
            }
            return smas;
        }

        /// <summary>
        /// Calcula a Média Móvel Exponencial (EMA).
        /// </summary>
        public static List<decimal?> CalculateEMA(List<Candle> candles, int period)
        {
            ValidatePeriod(period);

            var emas = new List<decimal?>();
            if (IsEmptyOrInvalid(candles)) return emas;

            decimal multiplier = 2.0m / (period + 1);
            decimal? currentEma = null;

            // Para o primeiro ponto válido, começamos com a SMA
            for (int i = 0; i < candles.Count; i++)
            {
                if (i < period - 1)
                {
                    emas.Add(null);
                }
                else if (i == period - 1)
                {
                    // SMA inicial
                    decimal sum = 0;
                    for (int j = i - period + 1; j <= i; j++)
                    {
                        sum += candles[j].Close;
                    }
                    currentEma = sum / period;
                    emas.Add(currentEma);
                }
                else
                {
                    // Fórmula da EMA: (Close - EMA_anterior) * Multiplicador + EMA_anterior
                    currentEma = (candles[i].Close - currentEma.Value) * multiplier + currentEma.Value;
                    emas.Add(currentEma);
                }
            }
            return emas;
        }

        /// <summary>
        /// Calcula o Índice de Força Relativa (RSI) com suavização de Wilder.
        /// A lista de saída tem exatamente candles.Count elementos; os primeiros 'period'
        /// permanecem nulos (warm-up) e o primeiro valor válido aparece no índice 'period'.
        /// </summary>
        public static List<decimal?> CalculateRSI(List<Candle> candles, int period = 14)
        {
            ValidatePeriod(period);

            var rsis = new List<decimal?>();
            if (IsEmptyOrInvalid(candles)) return rsis;

            int n = candles.Count;
            var gains = new decimal[n];
            var losses = new decimal[n];

            for (int i = 1; i < n; i++)
            {
                decimal diff = candles[i].Close - candles[i - 1].Close;
                gains[i] = diff > 0 ? diff : 0;
                losses[i] = diff < 0 ? -diff : 0;
            }

            // Warm-up: índices 0..period-1 nulos; saída sempre alinhada aos candles
            var result = new decimal?[n];
            if (n <= period) return new List<decimal?>(result);

            // Média inicial (SMA dos ganhos/perdas das diferenças 1..period)
            decimal avgGain = 0;
            decimal avgLoss = 0;
            for (int i = 1; i <= period; i++)
            {
                avgGain += gains[i];
                avgLoss += losses[i];
            }
            avgGain /= period;
            avgLoss /= period;

            result[period] = RsiFromAverages(avgGain, avgLoss);

            // Suavização de Wilder para os demais candles
            for (int i = period + 1; i < n; i++)
            {
                avgGain = (avgGain * (period - 1) + gains[i]) / period;
                avgLoss = (avgLoss * (period - 1) + losses[i]) / period;
                result[i] = RsiFromAverages(avgGain, avgLoss);
            }

            return new List<decimal?>(result);
        }

        /// <summary>
        /// Calcula as Bandas de Bollinger.
        /// Nota: utiliza desvio padrão POPULACIONAL (divisão por 'period', não por 'period - 1')
        /// de forma consistente em toda a janela.
        /// </summary>
        public static List<BollingerBandsResult> CalculateBollingerBands(List<Candle> candles, int period = 20, decimal stdDevMultiplier = 2.0m)
        {
            ValidatePeriod(period);

            var results = new List<BollingerBandsResult>();
            if (IsEmptyOrInvalid(candles)) return results;

            for (int i = 0; i < candles.Count; i++)
            {
                if (i < period - 1)
                {
                    results.Add(new BollingerBandsResult { UpperBand = null, MiddleBand = null, LowerBand = null });
                    continue;
                }

                decimal sum = 0;
                for (int j = i - period + 1; j <= i; j++)
                {
                    sum += candles[j].Close;
                }
                decimal middle = sum / period;

                double varianceSum = 0;
                for (int j = i - period + 1; j <= i; j++)
                {
                    double diff = (double)(candles[j].Close - middle);
                    varianceSum += diff * diff;
                }
                // Desvio padrão populacional: denominador = period
                decimal stdDev = (decimal)Math.Sqrt(varianceSum / period);

                results.Add(new BollingerBandsResult
                {
                    MiddleBand = middle,
                    UpperBand = middle + stdDevMultiplier * stdDev,
                    LowerBand = middle - stdDevMultiplier * stdDev
                });
            }
            return results;
        }

        /// <summary>
        /// Calcula o Average True Range (ATR) com suavização de Wilder.
        /// </summary>
        public static List<decimal?> CalculateATR(List<Candle> candles, int period = 14)
        {
            ValidatePeriod(period);

            var atrList = new List<decimal?>();
            if (IsEmptyOrInvalid(candles)) return atrList;

            var tr = new decimal[candles.Count];
            tr[0] = Math.Max(candles[0].High - candles[0].Low, 0m);
            for (int i = 1; i < candles.Count; i++)
            {
                decimal highLow = Math.Max(candles[i].High - candles[i].Low, 0m);
                decimal highPrevClose = Math.Abs(candles[i].High - candles[i - 1].Close);
                decimal lowPrevClose = Math.Abs(candles[i].Low - candles[i - 1].Close);
                tr[i] = Math.Max(highLow, Math.Max(highPrevClose, lowPrevClose));
            }

            decimal sumTr = 0;
            for (int i = 0; i < candles.Count; i++)
            {
                if (i < period - 1)
                {
                    atrList.Add(null);
                }
                else if (i == period - 1)
                {
                    for (int j = 0; j < period; j++)
                    {
                        sumTr += tr[j];
                    }
                    atrList.Add(sumTr / period);
                }
                else
                {
                    decimal prevAtr = atrList[i - 1].Value;
                    atrList.Add((prevAtr * (period - 1) + tr[i]) / period);
                }
            }
            return atrList;
        }

        /// <summary>
        /// Calcula MACD: diferença entre duas EMA e linha de sinal (EMA da linha MACD).
        /// </summary>
        public static List<MacdResult> CalculateMACD(List<Candle> candles, int fastPeriod = 12, int slowPeriod = 26, int signalPeriod = 9)
        {
            ValidatePeriod(fastPeriod, nameof(fastPeriod));
            ValidatePeriod(slowPeriod, nameof(slowPeriod));
            ValidatePeriod(signalPeriod, nameof(signalPeriod));

            var results = new List<MacdResult>();
            if (IsEmptyOrInvalid(candles)) return results;

            var fastEma = CalculateEMA(candles, fastPeriod);
            var slowEma = CalculateEMA(candles, slowPeriod);

            var macdLines = new List<decimal?>();
            for (int i = 0; i < candles.Count; i++)
            {
                macdLines.Add(fastEma[i].HasValue && slowEma[i].HasValue
                    ? fastEma[i].Value - slowEma[i].Value
                    : (decimal?)null);
            }

            var signalLines = CalculateEMAOfList(macdLines, signalPeriod);

            for (int i = 0; i < candles.Count; i++)
            {
                if (macdLines[i].HasValue && signalLines[i].HasValue)
                {
                    results.Add(new MacdResult
                    {
                        MacdLine = macdLines[i].Value,
                        SignalLine = signalLines[i].Value,
                        Histogram = macdLines[i].Value - signalLines[i].Value
                    });
                }
                else
                {
                    results.Add(new MacdResult { MacdLine = null, SignalLine = null, Histogram = null });
                }
            }
            return results;
        }

        private static List<decimal?> CalculateEMAOfList(List<decimal?> values, int period)
        {
            ValidatePeriod(period);

            var emas = new List<decimal?>();
            if (values == null || values.Count == 0) return emas;

            decimal multiplier = 2.0m / (period + 1);
            decimal? currentEma = null;

            int firstValidIndex = -1;
            int count = 0;
            for (int i = 0; i < values.Count; i++)
            {
                if (values[i].HasValue)
                {
                    count++;
                    if (count == period)
                    {
                        firstValidIndex = i;
                        break;
                    }
                }
            }

            for (int i = 0; i < values.Count; i++)
            {
                if (firstValidIndex == -1 || i < firstValidIndex)
                {
                    emas.Add(null);
                }
                else if (i == firstValidIndex)
                {
                    decimal sum = 0;
                    int found = 0;
                    for (int j = i; j >= 0 && found < period; j--)
                    {
                        if (values[j].HasValue)
                        {
                            sum += values[j].Value;
                            found++;
                        }
                    }
                    currentEma = sum / period;
                    emas.Add(currentEma);
                }
                else
                {
                    if (values[i].HasValue)
                    {
                        currentEma = (values[i].Value - currentEma.Value) * multiplier + currentEma.Value;
                        emas.Add(currentEma);
                    }
                    else
                    {
                        emas.Add(null);
                    }
                }
            }
            return emas;
        }

        /// <summary>
        /// Calcula o ADX com suavização de Wilder, sem look-ahead.
        /// Warm-up: primeiras 'period' posições nulas. DX calculado de 'period' a n-1 usando
        /// apenas candles até o índice atual. O primeiro ADX é a média dos primeiros 'period'
        /// valores de DX (índice 2*period - 1); depois aplica-se a suavização de Wilder.
        /// </summary>
        public static List<decimal?> CalculateADX(List<Candle> candles, int period = 14)
        {
            ValidatePeriod(period);

            var adxList = new List<decimal?>();
            if (IsEmptyOrInvalid(candles)) return adxList;

            int n = candles.Count;
            // Lista já alinhada aos candles; posições de warm-up permanecem nulas
            adxList.AddRange(new decimal?[n]);

            var tr = new decimal[n];
            var plusDM = new decimal[n];
            var minusDM = new decimal[n];

            tr[0] = Math.Max(candles[0].High - candles[0].Low, 0m);
            plusDM[0] = 0;
            minusDM[0] = 0;

            for (int i = 1; i < n; i++)
            {
                decimal highLow = Math.Max(candles[i].High - candles[i].Low, 0m);
                decimal highPrevClose = Math.Abs(candles[i].High - candles[i - 1].Close);
                decimal lowPrevClose = Math.Abs(candles[i].Low - candles[i - 1].Close);
                tr[i] = Math.Max(highLow, Math.Max(highPrevClose, lowPrevClose));

                decimal upMove = candles[i].High - candles[i - 1].High;
                decimal downMove = candles[i - 1].Low - candles[i].Low;

                plusDM[i] = upMove > downMove && upMove > 0 ? upMove : 0;
                minusDM[i] = downMove > upMove && downMove > 0 ? downMove : 0;
            }

            if (n <= period) return adxList;

            var smoothedTr = new decimal[n];
            var smoothedPlusDm = new decimal[n];
            var smoothedMinusDm = new decimal[n];
            var dx = new decimal?[n];

            // Primeira soma: TR/DM dos índices 1..period (primeiro DX no índice 'period')
            decimal trSum = 0, plusSum = 0, minusSum = 0;
            for (int i = 1; i <= period; i++)
            {
                trSum += tr[i];
                plusSum += plusDM[i];
                minusSum += minusDM[i];
            }

            smoothedTr[period] = trSum;
            smoothedPlusDm[period] = plusSum;
            smoothedMinusDm[period] = minusSum;
            dx[period] = CalculateDx(plusSum, minusSum, trSum);

            for (int i = period + 1; i < n; i++)
            {
                smoothedTr[i] = smoothedTr[i - 1] - (smoothedTr[i - 1] / period) + tr[i];
                smoothedPlusDm[i] = smoothedPlusDm[i - 1] - (smoothedPlusDm[i - 1] / period) + plusDM[i];
                smoothedMinusDm[i] = smoothedMinusDm[i - 1] - (smoothedMinusDm[i - 1] / period) + minusDM[i];
                dx[i] = CalculateDx(smoothedPlusDm[i], smoothedMinusDm[i], smoothedTr[i]);
            }

            int firstAdxIndex = 2 * period - 1;
            if (n > firstAdxIndex)
            {
                // Primeiro ADX = média dos primeiros 'period' valores de DX
                decimal dxSum = 0;
                for (int i = period; i <= firstAdxIndex; i++)
                {
                    dxSum += dx[i].Value;
                }
                adxList[firstAdxIndex] = dxSum / period;

                // Suavização de Wilder: ADX[i] usa somente DX até i
                for (int i = firstAdxIndex + 1; i < n; i++)
                {
                    adxList[i] = (adxList[i - 1].Value * (period - 1) + dx[i].Value) / period;
                }
            }

            return adxList;
        }

        /// <summary>
        /// DX = |+DI - -DI| / (+DI + -DI) * 100, com proteção contra divisão por zero.
        /// </summary>
        private static decimal CalculateDx(decimal smoothedPlusDm, decimal smoothedMinusDm, decimal smoothedTr)
        {
            if (smoothedTr <= 0) return 0m;

            decimal plusDi = (smoothedPlusDm / smoothedTr) * 100m;
            decimal minusDi = (smoothedMinusDm / smoothedTr) * 100m;
            decimal sumDi = plusDi + minusDi;

            return sumDi == 0 ? 0m : (Math.Abs(plusDi - minusDi) / sumDi) * 100m;
        }

        public static IndicatorData CalculateAll(List<Candle> candles)
        {
            // Entrada vazia: retorna estruturas vazias em vez de propagar nulos
            if (candles == null || candles.Count == 0)
            {
                return new IndicatorData
                {
                    Rsi = new List<decimal?>(),
                    SmaShort = new List<decimal?>(),
                    SmaMedium = new List<decimal?>(),
                    SmaLong = new List<decimal?>(),
                    EmaMacro = new List<decimal?>(),
                    BollingerBands = new List<BollingerBandsResult>(),
                    Atr = new List<decimal?>(),
                    Macd = new List<MacdResult>(),
                    Adx = new List<decimal?>()
                };
            }

            return new IndicatorData
            {
                Rsi = CalculateRSI(candles, TradingConfig.RsiPeriod),
                SmaShort = CalculateSMA(candles, TradingConfig.SmaShortPeriod),
                SmaMedium = CalculateSMA(candles, TradingConfig.SmaMediumPeriod),
                SmaLong = CalculateSMA(candles, TradingConfig.SmaLongPeriod),
                EmaMacro = CalculateEMA(candles, TradingConfig.EmaMacroPeriod),
                BollingerBands = CalculateBollingerBands(candles, TradingConfig.BollingerPeriod),
                Atr = CalculateATR(candles, TradingConfig.AtrPeriod),
                Macd = CalculateMACD(candles, TradingConfig.MacdFastPeriod, TradingConfig.MacdSlowPeriod, TradingConfig.MacdSignalPeriod),
                Adx = CalculateADX(candles, TradingConfig.AdxPeriod)
            };
        }
    }

    public class BollingerBandsResult
    {
        public decimal? UpperBand { get; set; }
        public decimal? MiddleBand { get; set; }
        public decimal? LowerBand { get; set; }
    }

    public class MacdResult
    {
        public decimal? MacdLine { get; set; }
        public decimal? SignalLine { get; set; }
        public decimal? Histogram { get; set; }
    }

    public class IndicatorData
    {
        public List<decimal?> Rsi { get; set; }
        public List<decimal?> SmaShort { get; set; }
        public List<decimal?> SmaMedium { get; set; }
        public List<decimal?> SmaLong { get; set; }
        public List<decimal?> EmaMacro { get; set; }
        public List<BollingerBandsResult> BollingerBands { get; set; }
        public List<decimal?> Atr { get; set; }
        public List<MacdResult> Macd { get; set; }
        public List<decimal?> Adx { get; set; }
    }
}
