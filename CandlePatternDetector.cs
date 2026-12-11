using System;
using System.Collections.Generic;
using System.Linq;
using RoboTrader.Models;
using RoboTrader.Trading;

namespace RoboTrader.Indicators
{
    public static class CandlePatternDetector
    {
        // ──────────────────────────────────────────────
        // helpers
        // ──────────────────────────────────────────────
        private static decimal Body(Candle c) => Math.Abs(c.Close - c.Open);
        private static decimal Range(Candle c) => Math.Max(c.High - c.Low, 0.0001m);
        private static decimal UpperShadow(Candle c) => c.High - Math.Max(c.Open, c.Close);
        private static decimal LowerShadow(Candle c) => Math.Min(c.Open, c.Close) - c.Low;
        private static bool IsBullish(Candle c) => c.Close > c.Open;
        private static bool IsBearish(Candle c) => c.Close < c.Open;
        private static bool IsDoji(Candle c) => Body(c) / Range(c) < 0.1m;
        private static bool GapUp(Candle prev, Candle curr) => curr.Low > prev.High;
        private static bool GapDown(Candle prev, Candle curr) => curr.High < prev.Low;

        // Denominadores simétricos: o resultado não depende da ordem dos argumentos
        private static bool SameHigh(Candle a, Candle b) =>
            Math.Abs(a.High - b.High) / Math.Max(Math.Max(Math.Abs(a.High), Math.Abs(b.High)), 0.0001m) < 0.002m;
        private static bool SameLow(Candle a, Candle b) =>
            Math.Abs(a.Low - b.Low) / Math.Max(Math.Max(Math.Abs(a.Low), Math.Abs(b.Low)), 0.0001m) < 0.002m;
        private static bool SameClose(Candle a, Candle b) =>
            Math.Abs(a.Close - b.Close) / Math.Max(Math.Max(Math.Abs(a.Close), Math.Abs(b.Close)), 0.0001m) < 0.002m;

        /// <summary>
        /// Média do corpo (ou da amplitude) no intervalo [start, start + count), limitado ao tamanho da lista.
        /// </summary>
        private static decimal AverageValue(List<Candle> candles, int start, int count, bool useRange)
        {
            if (candles == null || count <= 0) return 0m;

            int from = Math.Max(0, start);
            int to = Math.Min(start + count, candles.Count);
            decimal sum = 0;
            int found = 0;

            for (int i = from; i < to; i++)
            {
                if (candles[i] == null) continue;
                sum += useRange ? Range(candles[i]) : Body(candles[i]);
                found++;
            }

            return found == 0 ? 0m : sum / found;
        }

        private static decimal AvgBody(List<Candle> candles, int start, int count) =>
            AverageValue(candles, start, count, false);

        /// <summary>
        /// Média dos corps das velas estritamente anteriores a endIdx (nunca inclui a vela atual nem futuras).
        /// </summary>
        private static decimal AvgBodyBefore(List<Candle> candles, int endIdx, int count)
        {
            int available = Math.Max(0, Math.Min(count, endIdx));
            return AvgBody(candles, endIdx - available, available);
        }

        /// <summary>
        /// Média das amplitudes das velas estritamente anteriores a endIdx (sem look-ahead).
        /// </summary>
        private static decimal AvgRangeBefore(List<Candle> candles, int endIdx, int count)
        {
            int available = Math.Max(0, Math.Min(count, endIdx));
            return AverageValue(candles, endIdx - available, available, true);
        }

        /// <summary>
        /// 1 = uptrend, -1 = downtrend, 0 = sideways
        /// </summary>
        private static int GetTrend(List<Candle> candles, int index, int lookback = 6)
        {
            if (index < lookback) return 0;
            int up = 0, dn = 0;
            for (int i = index - lookback + 1; i <= index; i++)
            {
                if (candles[i].Close > candles[i - 1].Close) up++;
                else if (candles[i].Close < candles[i - 1].Close) dn++;
            }
            if (up >= lookback * 0.66) return 1;
            if (dn >= lookback * 0.66) return -1;
            return 0;
        }

        // ──────────────────────────────────────────────
        // single-candle patterns
        // ──────────────────────────────────────────────
        private static CandlestickPatternInfo CheckSingle(Candle c, int trend, List<Candle> candles, int idx)
        {
            decimal body = Body(c);
            decimal range = Range(c);
            decimal upper = UpperShadow(c);
            decimal lower = LowerShadow(c);
            decimal avgBodyPrev = AvgBodyBefore(candles, idx, 10);

            // Doji variants
            if (IsDoji(c))
            {
                bool noUpper = upper / range < 0.1m;
                bool noLower = lower / range < 0.1m;
                if (noUpper && !noLower) return Make(CandlePatternType.DragonflyDoji, "DOJI LIBÉLULA",
                    "Preço de abertura/fechamento na máxima. Sinaliza possível reversão altista se após queda.",
                    TradeAction.Buy, PatternReliability.Media);
                if (noLower && !noUpper) return Make(CandlePatternType.GravestoneDoji, "DOJI LÁPIDE",
                    "Preço de abertura/fechamento na mínima. Sinaliza possível reversão baixista se após alta.",
                    TradeAction.Sell, PatternReliability.Media);
                return Make(CandlePatternType.Doji, "DOJI (Indecisão)",
                    "Fechamento muito próximo da abertura. Indica equilíbrio temporário de forças.",
                    TradeAction.Hold, PatternReliability.Media);
            }

            // Small-body patterns
            if (body > 0)
            {
                decimal bodyRatio = body / range;

                // Marubozu (no shadows)
                if (bodyRatio > 0.95m)
                {
                    if (IsBullish(c))
                        return Make(CandlePatternType.Marubozu, "MARUBOZU DE ALTA",
                            "Vela verde sem sombras. Forte pressão compradora do início ao fim.",
                            TradeAction.Buy, PatternReliability.Alta);
                    else
                        return Make(CandlePatternType.Marubozu, "MARUBOZU DE BAIXA",
                            "Vela vermelha sem sombras. Forte pressão vendedora do início ao fim.",
                            TradeAction.Sell, PatternReliability.Alta);
                }

                // Hammer: sombra inferior longa e corpo pequeno em relação à amplitude
                if (bodyRatio <= 0.35m && lower >= 2 * body && upper <= body * 0.3m)
                {
                    if (trend <= 0)
                        return Make(CandlePatternType.Hammer, "MARTELO",
                            "Sombra inferior longa. Forte rejeição de queda. Provável reversão altista.",
                            TradeAction.Buy, PatternReliability.Baixa);
                    else
                        return Make(CandlePatternType.HangingMan, "HOMEM ENFORCADO",
                            "Sombra inferior longa em tendência de alta. Possível exaustão compradora.",
                            TradeAction.Sell, PatternReliability.Media);
                }

                // Shooting star / inverted hammer: sombra superior longa e corpo pequeno
                if (bodyRatio <= 0.35m && upper >= 2 * body && lower <= body * 0.3m)
                {
                    if (trend <= 0)
                        return Make(CandlePatternType.InvertedHammer, "MARTELO INVERTIDO",
                            "Sombra superior longa em tendência de baixa. Compradores testam altas. Possível reversão.",
                            TradeAction.Buy, PatternReliability.Media);
                    else
                        return Make(CandlePatternType.ShootingStar, "ESTRELA CADENTE",
                            "Sombra superior longa em tendência de alta. Rejeição de preços mais altos.",
                            TradeAction.Sell, PatternReliability.Baixa);
                }

                // Spinning top (small body, moderate shadows both sides)
                if (bodyRatio < 0.3m && upper / range > 0.25m && lower / range > 0.25m)
                {
                    return Make(CandlePatternType.SpinningTop, "PEÃO (Spinning Top)",
                        "Corpo pequeno com sombras dos dois lados. Indecisão do mercado.",
                        TradeAction.Hold, PatternReliability.Baixa);
                }

                // Long shadows
                if ((upper >= 3 * body || lower >= 3 * body) && bodyRatio < 0.4m)
                {
                    if (upper > lower)
                        return Make(CandlePatternType.LongUpperShadow, "SOMBRA SUPERIOR LONGA",
                            "Sombra superior muito maior que o corpo. Rejeição de altas.",
                            TradeAction.Sell, PatternReliability.Baixa);
                    else
                        return Make(CandlePatternType.LongLowerShadow, "SOMBRA INFERIOR LONGA",
                            "Sombra inferior muito maior que o corpo. Rejeição de quedas.",
                            TradeAction.Buy, PatternReliability.Baixa);
                }
            }

            // Short day: corpo e amplitude pequenos face à média das velas anteriores
            decimal avgRangePrev = AvgRangeBefore(candles, idx, 10);
            if (avgBodyPrev > 0 && avgRangePrev > 0
                && body < avgBodyPrev * 0.5m && range < avgRangePrev * 0.5m)
            {
                return Make(CandlePatternType.ShortDay, "DIA CURTO",
                    "Vela de amplitude muito pequena. Baixa volatilidade, estabilidade.",
                    TradeAction.Hold, PatternReliability.Baixa);
            }

            // Long day / Force candle (body >> average)
            if (avgBodyPrev > 0 && body >= 2.5m * avgBodyPrev)
            {
                if (IsBullish(c))
                    return Make(CandlePatternType.BullishForceCandle, "VELA DE FORÇA (ALTA)",
                        "Corpo muito maior que a média. Forte pressão compradora com aumento de volatilidade.",
                        TradeAction.Buy, PatternReliability.Alta);
                else
                    return Make(CandlePatternType.BearishForceCandle, "VELA DE FORÇA (BAIXA)",
                        "Corpo muito maior que a média. Forte pressão vendedora com aumento de volatilidade.",
                        TradeAction.Sell, PatternReliability.Alta);
            }

            return null;
        }

        // ──────────────────────────────────────────────
        // two-candle patterns
        // ──────────────────────────────────────────────
        private static CandlestickPatternInfo CheckTwoCandle(Candle prev, Candle curr, int trend)
        {
            decimal prevBody = Body(prev);
            decimal currBody = Body(curr);
            bool prevBull = IsBullish(prev);
            bool prevBear = IsBearish(prev);
            bool currBull = IsBullish(curr);
            bool currBear = IsBearish(curr);

            // Bullish Engulfing
            if (prevBear && currBull && curr.Open <= prev.Close && curr.Close >= prev.Open)
            {
                if (curr.Close > prev.Open && curr.Open < prev.Close)
                    return Make(CandlePatternType.BullishEngulfing, "ENGOLFO DE ALTA",
                        "Vela verde engole totalmente o corpo vermelho anterior. Forte reversão altista.",
                        TradeAction.Buy, PatternReliability.Media);
            }

            // Bearish Engulfing
            if (prevBull && currBear && curr.Open >= prev.Close && curr.Close <= prev.Open)
            {
                if (curr.Close < prev.Open && curr.Open > prev.Close)
                    return Make(CandlePatternType.BearishEngulfing, "ENGOLFO DE BAIXA",
                        "Vela vermelha engole totalmente o corpo verde anterior. Forte reversão baixista.",
                        TradeAction.Sell, PatternReliability.Media);
            }

            // Harami (inside bar)
            if (prevBody > 0 && currBody < prevBody)
            {
                decimal prevTop = Math.Max(prev.Open, prev.Close);
                decimal prevBot = Math.Min(prev.Open, prev.Close);
                decimal currTop = Math.Max(curr.Open, curr.Close);
                decimal currBot = Math.Min(curr.Open, curr.Close);

                if (currTop <= prevTop && currBot >= prevBot)
                {
                    if (IsDoji(curr))
                    {
                        if (prevBear)
                            return Make(CandlePatternType.BullishHaramiCross, "HARAMI DE ALTA (Doji)",
                                "Doji dentro de grande corpo vermelho. Perda total de momentum de queda.",
                                TradeAction.Buy, PatternReliability.Baixa);
                        else
                            return Make(CandlePatternType.BearishHaramiCross, "HARAMI DE BAIXA (Doji)",
                                "Doji dentro de grande corpo verde. Perda total de momentum de alta.",
                                TradeAction.Sell, PatternReliability.Baixa);
                    }

                    if (prevBear && currBull)
                        return Make(CandlePatternType.BullishHarami, "HARAMI DE ALTA",
                            "Pequeno corpo verde contido no corpo vermelho anterior. Perda de força vendedora.",
                            TradeAction.Buy, PatternReliability.Baixa);
                    if (prevBull && currBear)
                        return Make(CandlePatternType.BearishHarami, "HARAMI DE BAIXA",
                            "Pequeno corpo vermelho contido no corpo verde anterior. Perda de força compradora.",
                            TradeAction.Sell, PatternReliability.Baixa);
                }
            }

            // Piercing line: somente após queda (tendência de baixa ou lateral)
            if (trend <= 0 && prevBear && currBull && curr.Open < prev.Close
                && curr.Close > (prev.Open + prev.Close) / 2m
                && curr.Close < prev.Open)
            {
                return Make(CandlePatternType.PiercingLine, "PIERCING LINE (Padrão Perfurante)",
                    "Vela verde fecha acima do meio do corpo vermelho anterior. Reversão altista.",
                    TradeAction.Buy, PatternReliability.Media);
            }

            // Dark cloud cover: somente após alta (tendência de alta ou lateral)
            if (trend >= 0 && prevBull && currBear && curr.Open > prev.Close
                && curr.Close < (prev.Open + prev.Close) / 2m
                && curr.Close > prev.Open)
            {
                return Make(CandlePatternType.DarkCloudCover, "NUVEM NEGRA (Dark Cloud Cover)",
                    "Vela vermelha penetra mais da metade do corpo verde anterior. Reversão baixista.",
                    TradeAction.Sell, PatternReliability.Media);
            }

            // Kickers (gap + opposite color)
            if (GapDown(prev, curr) && currBull && prevBear)
            {
                return Make(CandlePatternType.BullishKicker, "CHUTE DE ALTA (Kicker)",
                    "Gap de baixa seguido de vela verde. Mudança radical de sentimento para alta.",
                    TradeAction.Buy, PatternReliability.Alta);
            }
            if (GapUp(prev, curr) && currBear && prevBull)
            {
                return Make(CandlePatternType.BearishKicker, "CHUTE DE QUEDA (Kicker)",
                    "Gap de alta seguido de vela vermelha. Mudança radical de sentimento para baixa.",
                    TradeAction.Sell, PatternReliability.Alta);
            }

            // Tweezer top: máximas iguais após alta, com reversão baixista confirmada
            if (SameHigh(prev, curr) && trend == 1 && IsBullish(prev) && IsBearish(curr) && curr.Close < prev.Close)
            {
                return Make(CandlePatternType.TweezerTop, "PINÇA DE TOPO",
                    "Duas velas com a mesma máxima em tendência de alta. Possível reversão baixista.",
                    TradeAction.Sell, PatternReliability.Media);
            }

            // Tweezer bottom: mínimas iguais após queda, com reversão altista confirmada
            if (SameLow(prev, curr) && trend == -1 && IsBearish(prev) && IsBullish(curr) && curr.Close > prev.Close)
            {
                return Make(CandlePatternType.TweezerBottom, "PINÇA DE FUNDO",
                    "Duas velas com a mesma mínima em tendência de baixa. Possível reversão altista.",
                    TradeAction.Buy, PatternReliability.Media);
            }

            return null;
        }

        // ──────────────────────────────────────────────
        // three-candle patterns
        // ──────────────────────────────────────────────
        private static CandlestickPatternInfo CheckThreeCandle(Candle c1, Candle c2, Candle c3, List<Candle> candles, int idx)
        {
            bool b1 = IsBullish(c1), b2 = IsBullish(c2), b3 = IsBullish(c3);
            bool r1 = IsBearish(c1), r2 = IsBearish(c2), r3 = IsBearish(c3);
            // Janela apenas antes do início do padrão (idx - 2), sem velas futuras
            decimal avgB = AvgBodyBefore(candles, idx - 2, 10);

            // 3 Black Crows (three long red, each lower than previous)
            if (r1 && r2 && r3
                && Body(c1) > avgB * 0.8m && Body(c2) > avgB * 0.8m && Body(c3) > avgB * 0.8m
                && c2.Close < c1.Close && c3.Close < c2.Close
                && c2.Low < c1.Low && c3.Low < c2.Low)
            {
                return Make(CandlePatternType.ThreeBlackCrows, "3 CORVOS PRETOS (3 Black Crows)",
                    "Três velas vermelhas longas e consecutivas com mínimas decrescentes. Reversão baixista forte.",
                    TradeAction.Sell, PatternReliability.Alta);
            }

            // 3 White Soldiers (three long green, each higher than previous)
            if (b1 && b2 && b3
                && Body(c1) > avgB * 0.8m && Body(c2) > avgB * 0.8m && Body(c3) > avgB * 0.8m
                && c2.Close > c1.Close && c3.Close > c2.Close
                && c2.High > c1.High && c3.High > c2.High)
            {
                return Make(CandlePatternType.ThreeWhiteSoldiers, "3 SOLDADOS BRANCOS (3 White Soldiers)",
                    "Três velas verdes longas e consecutivas com máximas crescentes. Reversão altista forte.",
                    TradeAction.Buy, PatternReliability.Alta);
            }

            // Morning Star / Evening Star
            bool c1Long = Body(c1) > avgB * 1.2m;
            bool c3Long = Body(c3) > avgB * 1.2m;

            // Morning Star (long red, small body/doji, long green)
            if (c1Long && r1 && c3Long && b3
                && Body(c2) < avgB * 0.5m
                && c2.Low < c1.Low && c3.Close > c1.Close)
            {
                if (IsDoji(c2))
                    return Make(CandlePatternType.MorningStarDoji, "ESTRELA DA MANHÃ (Morning Star)",
                        "Vela vermelha longa, doji, vela verde longa. Reversão altista após exaustão baixista.",
                        TradeAction.Buy, PatternReliability.Alta);
            }

            // Evening Star (long green, small body/doji, long red)
            if (c1Long && b1 && c3Long && r3
                && Body(c2) < avgB * 0.5m
                && c2.High > c1.High && c3.Close < c1.Close)
            {
                if (IsDoji(c2))
                    return Make(CandlePatternType.EveningStarDoji, "ESTRELA DA NOITE (Evening Star)",
                        "Vela verde longa, doji, vela vermelha longa. Reversão baixista após exaustão altista.",
                        TradeAction.Sell, PatternReliability.Alta);
            }

            // Abandoned Baby (gapped doji between opposite candles)
            if (IsDoji(c2) && c1Long && c3Long)
            {
                if (r1 && b3 && GapDown(c1, c2) && GapUp(c2, c3))
                    return Make(CandlePatternType.AbandonedBabyBullish, "BEBÊ ABANDONADO DE ALTA",
                        "Gap baixista, doji isolado, gap altista. Forte reversão altista.",
                        TradeAction.Buy, PatternReliability.Alta);
                if (b1 && r3 && GapUp(c1, c2) && GapDown(c2, c3))
                    return Make(CandlePatternType.AbandonedBabyBearish, "BEBÊ ABANDONADO DE BAIXA",
                        "Gap altista, doji isolado, gap baixista. Forte reversão baixista.",
                        TradeAction.Sell, PatternReliability.Alta);
            }

            // 3 Inside Up (harami de alta devidamente contido + confirmação acima do corpo da 1ª vela)
            decimal c1Top = Math.Max(c1.Open, c1.Close);
            decimal c1Bot = Math.Min(c1.Open, c1.Close);
            decimal c2Top = Math.Max(c2.Open, c2.Close);
            decimal c2Bot = Math.Min(c2.Open, c2.Close);
            if (r1 && b2 && b3
                && c2Top <= c1Top && c2Bot >= c1Bot && c2Top < c1Top
                && c3.Close > c1Top && c3.Close > c2.Close)
            {
                return Make(CandlePatternType.ThreeInsideUp, "3 POR DENTRO DE ALTA (3 Inside Up)",
                    "Harami de alta seguido de vela verde que supera a abertura da primeira. Reversão altista confirmada.",
                    TradeAction.Buy, PatternReliability.Alta);
            }

            // 3 Outside Down (engulfing + lower close)
            if (b1 && r2 && r3
                && c2.Open >= c1.Close && c2.Close <= c1.Open
                && c3.Close < c2.Close && c3.Close < c1.Close)
            {
                return Make(CandlePatternType.ThreeOutsideDown, "3 POR FORA DE BAIXA (3 Outside Down)",
                    "Engolfo de baixa seguido de vela vermelha que confirma reversão.",
                    TradeAction.Sell, PatternReliability.Alta);
            }

            // Upside Gap Two Crows (gap up, red candle, then red candle that opens inside first red)
            if (b1 && r2 && r3 && GapUp(c1, c2)
                && c3.Open > c2.Close && c3.Close < c2.Open
                && c3.Close > c1.Close)
            {
                return Make(CandlePatternType.UpsideGapTwoCrows, "GAP DE ALTA COM 2 CORVOS",
                    "Gap altista, duas velas vermelhas consecutivas. Exaustão compradora, possível reversão baixista.",
                    TradeAction.Sell, PatternReliability.Media);
            }

            // Bullish Tasuki Gap: gap de alta, 3ª vela vermelha que fecha acima do gap sem preenchê-lo
            if (b1 && b2 && r3 && GapUp(c1, c2)
                && c3.Open > c2.Open && c3.Open < c2.Close
                && c3.Close > c1.High && c3.Close < c3.Open)
            {
                return Make(CandlePatternType.BullishTasukiGap, "GAP DE ALTA TASUKI",
                    "Gap altista, vela vermelha não fecha o gap. Continuação de alta.",
                    TradeAction.Buy, PatternReliability.Media);
            }

            // Bearish Tasuki Gap: gap de baixa, 3ª vela verde que fecha abaixo do gap sem preenchê-lo
            if (r1 && r2 && b3 && GapDown(c1, c2)
                && c3.Open < c2.Open && c3.Open > c2.Close
                && c3.Close < c1.Low && c3.Close > c3.Open)
            {
                return Make(CandlePatternType.BearishTasukiGap, "GAP DE BAIXA TASUKI",
                    "Gap baixista, vela verde não fecha o gap. Continuação de baixa.",
                    TradeAction.Sell, PatternReliability.Media);
            }

            return null;
        }

        // ──────────────────────────────────────────────
        // five-candle patterns
        // ──────────────────────────────────────────────
        private static CandlestickPatternInfo CheckFiveCandle(List<Candle> candles, int idx)
        {
            if (idx < 4) return null;
            var c1 = candles[idx - 4];
            var c2 = candles[idx - 3];
            var c3 = candles[idx - 2];
            var c4 = candles[idx - 1];
            var c5 = candles[idx];
            // Janela apenas antes do início do padrão (idx - 4)
            decimal avgB = AvgBodyBefore(candles, idx - 4, 10);

            // Rising Three Methods (bullish continuation)
            // long green, 3 small reds inside its range, long green breaking higher
            if (IsBullish(c1) && Body(c1) > avgB * 1.2m
                && IsBearish(c2) && IsBearish(c3) && IsBearish(c4)
                && Body(c2) < Body(c1) * 0.6m
                && Body(c3) < Body(c1) * 0.6m
                && Body(c4) < Body(c1) * 0.6m
                && c2.Low > c1.Low && c4.High < c1.High
                && IsBullish(c5) && c5.Close > c1.High)
            {
                return Make(CandlePatternType.RisingThreeMethods, "PADRÃO DE ALTA DE 3 DIAS (Rising Three Methods)",
                    "Vela verde longa, 3 pequenas vermelhas laterais, nova verde acima. Continuação altista.",
                    TradeAction.Buy, PatternReliability.Alta);
            }

            // Falling Three Methods (bearish continuation)
            // long red, 3 small greens inside its range, long red breaking lower
            if (IsBearish(c1) && Body(c1) > avgB * 1.2m
                && IsBullish(c2) && IsBullish(c3) && IsBullish(c4)
                && Body(c2) < Body(c1) * 0.6m
                && Body(c3) < Body(c1) * 0.6m
                && Body(c4) < Body(c1) * 0.6m
                && c2.High < c1.High && c4.Low > c1.Low
                && IsBearish(c5) && c5.Close < c1.Low)
            {
                return Make(CandlePatternType.FallingThreeMethods, "PADRÃO DE BAIXA DE 3 DIAS (Falling Three Methods)",
                    "Vela vermelha longa, 3 pequenas verdes laterais, nova vermelha abaixo. Continuação baixista.",
                    TradeAction.Sell, PatternReliability.Alta);
            }

            return null;
        }

        // ──────────────────────────────────────────────
        // multi-candle patterns (strike, sandwich)
        // ──────────────────────────────────────────────
        private static CandlestickPatternInfo CheckMultiCandle(List<Candle> candles, int idx)
        {
            // Padrão mais curto aqui usa idx-2..idx (Stick Sandwich)
            if (idx < 2) return null;

            // Média de referência: apenas velas estritamente anteriores ao início do padrão (idx - 3)
            decimal avgB = AvgBodyBefore(candles, idx - 3, 10);

            // Bullish Strike: pequenas velas vermelhas (idx-3..idx-1) então uma grande verde
            if (idx >= 4 && avgB > 0)
            {
                bool smallReds = true;
                for (int i = idx - 3; i <= idx - 1; i++)
                {
                    // Corpo pequeno, porém não nulo, em relação à média anterior
                    decimal body = Body(candles[i]);
                    if (!IsBearish(candles[i]) || body <= 0 || body >= avgB * 0.3m)
                    { smallReds = false; break; }
                }
                if (smallReds && IsBullish(candles[idx]) && Body(candles[idx]) > avgB * 1.5m)
                {
                    return Make(CandlePatternType.BullishStrike, "STRIKE DE ALTA",
                        "Pequenas velas vermelhas seguidas por uma grande vela verde. Rompimento comprador súbito.",
                        TradeAction.Buy, PatternReliability.Alta);
                }
            }

            // Bearish Strike: pequenas velas verdes (idx-3..idx-1) então uma grande vermelha
            if (idx >= 4 && avgB > 0)
            {
                bool smallGreens = true;
                for (int i = idx - 3; i <= idx - 1; i++)
                {
                    decimal body = Body(candles[i]);
                    if (!IsBullish(candles[i]) || body <= 0 || body >= avgB * 0.3m)
                    { smallGreens = false; break; }
                }
                if (smallGreens && IsBearish(candles[idx]) && Body(candles[idx]) > avgB * 1.5m)
                {
                    return Make(CandlePatternType.BearishStrike, "STRIKE DE BAIXA",
                        "Pequenas velas verdes seguidas por uma grande vela vermelha. Rompimento vendedor súbito.",
                        TradeAction.Sell, PatternReliability.Alta);
                }
            }

            // Stick Sandwich (red, green, red with equal closes)
            if (idx >= 2)
            {
                var c1 = candles[idx - 2];
                var c2 = candles[idx - 1];
                var c3 = candles[idx];
                if (IsBearish(c1) && IsBullish(c2) && IsBearish(c3)
                    && SameClose(c1, c3)
                    && c2.Close > c1.Close && c2.Close < c1.Open)
                {
                    return Make(CandlePatternType.StickSandwich, "VELA PRENSADA (Stick Sandwich)",
                        "Vela verde entre duas vermelhas com fechamentos iguais. Suporte em ação, possível reversão altista.",
                        TradeAction.Buy, PatternReliability.Media);
                }
            }

            // Island Reversal removido: a confirmação exigia candles[idx + 1] (look-ahead).
            // Sem a vela seguinte não é possível confirmar o segundo gap no índice atual,
            // portanto BullishIslandReversal / BearishIslandReversal não são mais emitidos.

            return null;
        }

        // ──────────────────────────────────────────────
        // main entry point
        // ──────────────────────────────────────────────
        public static CandlestickPatternInfo IdentifyPattern(List<Candle> candles, int index = -1)
        {
            if (candles == null || candles.Count < 2)
                return CandlestickPatternInfo.Empty;

            int lastIdx = index == -1 ? candles.Count - 1 : index;
            if (lastIdx < 1 || lastIdx >= candles.Count)
                return CandlestickPatternInfo.Empty;

            // Valida somente a janela que será lida (no máximo 16 velas até lastIdx)
            int from = Math.Max(0, lastIdx - 15);
            for (int i = from; i <= lastIdx; i++)
            {
                if (candles[i] == null) return CandlestickPatternInfo.Empty;
            }

            var current = candles[lastIdx];
            int trend = GetTrend(candles, lastIdx);

            // Collect candidate patterns (highest complexity first)
            var candidates = new List<CandlestickPatternInfo>();

            // 5-candle
            var five = CheckFiveCandle(candles, lastIdx);
            if (five != null) candidates.Add(five);

            // 3-candle (need at least index 2)
            if (lastIdx >= 2)
            {
                var three = CheckThreeCandle(candles[lastIdx - 2], candles[lastIdx - 1], current, candles, lastIdx);
                if (three != null) candidates.Add(three);
            }

            // Multi-candle (strike, sandwich)
            var multi = CheckMultiCandle(candles, lastIdx);
            if (multi != null) candidates.Add(multi);

            // 2-candle
            if (lastIdx >= 1)
            {
                var two = CheckTwoCandle(candles[lastIdx - 1], current, trend);
                if (two != null) candidates.Add(two);
            }

            // Single-candle (lowest priority)
            var single = CheckSingle(current, trend, candles, lastIdx);
            if (single != null) candidates.Add(single);

            // Desempate determinístico: Score (maior primeiro), depois Type e Name
            if (candidates.Count > 0)
            {
                return candidates
                    .OrderByDescending(c => c.Score)
                    .ThenBy(c => c.Type)
                    .ThenBy(c => c.Name, StringComparer.Ordinal)
                    .First();
            }

            return CandlestickPatternInfo.Empty;
        }

        private static CandlestickPatternInfo Make(CandlePatternType type, string name, string desc,
            TradeAction signal, PatternReliability reliability)
        {
            return new CandlestickPatternInfo
            {
                Type = type,
                Name = name,
                Description = desc,
                Signal = signal,
                Reliability = reliability
            };
        }
    }
}
