using System;
using System.Collections.Generic;
using RoboTrader.Models;
using RoboTrader.Indicators;
using RoboTrader.Ai;
using RoboTrader.Models;

namespace RoboTrader.Trading
{
    public enum TradeAction
    {
        Buy,
        Sell,
        Hold
    }

    public enum StrategyType
    {
        TechnicalOnly,
        AiOnly,
        Ensemble,
        DeepEnsemble
    }

    public class Strategy
    {
        public static int RSI_PERIOD => TradingConfig.RsiPeriod;
        public static int SMA_SHORT_PERIOD => TradingConfig.SmaShortPeriod;
        public static int SMA_MEDIUM_PERIOD => TradingConfig.SmaMediumPeriod;
        public static int SMA_LONG_PERIOD => TradingConfig.SmaLongPeriod;
        public static int EMA_MACRO_PERIOD => TradingConfig.EmaMacroPeriod;

        public static double[] ExtractFeatures(List<Candle> candles, IndicatorData ind, int index)
        {
            int minPeriod = Math.Max(TradingConfig.EmaMacroPeriod, 30);
            if (index < minPeriod || index >= candles.Count)
                return null;

            if (ind.Rsi[index] == null ||
                ind.EmaMacro[index] == null ||
                ind.BollingerBands[index] == null ||
                ind.BollingerBands[index].UpperBand == null ||
                ind.BollingerBands[index].LowerBand == null ||
                ind.BollingerBands[index].MiddleBand == null ||
                ind.Atr[index] == null ||
                ind.Macd[index] == null ||
                ind.Macd[index].Histogram == null ||
                ind.Adx[index] == null)
            {
                return null;
            }

            double closePrice = (double)candles[index].Close;

            double priceEma = (closePrice / (double)ind.EmaMacro[index].Value) - 1.0;

            double rsi = ((double)ind.Rsi[index].Value / 50.0) - 1.0;

            double atrNorm = Math.Clamp((double)ind.Atr[index].Value / closePrice * 20.0, -1.0, 1.0);

            double volumeRatio = 0.0;
            int volSumCount = 0;
            decimal volSum = 0;
            for (int k = Math.Max(0, index - 10); k < index; k++)
            {
                volSum += candles[k].Volume;
                volSumCount++;
            }
            if (volSumCount > 0 && volSum > 0)
            {
                decimal avgVol = volSum / volSumCount;
                double ratio = Math.Clamp((double)(candles[index].Volume / avgVol), 0.0, 3.0);
                volumeRatio = (ratio / 1.5) - 1.0;
            }

            double macdHist = Math.Clamp((double)ind.Macd[index].Histogram.Value / closePrice * 100.0, -1.0, 1.0);

            double upperBand = (double)ind.BollingerBands[index].UpperBand.Value;
            double lowerBand = (double)ind.BollingerBands[index].LowerBand.Value;
            double middleBand = (double)ind.BollingerBands[index].MiddleBand.Value;

            double bbUpperDist = Math.Clamp((closePrice - upperBand) / closePrice * 10.0, -1.0, 1.0);
            double bbLowerDist = Math.Clamp((closePrice - lowerBand) / closePrice * 10.0, -1.0, 1.0);
            double bbWidth = Math.Clamp((upperBand - lowerBand) / middleBand * 5.0, -1.0, 1.0);

            double adxNorm = ((double)ind.Adx[index].Value / 50.0) - 1.0;

            return new double[]
            {
                priceEma,
                rsi,
                atrNorm,
                volumeRatio,
                macdHist,
                bbUpperDist,
                bbLowerDist,
                bbWidth,
                adxNorm
            };
        }

        /// <summary>
        /// Avalia as condições de mercado usando padrões de candlestick (TechnicalOnly)
        /// ou combinando com IA (Ensemble).
        /// </summary>
        public static TradeAction GetSignal(
            StrategyType type,
            List<Candle> candles,
            IndicatorData ind,
            int index,
            NeuralNetwork brain,
            out double aiConfidence,
            NeuralNetwork candleBrain = null,
            NeuralNetwork ensembleBrain = null,
            FeatureNormalizer candleNormalizer = null,
            FeatureNormalizer normalizer = null)
        {
            return GetSignal(type, candles, ind, index, brain, out aiConfidence, out _, candleBrain, ensembleBrain, candleNormalizer, normalizer);
        }

        public static TradeAction GetSignal(
            StrategyType type,
            List<Candle> candles,
            IndicatorData ind,
            int index,
            NeuralNetwork brain,
            out double aiConfidence,
            out string reasoning,
            NeuralNetwork candleBrain = null,
            NeuralNetwork ensembleBrain = null,
            FeatureNormalizer candleNormalizer = null,
            FeatureNormalizer normalizer = null)
        {
            aiConfidence = 0.5;
            reasoning = "Sem justificativa.";

            int minPeriod = type == StrategyType.TechnicalOnly || type == StrategyType.DeepEnsemble ? 10
                : Math.Max(TradingConfig.EmaMacroPeriod, 30);
            if (index < minPeriod || index >= candles.Count)
                return TradeAction.Hold;

            // Candlestick pattern detection
            var patternInfo = CandlePatternDetector.IdentifyPattern(candles, index) ?? CandlestickPatternInfo.Empty;

            // AI prediction (indicator NN).
            // O modelo foi treinado com features normalizadas: aplicar a MESMA
            // transformação na inferência é obrigatório para o sinal fazer sentido.
            double aiPrediction = 0.5;
            if (brain != null)
            {
                double[] features = ExtractFeatures(candles, ind, index);
                if (features != null)
                {
                    var featureNormalizer = normalizer ?? NeuralNetwork.CurrentNormalizer;
                    double[] input = featureNormalizer != null ? featureNormalizer.Normalize(features) : features;
                    aiPrediction = Math.Clamp(brain.Predict(input), 0.0, 1.0);
                    aiConfidence = aiPrediction;
                }
            }

            // Candle NN prediction
            double candlePrediction = 0.5;
            if (candleBrain != null && candleNormalizer != null)
            {
                double[] candleFeatures = CandleFeatureExtractor.Extract(candles, index);
                if (candleFeatures != null)
                    candlePrediction = candleBrain.Predict(candleNormalizer.Normalize(candleFeatures));
            }

            // Ensemble NN prediction (meta-learner fallback)
            double ensemblePrediction = 0.5;
            if (ensembleBrain != null)
            {
                double[] metaInput = new double[] { aiPrediction, candlePrediction };
                ensemblePrediction = ensembleBrain.Predict(metaInput);
            }

            // --- Volume Confluence & Confirmation Factor (20-period Volume MA) ---
            double volumeDiscountFactor = 1.0;
            if (candles != null && index >= 20)
            {
                decimal volSum20 = 0m;
                for (int k = index - 20; k < index; k++)
                {
                    volSum20 += candles[k].Volume;
                }
                decimal avgVol20 = volSum20 / 20m;
                if (avgVol20 > 0m && candles[index].Volume < avgVol20)
                {
                    // Desconto de 25% na convicção se o volume for inferior à média dos últimos 20 candles
                    volumeDiscountFactor = 0.75;
                }
            }

            // Aplica desconto de volume nas predições das redes neurais
            if (volumeDiscountFactor < 1.0)
            {
                aiPrediction = 0.5 + (aiPrediction - 0.5) * volumeDiscountFactor;
                candlePrediction = 0.5 + (candlePrediction - 0.5) * volumeDiscountFactor;
            }

            aiConfidence = aiPrediction;

            switch (type)
            {
                case StrategyType.TechnicalOnly:
                    reasoning = $"Análise Técnica: Padrão {patternInfo.Name} (Fator Vol={volumeDiscountFactor:F2})";
                    // Exige confirmação de volume para padrões de candlestick
                    if (volumeDiscountFactor >= 1.0)
                    {
                        if (patternInfo.Signal == TradeAction.Buy)
                            return TradeAction.Buy;
                        if (patternInfo.Signal == TradeAction.Sell)
                            return TradeAction.Sell;
                    }
                    break;

                case StrategyType.AiOnly:
                    {
                        // Usa o limiar calibrado no conjunto de validação (após o treino).
                        // Sem calibração válida, mantém a faixa conservadora 70/30.
                        double calibrated = brain?.OptimalThreshold ?? 0.5;
                        double buyThresh = calibrated > 0.5 ? Math.Clamp(calibrated, 0.55, 0.90) : 0.70;
                        double sellThresh = calibrated < 0.5 ? Math.Clamp(1.0 - calibrated, 0.10, 0.45) : 0.30;
                        reasoning = $"IA Indicadores: Predição Ajustada={aiPrediction:P1} (Limiares: Compra≥{buyThresh:P0}, Venda≤{sellThresh:P0})";
                        if (aiPrediction >= buyThresh)
                            return TradeAction.Buy;
                        if (aiPrediction <= sellThresh)
                            return TradeAction.Sell;
                        break;
                    }

                case StrategyType.Ensemble:
                    int buyScore = 0;
                    int sellScore = 0;

                    // AI Indicadores contribution (limiar estrito 70% / 30%)
                    if (aiPrediction >= 0.75) buyScore += 4;
                    else if (aiPrediction >= 0.70) buyScore += 3;

                    if (aiPrediction <= 0.25) sellScore += 4;
                    else if (aiPrediction <= 0.30) sellScore += 3;

                    // Candle NN contribution (limiar estrito 70% / 30%)
                    if (candlePrediction >= 0.70) buyScore += 3;
                    else if (candlePrediction <= 0.30) sellScore += 3;

                    // Candlestick pattern contribution (exige volume suficiente)
                    if (volumeDiscountFactor >= 1.0)
                    {
                        if (patternInfo.Signal == TradeAction.Buy)
                            buyScore += patternInfo.Score;
                        else if (patternInfo.Signal == TradeAction.Sell)
                            sellScore += patternInfo.Score;
                    }

                    reasoning = $"Votação Híbrida (VolMA={volumeDiscountFactor:F2}): Score Compra={buyScore}, Venda={sellScore}";
                    if (buyScore >= 4 && sellScore < 2)
                        return TradeAction.Buy;
                    if (sellScore >= 4 && buyScore < 2)
                        return TradeAction.Sell;
                    break;

                case StrategyType.DeepEnsemble:
                    {
                        // O LLM é opcional: só é chamado se explicitamente habilitado e
                        // com chave configurada. Caso contrário, usa o meta-ensemble local.
                        if (TradingConfig.EnableOpenRouter && !string.IsNullOrWhiteSpace(TradingConfig.OpenRouterApiKey))
                        {
                            var currentCandle = index >= 0 && index < candles.Count ? candles[index] : null;
                            var openRouterRes = OpenRouterService.AnalyzeMarket(
                                aiPrediction,
                                candlePrediction,
                                patternInfo,
                                currentCandle,
                                ind,
                                index);

                            aiConfidence = Math.Clamp(openRouterRes.Confidence, 0.0, 1.0);
                            reasoning = openRouterRes.Reasoning;
                            return openRouterRes.Action;
                        }

                        if (ensembleBrain != null)
                        {
                            double meta = Math.Clamp(ensembleBrain.Predict(new[] { aiPrediction, candlePrediction }), 0.0, 1.0);
                            aiConfidence = meta;
                            reasoning = $"Meta-ensemble local (LLM desativado): {meta:P1}";
                            if (meta >= 0.70) return TradeAction.Buy;
                            if (meta <= 0.30) return TradeAction.Sell;
                        }
                        else
                        {
                            aiConfidence = aiPrediction;
                            reasoning = "IA local (LLM desativado, sem meta-ensemble)";
                            if (aiPrediction >= 0.70) return TradeAction.Buy;
                            if (aiPrediction <= 0.30) return TradeAction.Sell;
                        }
                        break;
                    }
            }

            return TradeAction.Hold;
        }
    }
}
