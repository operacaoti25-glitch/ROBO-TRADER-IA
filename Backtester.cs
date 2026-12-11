using System;
using System.Collections.Generic;
using RoboTrader.Models;
using RoboTrader.Indicators;
using RoboTrader.Ai;

namespace RoboTrader.Trading
{
    public class TradeRecord
    {
        public DateTime EntryTime { get; set; }
        public DateTime ExitTime { get; set; }
        public decimal EntryPrice { get; set; }
        public decimal ExitPrice { get; set; }
        public decimal ProfitLoss { get; set; }
        public decimal ProfitLossPercent { get; set; }
        public double AiConfidenceAtEntry { get; set; }
    }

    public class BacktestResult
    {
        public StrategyType Strategy { get; set; }
        public decimal InitialBalance { get; set; }
        public decimal FinalBalance { get; set; }
        public decimal NetProfit { get; set; }
        public decimal NetProfitPercent { get; set; }
        public int TotalTrades { get; set; }
        public int WinTrades { get; set; }
        public int LossTrades { get; set; }
        public decimal WinRate { get; set; }
        public decimal MaxDrawdown { get; set; }
        public List<TradeRecord> Trades { get; set; } = new List<TradeRecord>();
    }

    public class Backtester
    {
        /// <summary>Compatibilidade com chamadas antigas.</summary>
        public static BacktestResult Run(
            List<Candle> candles,
            StrategyType strategyType,
            NeuralNetwork brain,
            decimal initialBalance = 10000m,
            decimal feePercent = 0.001m,
            int startIndex = 21)
        {
            return RunAdvanced(candles, strategyType, brain, null, null, null, null,
                initialBalance, feePercent, 0.0005m, 0.95m, startIndex);
        }

        /// <summary>
        /// Backtest com execução na abertura do candle SEGUINTE ao sinal, custos de
        /// spread/slippage e contabilidade de trades consistente com o saldo final.
        /// </summary>
        public static BacktestResult RunAdvanced(
            List<Candle> candles,
            StrategyType strategyType,
            NeuralNetwork brain,
            NeuralNetwork? candleBrain,
            NeuralNetwork? ensembleBrain,
            FeatureNormalizer? normalizer,
            FeatureNormalizer? candleNormalizer,
            decimal initialBalance = 10000m,
            decimal feePercent = 0.001m,
            decimal slippagePercent = 0.0005m,
            decimal positionSizePercent = 0.95m,
            int startIndex = 21)
        {
            var result = new BacktestResult
            {
                Strategy = strategyType,
                InitialBalance = initialBalance,
                FinalBalance = initialBalance
            };

            if (candles == null || candles.Count < 2 || initialBalance <= 0m)
                return result;

            feePercent = Math.Clamp(feePercent, 0m, 0.1m);
            slippagePercent = Math.Clamp(slippagePercent, 0m, 0.05m);
            positionSizePercent = Math.Clamp(positionSizePercent, 0.01m, 1m);

            var indicators = TechnicalIndicators.CalculateAll(candles);

            decimal balance = initialBalance;
            decimal positionAmount = 0m;
            decimal entryPrice = 0m;
            decimal balanceBeforeEntry = initialBalance;
            double aiConfidenceAtEntry = 0.5;
            DateTime entryTime = DateTime.MinValue;
            bool hasPosition = false;

            decimal peakBalance = initialBalance;
            decimal maxDrawdown = 0m;

            TradeAction pendingAction = TradeAction.Hold;
            double pendingConfidence = 0.5;

            int start = Math.Max(Math.Max(TradingConfig.EmaMacroPeriod, 30), startIndex);
            start = Math.Clamp(start, 1, candles.Count - 1);

            for (int i = start; i < candles.Count; i++)
            {
                var candle = candles[i];

                // 1) Executa na abertura o sinal gerado no candle anterior.
                if (hasPosition && pendingAction == TradeAction.Sell && candle.Open > 0m)
                {
                    decimal exitPrice = candle.Open * (1m - slippagePercent);
                    decimal raw = positionAmount * exitPrice;
                    decimal fee = raw * feePercent;
                    balance += raw - fee;

                    decimal netPl = balance - balanceBeforeEntry;
                    decimal pct = balanceBeforeEntry > 0m ? netPl / balanceBeforeEntry * 100m : 0m;
                    AddTrade(result, entryTime, candle.Timestamp, entryPrice, exitPrice, netPl, pct, aiConfidenceAtEntry);

                    positionAmount = 0m;
                    hasPosition = false;
                }
                else if (!hasPosition && pendingAction == TradeAction.Buy && candle.Open > 0m)
                {
                    balanceBeforeEntry = balance;
                    entryPrice = candle.Open * (1m + slippagePercent);
                    entryTime = candle.Timestamp;
                    aiConfidenceAtEntry = pendingConfidence;

                    decimal capital = balance * positionSizePercent;
                    decimal fee = capital * feePercent;
                    positionAmount = (capital - fee) / entryPrice;
                    balance -= capital;
                    hasPosition = true;
                }

                pendingAction = TradeAction.Hold;

                // 2) Marca a posição a mercado e atualiza o drawdown.
                decimal equity = balance + (hasPosition ? positionAmount * candle.Close : 0m);
                if (equity > peakBalance) peakBalance = equity;
                if (peakBalance > 0m)
                {
                    decimal drawdown = (peakBalance - equity) / peakBalance * 100m;
                    if (drawdown > maxDrawdown) maxDrawdown = drawdown;
                }

                // 3) Gera o sinal com dados disponíveis até ESTE candle;
                //    ele só será executado na abertura do próximo.
                if (i < candles.Count - 1)
                {
                    pendingAction = Strategy.GetSignal(
                        strategyType,
                        candles,
                        indicators,
                        i,
                        brain,
                        out double aiConfidence,
                        out _,
                        candleBrain,
                        ensembleBrain,
                        candleNormalizer,
                        normalizer);
                    pendingConfidence = Math.Clamp(aiConfidence, 0.0, 1.0);
                }
            }

            // Fechamento forçado no último candle (também com slippage e taxa).
            if (hasPosition)
            {
                var lastCandle = candles[candles.Count - 1];
                decimal exitPrice = lastCandle.Close * (1m - slippagePercent);
                decimal raw = positionAmount * exitPrice;
                decimal fee = raw * feePercent;
                balance += raw - fee;

                decimal netPl = balance - balanceBeforeEntry;
                decimal pct = balanceBeforeEntry > 0m ? netPl / balanceBeforeEntry * 100m : 0m;
                AddTrade(result, entryTime, lastCandle.Timestamp, entryPrice, exitPrice, netPl, pct, aiConfidenceAtEntry);

                decimal finalEquity = balance;
                if (finalEquity > peakBalance) peakBalance = finalEquity;
                if (peakBalance > 0m)
                {
                    decimal drawdown = (peakBalance - finalEquity) / peakBalance * 100m;
                    if (drawdown > maxDrawdown) maxDrawdown = drawdown;
                }
            }

            result.FinalBalance = balance;
            result.NetProfit = balance - initialBalance;
            result.NetProfitPercent = initialBalance > 0m ? result.NetProfit / initialBalance * 100m : 0m;
            result.TotalTrades = result.Trades.Count;
            result.WinRate = result.TotalTrades > 0 ? (decimal)result.WinTrades / result.TotalTrades * 100m : 0m;
            result.MaxDrawdown = Math.Clamp(maxDrawdown, 0m, 100m);

            return result;
        }

        private static void AddTrade(
            BacktestResult result,
            DateTime entryTime,
            DateTime exitTime,
            decimal entryPrice,
            decimal exitPrice,
            decimal netPl,
            decimal pct,
            double confidence)
        {
            // Lucro percentual líquido (o mesmo número usado para classificar WIN/LOSS).
            result.Trades.Add(new TradeRecord
            {
                EntryTime = entryTime,
                ExitTime = exitTime,
                EntryPrice = entryPrice,
                ExitPrice = exitPrice,
                ProfitLoss = netPl,
                ProfitLossPercent = pct,
                AiConfidenceAtEntry = confidence
            });

            if (netPl > 0m) result.WinTrades++;
            else result.LossTrades++;
        }
    }
}
