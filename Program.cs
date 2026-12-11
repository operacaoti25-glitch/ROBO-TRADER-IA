using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Spectre.Console;
using RoboTrader.Models;
using RoboTrader.Data;
using RoboTrader.Indicators;
using RoboTrader.Ai;
using RoboTrader.Trading;
using System.Text.Json;
using System.Threading.Tasks;

namespace RoboTrader
{
    class Program
    {
        private static List<Candle> _historicalData;
        internal static NeuralNetwork _brain;
        private static bool _isTrained = false;
        internal static volatile bool _isTrainingInProgress = false;
        internal const string MODEL_FILE = "neural_model.json";
        internal const string NORMALIZER_FILE = "normalizer.json";
        internal static FeatureNormalizer _normalizer;
        internal static double[][] _testInputs;
        internal static double[][] _testTargets;

        // Candle pattern neural network + meta-ensemble
        internal static NeuralNetwork _candleBrain;
        internal static NeuralNetwork _ensembleBrain;
        internal static FeatureNormalizer _candleNormalizer;
        internal static bool _candleTrained = false;
        internal static bool _ensembleTrained = false;
        internal const string CANDLE_MODEL_FILE = "neural_model_candles.json";
        internal const string ENSEMBLE_MODEL_FILE = "neural_model_ensemble.json";
        internal const string CANDLE_NORMALIZER_FILE = "normalizer_candles.json";
        private static double[][] _candleTestInputs;
        private static double[][] _candleTestTargets;
        private static double[][] _ensembleTestInputs;
        private static double[][] _ensembleTestTargets;

        // Start/stop atômico: duas requisições do dashboard não podem iniciar
        // dois treinos simultâneos sobre os mesmos pesos.
        private static readonly object _trainingGate = new object();

        private static bool TryBeginTraining()
        {
            lock (_trainingGate)
            {
                if (_isTrainingInProgress) return false;
                _isTrainingInProgress = true;
                return true;
            }
        }

        /// <summary>Símbolos Aceitos: apenas letras/números (evita HTML e comandos injetados no dashboard).</summary>
        private static bool IsValidSymbol(string? s)
        {
            if (string.IsNullOrWhiteSpace(s) || s.Length is < 3 or > 20) return false;
            foreach (char c in s)
                if (!char.IsAsciiLetterOrDigit(c)) return false;
            return true;
        }

        private static int ClampConfig(string name, int value, int min, int max, int fallback)
        {
            if (value < min || value > max)
            {
                AnsiConsole.MarkupLine($"[yellow]Valor inválido para {name}: {value}. Usando {fallback}.[/]");
                return fallback;
            }
            return value;
        }

        private static void EndTraining()
        {
            lock (_trainingGate)
            {
                _isTrainingInProgress = false;
            }
        }

        private static List<Candle> GetCandlesFromSource(TradingConfig.DataSource source, int limit = 2000)
        {
            var candles = new List<Candle>();
            AnsiConsole.MarkupLine($"[yellow]Carregando dados da fonte: {source}...[/]");
            
            if (source == TradingConfig.DataSource.Dukascopy)
            {
                var data = DukascopyService.LoadHistoricalCandlesAsync(TradingConfig.DukascopyCsvPath).GetAwaiter().GetResult();
                if (data != null && data.Count > 0)
                {
                    candles = data;
                    return candles;
                }
                AnsiConsole.MarkupLine("[red][ERRO] Falha ao ler Dukascopy CSV, usando simulador...[/]");
            }
            else if (source == TradingConfig.DataSource.Binance)
            {
                var data = BinanceService.GetHistoricalCandlesAsync(TradingConfig.RealDataSymbol, TradingConfig.RealDataInterval, limit).GetAwaiter().GetResult();
                if (data != null && data.Count > 0)
                {
                    candles = data;
                    return candles;
                }
            }
            
            candles = MarketData.GenerateHistoricalData(limit, 100m);
            return candles;
        }

        private static void LoadHistoricalData()
        {
            _historicalData = GetCandlesFromSource(TradingConfig.ValidationDataSource);
        }

        private readonly struct ClassificationMetrics
        {
            public readonly double Accuracy;
            public readonly double Precision;
            public readonly double Recall;
            public readonly double F1;
            public readonly int TruePositives;
            public readonly int FalsePositives;
            public readonly int TrueNegatives;
            public readonly int FalseNegatives;
            public readonly int Total;

            public ClassificationMetrics(double accuracy, double precision, double recall, double f1,
                int tp, int fp, int tn, int fn, int total)
            {
                Accuracy = accuracy;
                Precision = precision;
                Recall = recall;
                F1 = f1;
                TruePositives = tp;
                FalsePositives = fp;
                TrueNegatives = tn;
                FalseNegatives = fn;
                Total = total;
            }
        }

        /// <summary>
        /// Única implementação de métricas do projeto. Usa o limiar calibrado na
        /// validação (quando disponível) e os conjuntos de teste já normalizados.
        /// </summary>
        private static ClassificationMetrics EvaluateBinary(NeuralNetwork brain, double[][]? inputs, double[][]? targets)
        {
            if (brain == null || inputs == null || targets == null || inputs.Length == 0 || inputs.Length != targets.Length)
                return new ClassificationMetrics(0, 0, 0, 0, 0, 0, 0, 0, 0);

            try
            {
                double threshold = brain.OptimalThreshold > 0.01 && brain.OptimalThreshold < 0.99
                    ? brain.OptimalThreshold
                    : 0.5;

                int tp = 0, fp = 0, tn = 0, fn = 0;
                for (int i = 0; i < inputs.Length; i++)
                {
                    bool predictedUp = brain.Predict(inputs[i]) >= threshold;
                    bool actualUp = targets[i][0] > 0.5;
                    if (predictedUp && actualUp) tp++;
                    else if (predictedUp && !actualUp) fp++;
                    else if (!predictedUp && !actualUp) tn++;
                    else fn++;
                }

                int total = tp + fp + tn + fn;
                double accuracy = total > 0 ? (double)(tp + tn) / total * 100.0 : 0.0;
                double precision = tp + fp > 0 ? (double)tp / (tp + fp) * 100.0 : 0.0;
                double recall = tp + fn > 0 ? (double)tp / (tp + fn) * 100.0 : 0.0;
                double f1 = precision + recall > 0 ? 2 * precision * recall / (precision + recall) : 0.0;
                return new ClassificationMetrics(accuracy, precision, recall, f1, tp, fp, tn, fn, total);
            }
            catch
            {
                return new ClassificationMetrics(0, 0, 0, 0, 0, 0, 0, 0, 0);
            }
        }

        public static double GetAiAccuracy(NeuralNetwork brain)
            => EvaluateBinary(brain, _testInputs, _testTargets).Accuracy;

        /// <summary>
        /// Extrai pares (features, label) SEM duplicar amostras. O rótulo usa a
        /// variação de 3 candles à frente com filtro de ATR, igual ao treino.
        /// </summary>
        public static (List<double[]> inputs, List<double[]> targets) ExtractRawSamples(List<Candle> candles)
        {
            var allInputs = new List<double[]>();
            var allTargets = new List<double[]>();
            if (candles == null || candles.Count < 40) return (allInputs, allTargets);

            var indicators = TechnicalIndicators.CalculateAll(candles);
            int start = Math.Max(TradingConfig.EmaMacroPeriod, 30);
            for (int i = start; i < candles.Count - 3; i++)
            {
                var features = Strategy.ExtractFeatures(candles, indicators, i);
                if (features == null) continue;
                double diff = (double)(candles[i + 3].Close - candles[i].Close);
                double atrVal = (double)(indicators.Atr[i] ?? 0);
                double threshold = atrVal * 0.5;
                double label;
                if (diff > threshold) label = 1.0;
                else if (diff < -threshold) label = 0.0;
                else continue;
                allInputs.Add(features);
                allTargets.Add(new double[] { label });
            }
            return (allInputs, allTargets);
        }

        /// <summary>
        /// Oversampling determinístico da classe minoritária. Deve ser aplicado
        /// SOMENTE ao conjunto de treino, nunca antes do split (evita vazamento).
        /// </summary>
        private static (double[][] inputs, double[][] targets) OversampleTrain(
            List<double[]> inputs, List<double[]> targets)
        {
            int countUp = targets.Count(t => t[0] == 1.0);
            int countDown = targets.Count - countUp;
            if (countUp > 0 && countDown > 0 && countUp != countDown)
            {
                var minorityInputs = new List<double[]>();
                var minorityTargets = new List<double[]>();
                bool minorityIsUp = countUp < countDown;
                for (int i = 0; i < targets.Count; i++)
                {
                    bool isMinority = minorityIsUp ? targets[i][0] == 1.0 : targets[i][0] == 0.0;
                    if (isMinority)
                    {
                        minorityInputs.Add(inputs[i]);
                        minorityTargets.Add(targets[i]);
                    }
                }

                if (minorityInputs.Count > 0)
                {
                    int targetCount = Math.Max(countUp, countDown);
                    for (int k = minorityInputs.Count; k < targetCount; k++)
                    {
                        int idx = k % minorityInputs.Count;
                        inputs.Add(minorityInputs[idx]);
                        targets.Add(minorityTargets[idx]);
                    }
                }
            }
            return (inputs.ToArray(), targets.ToArray());
        }

        public static (List<double[]> inputs, List<double[]> targets) ExtractFeaturesAndLabels(List<Candle> candles)
        {
            var (inputs, targets) = ExtractRawSamples(candles);
            var balanced = OversampleTrain(inputs, targets);
            return (balanced.inputs.ToList(), balanced.targets.ToList());
        }

        private static (double[][] trainInputs, double[][] trainTargets, double[][] valInputs, double[][] valTargets, double[][] testInputs, double[][] testTargets, FeatureNormalizer normalizer) PrepareTrainingData(List<Candle> trainCandles, List<Candle> valCandles, NeuralNetwork brain = null)
        {
            _ = brain; // calibração do limiar agora acontece DEPOIS do treino
            const int embargo = 3; // o rótulo olha 3 candles à frente

            var (trainIn, trainOut) = ExtractRawSamples(trainCandles);

            double[][] trainInputs;
            double[][] trainTargets;
            double[][] valInputs;
            double[][] valTargets;
            double[][] testInputs;
            double[][] testTargets;

            if (ReferenceEquals(trainCandles, valCandles) || valCandles == null || valCandles.Count == 0)
            {
                int total = trainIn.Count;
                int trainEnd = (int)(total * 0.6);
                int valEnd = (int)(total * 0.8);

                var rawTrainIn = trainIn.Take(Math.Max(0, trainEnd - embargo)).ToList();
                var rawTrainOut = trainOut.Take(Math.Max(0, trainEnd - embargo)).ToList();
                (trainInputs, trainTargets) = OversampleTrain(rawTrainIn, rawTrainOut);

                valInputs = trainIn.Skip(trainEnd).Take(Math.Max(0, valEnd - trainEnd - embargo)).ToArray();
                valTargets = trainOut.Skip(trainEnd).Take(Math.Max(0, valEnd - trainEnd - embargo)).ToArray();
                testInputs = trainIn.Skip(valEnd).ToArray();
                testTargets = trainOut.Skip(valEnd).ToArray();
            }
            else
            {
                var (vIn, vOut) = ExtractRawSamples(valCandles);
                var rawTrainIn = trainIn.Take(Math.Max(0, trainIn.Count - embargo)).ToList();
                var rawTrainOut = trainOut.Take(Math.Max(0, trainOut.Count - embargo)).ToList();
                (trainInputs, trainTargets) = OversampleTrain(rawTrainIn, rawTrainOut);

                int totalVal = vIn.Count;
                int valEnd = (int)(totalVal * 0.5);
                valInputs = vIn.Take(Math.Max(0, valEnd - embargo)).ToArray();
                valTargets = vOut.Take(Math.Max(0, valEnd - embargo)).ToArray();
                testInputs = vIn.Skip(valEnd).ToArray();
                testTargets = vOut.Skip(valEnd).ToArray();
            }

            if (trainInputs.Length == 0)
            {
                return (
                    new double[0][], new double[0][],
                    new double[0][], new double[0][],
                    new double[0][], new double[0][],
                    new FeatureNormalizer()
                );
            }

            var normalizer = new FeatureNormalizer();
            normalizer.Fit(trainInputs);

            return (
                normalizer.Normalize(trainInputs), trainTargets,
                normalizer.Normalize(valInputs), valTargets,
                normalizer.Normalize(testInputs), testTargets,
                normalizer
            );
        }

        private static (double[][] trainInputs, double[][] trainTargets, double[][] valInputs, double[][] valTargets, double[][] testInputs, double[][] testTargets, FeatureNormalizer normalizer) PrepareCandleTrainingData(List<Candle> candles, NeuralNetwork brain = null)
        {
            _ = brain;
            const int embargo = 3;
            var allInputs = new List<double[]>();
            var allTargets = new List<double[]>();

            if (candles != null && candles.Count >= 20)
            {
                int start = 10;
                var indicators = TechnicalIndicators.CalculateAll(candles);
                for (int i = start; i < candles.Count - 3; i++)
                {
                    var features = CandleFeatureExtractor.Extract(candles, i);
                    if (features == null) continue;

                    double diff = (double)(candles[i + 3].Close - candles[i].Close);
                    double atrVal = (double)(indicators.Atr[i] ?? 0);
                    double threshold = atrVal * 0.5;

                    double label;
                    if (diff > threshold) label = 1.0;
                    else if (diff < -threshold) label = 0.0;
                    else continue;

                    allInputs.Add(features);
                    allTargets.Add(new double[] { label });
                }
            }

            int total = allInputs.Count;
            int trainEnd = (int)(total * 0.6);
            int valEnd = (int)(total * 0.8);

            var rawTrainIn = allInputs.Take(Math.Max(0, trainEnd - embargo)).ToList();
            var rawTrainOut = allTargets.Take(Math.Max(0, trainEnd - embargo)).ToList();
            var trainBalanced = OversampleTrain(rawTrainIn, rawTrainOut);

            var valInputs = allInputs.Skip(trainEnd).Take(Math.Max(0, valEnd - trainEnd - embargo)).ToArray();
            var valTargets = allTargets.Skip(trainEnd).Take(Math.Max(0, valEnd - trainEnd - embargo)).ToArray();
            var testInputs = allInputs.Skip(valEnd).ToArray();
            var testTargets = allTargets.Skip(valEnd).ToArray();

            if (trainBalanced.inputs.Length == 0)
            {
                return (
                    new double[0][], new double[0][],
                    new double[0][], new double[0][],
                    new double[0][], new double[0][],
                    new FeatureNormalizer()
                );
            }

            var normalizer = new FeatureNormalizer();
            normalizer.Fit(trainBalanced.inputs);

            return (
                normalizer.Normalize(trainBalanced.inputs), trainBalanced.targets,
                normalizer.Normalize(valInputs), valTargets,
                normalizer.Normalize(testInputs), testTargets,
                normalizer
            );
        }

        private static TradingState GetDashboardStateWithLatestData()
        {
            double acc = _isTrained ? GetAiAccuracy(_brain) : 0.0;

            double[] features = null;
            double prediction = 0.5;
            if (_historicalData != null && _historicalData.Count > 50 && _brain != null)
            {
                try
                {
                    var indicators = TechnicalIndicators.CalculateAll(_historicalData);
                    int idx = Math.Max(TradingConfig.EmaMacroPeriod, 30);
                    if (idx < _historicalData.Count)
                    {
                        features = Strategy.ExtractFeatures(_historicalData, indicators, idx);
                        if (features != null && _isTrained && _normalizer != null)
                            prediction = _brain.Predict(_normalizer.Normalize(features));
                    }
                }
                catch { }
            }

            // Candle NN prediction
            double candlePrediction = 0.5;
            double[] candleFeatures = null;
            if (_historicalData != null && _historicalData.Count > 10 && _candleBrain != null && _candleTrained)
            {
                try
                {
                    int ci = Math.Min(_historicalData.Count - 1, Math.Max(10, _historicalData.Count - 1));
                    candleFeatures = CandleFeatureExtractor.Extract(_historicalData, ci);
                    if (candleFeatures != null && _candleNormalizer != null)
                        candlePrediction = _candleBrain.Predict(_candleNormalizer.Normalize(candleFeatures));
                }
                catch { }
            }

            // Ensemble NN prediction (meta-brain combining indicator + candle)
            double ensemblePrediction = 0.5;
            if (_ensembleBrain != null && _ensembleTrained)
            {
                try
                {
                    double[] metaInput = new double[] { prediction, candlePrediction };
                    ensemblePrediction = _ensembleBrain.Predict(metaInput);
                }
                catch { }
            }

            string arch = _brain != null
                ? $"{_brain.InputSize}\u2192{string.Join("\u2192", _brain.HiddenLayerSizes)}\u2192{_brain.OutputSize}"
                : "N/A";
            int[] archArr = _brain != null
                ? new[] { _brain.InputSize }.Concat(_brain.HiddenLayerSizes).Concat(new[] { _brain.OutputSize }).ToArray()
                : new[] { 9, 16, 8, 1 };

            string candleArch = _candleBrain != null
                ? $"{_candleBrain.InputSize}\u2192{string.Join("\u2192", _candleBrain.HiddenLayerSizes)}\u2192{_candleBrain.OutputSize}"
                : "N/A";
            int[] candleArchArr = _candleBrain != null
                ? new[] { _candleBrain.InputSize }.Concat(_candleBrain.HiddenLayerSizes).Concat(new[] { _candleBrain.OutputSize }).ToArray()
                : new[] { 10, 16, 8, 1 };

            string ensembleArch = _ensembleBrain != null
                ? $"{_ensembleBrain.InputSize}\u2192{string.Join("\u2192", _ensembleBrain.HiddenLayerSizes)}\u2192{_ensembleBrain.OutputSize}"
                : "N/A";
            int[] ensembleArchArr = _ensembleBrain != null
                ? new[] { _ensembleBrain.InputSize }.Concat(_ensembleBrain.HiddenLayerSizes).Concat(new[] { _ensembleBrain.OutputSize }).ToArray()
                : new[] { 2, 4, 1 };

            return new TradingState
            {
                // Números fabricados removidos: só exibimos o que foi medido no teste.
                WinRate = acc,
                GlobalAccuracy = acc,
                MemorySetups = _brain.TotalEpochsTrained,
                TopSetup = _isTrained ? "DOJI (indecisão)" : "N/D",
                BgStatus = "AGUARDANDO_TICK",
                BgCycles = _brain.TotalTrainingCycles,
                BgBestWr = 0.0, // não há medição de "melhor win rate" — manter zerado
                BuyForce = (int)Math.Round(Math.Clamp(prediction, 0.0, 1.0) * 100.0),
                CurrentSignal = "HOLD",
                SystemMessage = "[SISTEMA] Atualizado via Painel.",
                TerminalLogs = new List<string> {
                    "<span class=\"text-cyan\">[INFO] Configurações recarregadas.</span>"
                },
                StrategyType = TradingConfig.ActiveStrategy.ToString(),
                RsiPeriod = TradingConfig.RsiPeriod,
                SmaShortPeriod = TradingConfig.SmaShortPeriod,
                SmaMediumPeriod = TradingConfig.SmaMediumPeriod,
                SmaLongPeriod = TradingConfig.SmaLongPeriod,
                EmaMacroPeriod = TradingConfig.EmaMacroPeriod,
                TelegramBotToken = TradingConfig.TelegramBotToken,
                TelegramChatId = TradingConfig.TelegramChatId,
                WebhookUrl = TradingConfig.WebhookUrl,
                EnableTelegram = TradingConfig.EnableTelegram,
                EnableWebhook = TradingConfig.EnableWebhook,
                OpenRouterApiKey = TradingConfig.OpenRouterApiKey,
                OpenRouterModel = TradingConfig.OpenRouterModel,
                EnableOpenRouter = TradingConfig.EnableOpenRouter,
                UseRealData = TradingConfig.UseRealData,
                RealDataSymbol = TradingConfig.RealDataSymbol,
                RealDataSymbols = TradingConfig.GetSymbolsSnapshot(),
                RealDataInterval = TradingConfig.RealDataInterval,
                BrokerWindowTitleKeyword = TradingConfig.BrokerWindowTitleKeyword,
                TrainingDataSource = TradingConfig.TrainingDataSource.ToString(),
                ValidationDataSource = TradingConfig.ValidationDataSource.ToString(),
                DukascopyCsvPath = TradingConfig.DukascopyCsvPath,
                NeuralArchitecture = arch,
                NeuralArchitectureArray = archArr,
                CandleArchitecture = candleArch,
                CandleArchitectureArray = candleArchArr,
                EnsembleArchitecture = ensembleArch,
                EnsembleArchitectureArray = ensembleArchArr,
                CurrentInputFeatures = features ?? new double[] { 0,0,0,0,0,0,0,0,0 },
                FeatureLabels = new[] { "Preço/EMA", "RSI", "ATR", "Volume", "MACD", "BB Upper", "BB Lower", "BB Width", "ADX" },
                CandleFeatureLabels = CandleFeatureExtractor.FeatureLabels,
                TrainingLossHistory = _brain.LossHistory?.ToArray() ?? new double[0],
                CandleLossHistory = _candleBrain?.LossHistory?.ToArray() ?? new double[0],
                EnsembleLossHistory = _ensembleBrain?.LossHistory?.ToArray() ?? new double[0],
                CurrentPrediction = prediction,
                CandlePrediction = candlePrediction,
                EnsemblePrediction = ensemblePrediction,
                CandleTrained = _candleTrained,
                EnsembleTrained = _ensembleTrained,
                CandleEpochs = _candleBrain?.TotalEpochsTrained ?? 0,
                EnsembleEpochs = _ensembleBrain?.TotalEpochsTrained ?? 0,
                CandleCurrentFeatures = candleFeatures ?? new double[] { 0,0,0,0,0,0,0,0,0,0 },
                MemorySetupsCandle = _candleBrain?.TotalEpochsTrained ?? 0,
                MemorySetupsEnsemble = _ensembleBrain?.TotalEpochsTrained ?? 0
            };
        }

        private static void UpdateInitialDashboardState()
        {
            var state = GetDashboardStateWithLatestData();
            state.SystemMessage = _isTrained ? "[SISTEMA] Inteligência Artificial carregada e pronta!" : "[SISTEMA] IA não treinada. Os sinais serão aleatórios.";
            state.TerminalLogs = new List<string> {
                "<span class=\"text-cyan\">[INFO] Servidor do Dashboard iniciado com sucesso.</span>",
                "<span class=\"text-yellow\">[INFO] Acesse: http://localhost:8888 no seu navegador.</span>",
                _isTrained ? "<span class=\"text-green\">[IA] Cérebro carregado com sucesso.</span>" : "<span class=\"text-red\">[IA] Nenhum modelo existente encontrado. Recomenda-se treinar a IA.</span>"
            };
            DashboardServer.Instance.BroadcastState(state);
        }

        private static void HandleDashboardCommand(string type, JsonElement root)
        {
            try
            {
                switch (type)
                {
                    case "SET_CONFIG":
                        if (root.TryGetProperty("activeStrategy", out var strategyProp))
                        {
                            if (Enum.TryParse<StrategyType>(strategyProp.GetString(), out var strat))
                            {
                                TradingConfig.ActiveStrategy = strat;
                            }
                        }
                        if (root.TryGetProperty("trainingDataSource", out var tdsProp) && Enum.TryParse<TradingConfig.DataSource>(tdsProp.GetString(), out var tds))
                            TradingConfig.TrainingDataSource = tds;
                        if (root.TryGetProperty("validationDataSource", out var vdsProp) && Enum.TryParse<TradingConfig.DataSource>(vdsProp.GetString(), out var vds))
                        {
                            TradingConfig.ValidationDataSource = vds;
                            TradingConfig.UseRealData = (vds == TradingConfig.DataSource.Binance);
                        }
                        if (root.TryGetProperty("dukascopyCsvPath", out var dcpProp))
                            TradingConfig.DukascopyCsvPath = dcpProp.GetString() ?? "";
                        if (root.TryGetProperty("realDataSymbol", out var symbolProp))
                        {
                            var sym = symbolProp.GetString()?.ToUpperInvariant().Trim();
                            if (IsValidSymbol(sym)) TradingConfig.RealDataSymbol = sym!;
                        }
                        if (root.TryGetProperty("realDataSymbols", out var symbolsProp) && symbolsProp.ValueKind == JsonValueKind.Array)
                        {
                            var list = new List<string>();
                            foreach (var s in symbolsProp.EnumerateArray())
                            {
                                var sym = s.GetString()?.ToUpperInvariant().Trim();
                                if (IsValidSymbol(sym) && !list.Contains(sym!)) list.Add(sym!);
                            }
                            if (list.Count > 0)
                            {
                                TradingConfig.SetSymbols(list);
                                // Ensure active symbol is in the list
                                if (!list.Contains(TradingConfig.RealDataSymbol))
                                    TradingConfig.RealDataSymbol = list[0];
                            }
                        }
                        if (root.TryGetProperty("realDataInterval", out var intervalProp))
                            TradingConfig.RealDataInterval = intervalProp.GetString() ?? TradingConfig.RealDataInterval;
                        
                        if (root.TryGetProperty("rsiPeriod", out var rsiProp) && rsiProp.TryGetInt32(out var rv))
                            TradingConfig.RsiPeriod = ClampConfig("RSI", rv, 2, 50, 14);
                        if (root.TryGetProperty("smaShortPeriod", out var smaShortProp) && smaShortProp.TryGetInt32(out var ss))
                            TradingConfig.SmaShortPeriod = ClampConfig("SMA curta", ss, 2, 200, 7);
                        if (root.TryGetProperty("smaMediumPeriod", out var smaMediumProp) && smaMediumProp.TryGetInt32(out var sm))
                            TradingConfig.SmaMediumPeriod = ClampConfig("SMA média", sm, 3, 200, 14);
                        if (root.TryGetProperty("smaLongPeriod", out var smaLongProp) && smaLongProp.TryGetInt32(out var sl))
                            TradingConfig.SmaLongPeriod = ClampConfig("SMA longa", sl, 4, 200, 50);
                        if (root.TryGetProperty("emaMacroPeriod", out var emaMacroProp) && emaMacroProp.TryGetInt32(out var em))
                            TradingConfig.EmaMacroPeriod = ClampConfig("EMA macro", em, 5, 400, 100);

                        // Mantém a ordem estrita das médias (evita índices negativos/divisão por zero).
                        TradingConfig.SmaShortPeriod = Math.Min(TradingConfig.SmaShortPeriod, TradingConfig.SmaMediumPeriod - 1);
                        TradingConfig.SmaMediumPeriod = Math.Min(TradingConfig.SmaMediumPeriod, TradingConfig.SmaLongPeriod - 1);
                        TradingConfig.SmaLongPeriod = Math.Min(TradingConfig.SmaLongPeriod, TradingConfig.EmaMacroPeriod - 1);

                        if (root.TryGetProperty("enableTelegram", out var enTgProp)) TradingConfig.EnableTelegram = enTgProp.GetBoolean();
                        if (root.TryGetProperty("telegramBotToken", out var tgTokenProp)) TradingConfig.TelegramBotToken = tgTokenProp.GetString() ?? "";
                        if (root.TryGetProperty("telegramChatId", out var tgChatProp)) TradingConfig.TelegramChatId = tgChatProp.GetString() ?? "";
                        if (root.TryGetProperty("enableWebhook", out var enWhProp)) TradingConfig.EnableWebhook = enWhProp.GetBoolean();
                        if (root.TryGetProperty("webhookUrl", out var whUrlProp)) TradingConfig.WebhookUrl = whUrlProp.GetString() ?? "";
                        if (root.TryGetProperty("brokerWindowTitleKeyword", out var brokerKwProp)) TradingConfig.BrokerWindowTitleKeyword = brokerKwProp.GetString() ?? TradingConfig.BrokerWindowTitleKeyword;

                        if (root.TryGetProperty("openRouterApiKey", out var orKeyProp)) TradingConfig.OpenRouterApiKey = orKeyProp.GetString() ?? "";
                        if (root.TryGetProperty("openRouterModel", out var orModelProp)) TradingConfig.OpenRouterModel = orModelProp.GetString() ?? "openrouter/free";
                        if (root.TryGetProperty("enableOpenRouter", out var enOrProp)) TradingConfig.EnableOpenRouter = enOrProp.GetBoolean();

                        TradingConfig.Save();
                        LoadHistoricalData();
                        UpdateInitialDashboardState();
                        break;

                    case "SWITCH_SYMBOL":
                        if (root.TryGetProperty("symbol", out var switchSymbolProp))
                        {
                            string newSym = switchSymbolProp.GetString()?.ToUpperInvariant().Trim() ?? "";
                            if (IsValidSymbol(newSym) && TradingConfig.GetSymbolsSnapshot().Contains(newSym))
                            {
                                TradingConfig.RealDataSymbol = newSym;
                                TradingConfig.Save();
                                LoadHistoricalData();
                                UpdateInitialDashboardState();
                            }
                        }
                        break;

                    case "ADD_SYMBOL":
                        if (root.TryGetProperty("symbol", out var addSymbolProp))
                        {
                            string addSym = addSymbolProp.GetString()?.ToUpperInvariant().Trim() ?? "";
                            if (IsValidSymbol(addSym) && TradingConfig.AddSymbol(addSym))
                            {
                                TradingConfig.Save();
                                var state = GetDashboardStateWithLatestData();
                                state.SystemMessage = $"[INFO] Par {addSym} adicionado à lista.";
                                DashboardServer.Instance.BroadcastState(state);
                            }
                        }
                        break;

                    case "REMOVE_SYMBOL":
                        if (root.TryGetProperty("symbol", out var remSymbolProp))
                        {
                            string remSym = remSymbolProp.GetString()?.ToUpperInvariant().Trim() ?? "";
                            if (IsValidSymbol(remSym) && TradingConfig.RemoveSymbol(remSym))
                            {
                                TradingConfig.Save();
                                LoadHistoricalData();
                                UpdateInitialDashboardState();
                            }
                        }
                        break;

                    case "LOAD_BRAIN":
                        LoadBrain();
                        UpdateInitialDashboardState();
                        break;

                    case "TEST_OPENROUTER":
                        Task.Run(async () =>
                        {
                            string key = root.TryGetProperty("apiKey", out var kP) ? kP.GetString() ?? TradingConfig.OpenRouterApiKey : TradingConfig.OpenRouterApiKey;
                            string mdl = root.TryGetProperty("model", out var mP) ? mP.GetString() ?? TradingConfig.OpenRouterModel : TradingConfig.OpenRouterModel;

                            var (success, msg) = await OpenRouterService.TestConnectionAsync(key, mdl);
                            var testState = GetDashboardStateWithLatestData();
                            testState.SystemMessage = success ? $"[OPENROUTER OK] {msg}" : $"[OPENROUTER ERRO] {msg}";
                            DashboardServer.Instance.BroadcastState(testState);
                        });
                        break;

                    case "RUN_BACKTEST":
                        Task.Run(() =>
                        {
                            try
                            {
                                int totalData = _historicalData.Count;
                                int trainLimit = (int)(totalData * 0.7);

                                var technicalResult = Backtester.Run(_historicalData, StrategyType.TechnicalOnly, null, 10000m, 0.001m, trainLimit);
                                var aiResult = Backtester.Run(_historicalData, StrategyType.AiOnly, _brain, 10000m, 0.001m, trainLimit);
                                var ensembleResult = Backtester.Run(_historicalData, StrategyType.Ensemble, _brain, 10000m, 0.001m, trainLimit);

                                var backtestResults = new List<BacktestSummaryDto>
                                {
                                    new BacktestSummaryDto
                                    {
                                        StrategyName = "Apenas Técnica",
                                        InitialBalance = (double)technicalResult.InitialBalance,
                                        FinalBalance = (double)technicalResult.FinalBalance,
                                        NetProfit = (double)technicalResult.NetProfit,
                                        NetProfitPercent = (double)technicalResult.NetProfitPercent,
                                        TotalTrades = technicalResult.TotalTrades,
                                        WinRate = (double)technicalResult.WinRate,
                                        MaxDrawdown = (double)technicalResult.MaxDrawdown
                                    },
                                    new BacktestSummaryDto
                                    {
                                        StrategyName = "Apenas IA",
                                        InitialBalance = (double)aiResult.InitialBalance,
                                        FinalBalance = (double)aiResult.FinalBalance,
                                        NetProfit = (double)aiResult.NetProfit,
                                        NetProfitPercent = (double)aiResult.NetProfitPercent,
                                        TotalTrades = aiResult.TotalTrades,
                                        WinRate = (double)aiResult.WinRate,
                                        MaxDrawdown = (double)aiResult.MaxDrawdown
                                    },
                                    new BacktestSummaryDto
                                    {
                                        StrategyName = "Híbrida (Ensemble)",
                                        InitialBalance = (double)ensembleResult.InitialBalance,
                                        FinalBalance = (double)ensembleResult.FinalBalance,
                                        NetProfit = (double)ensembleResult.NetProfit,
                                        NetProfitPercent = (double)ensembleResult.NetProfitPercent,
                                        TotalTrades = ensembleResult.TotalTrades,
                                        WinRate = (double)ensembleResult.WinRate,
                                        MaxDrawdown = (double)ensembleResult.MaxDrawdown
                                    }
                                };

                                var state = GetDashboardStateWithLatestData();
                                state.BacktestResults = backtestResults;
                                state.SystemMessage = "[DASHBOARD] Backtesting concluído!";
                                DashboardServer.Instance.BroadcastState(state);
                            }
                            catch (Exception ex)
                            {
                                var state = GetDashboardStateWithLatestData();
                                state.SystemMessage = $"[ERRO] Falha no backtesting: {ex.Message}";
                                DashboardServer.Instance.BroadcastState(state);
                            }
                        });
                        break;

                    case "START_TRAINING":
                        if (!TryBeginTraining()) return;
                        _brain.LossHistory.Clear();
                        
                        string mode = root.TryGetProperty("mode", out var modeProp) ? modeProp.GetString() ?? "classic" : "classic";
                        double lr = root.TryGetProperty("learningRate", out var lrProp) ? lrProp.GetDouble() : 0.005;
                        int ep = root.TryGetProperty("epochs", out var epProp) ? epProp.GetInt32() : 500;
                        
                        Task.Run(() =>
                        {
                            try
                            {
                                if (mode == "classic")
                                {
                                    var trainCandles = GetCandlesFromSource(TradingConfig.TrainingDataSource, 5000);
                                    var valCandles = TradingConfig.TrainingDataSource == TradingConfig.ValidationDataSource ? trainCandles : GetCandlesFromSource(TradingConfig.ValidationDataSource, 2000);

                                    var prepared = PrepareTrainingData(trainCandles, valCandles, _brain);
                                    var trainInputs = prepared.trainInputs;
                                    var trainTargets = prepared.trainTargets;
                                    var valInputs = prepared.valInputs;
                                    var valTargets = prepared.valTargets;
                                    var testInputs = prepared.testInputs;
                                    var testTargets = prepared.testTargets;

                                    _normalizer = prepared.normalizer;
                                    _testInputs = testInputs;
                                    _testTargets = testTargets;
                                    NeuralNetwork.CurrentNormalizer = _normalizer;

                                    if (trainInputs.Length == 0)
                                    {
                                        EndTraining();
                                        var state = GetDashboardStateWithLatestData();
                                        state.SystemMessage = "[ERRO] Dados insuficientes para treinamento!";
                                        DashboardServer.Instance.BroadcastState(state);
                                        return;
                                    }

                                    double finalError = 0;
                                    double currentLr = lr;
                                    int patience = 20;
                                    int epochsNoImprove = 0;
                                    double bestValLoss = double.MaxValue;
                                    var bestWeights = _brain.GetWeightsCopy();

                                    for (int epoch = 0; epoch < ep; epoch++)
                                    {
                                        if (!_isTrainingInProgress) break;

                                        double trainError = _brain.TrainEpoch(trainInputs, trainTargets, currentLr);
                                        _brain.LossHistory.Add(trainError);
                                        finalError = trainError;

                                        double valLoss = valInputs.Length > 0 ? _brain.ComputeLoss(valInputs, valTargets) : trainError;

                                        if (valLoss < bestValLoss - 1e-4)
                                        {
                                            bestValLoss = valLoss;
                                            bestWeights = _brain.GetWeightsCopy();
                                            epochsNoImprove = 0;
                                        }
                                        else
                                        {
                                            epochsNoImprove++;
                                            // Scheduler ReduceLROnPlateau: Reduz LR em 50% a cada 4 épocas sem progresso significativo
                                            if (epochsNoImprove % 4 == 0 && currentLr > 0.0001)
                                            {
                                                currentLr = Math.Max(0.0001, currentLr * 0.5);
                                            }
                                        }

                                        var state = GetDashboardStateWithLatestData();
                                        state.BgStatus = "TREINANDO";
                                        state.BgCycles = epoch + 1;
                                        state.MemorySetups = _brain.TotalEpochsTrained + epoch + 1;
                                        state.SystemMessage = $"[TREINO IA] Época {epoch + 1}/{ep} - Erro: {trainError:F6} | Val: {valLoss:F6}";
                                        state.TerminalLogs = new List<string> {
                                            "<span class=\"text-cyan\">[INFO] Treinamento com early stopping + normalização.</span>",
                                            $"<span class=\"text-yellow\">[TREINO] Época {(epoch + 1):D4}/{ep:D4} | Treino: {trainError:F6} | Val: {valLoss:F6}</span>"
                                        };
                                        DashboardServer.Instance.BroadcastState(state);

                                        if (epochsNoImprove >= patience && valInputs.Length > 0)
                                        {
                                            _brain.RestoreWeights(bestWeights.weights, bestWeights.biases);
                                            state.SystemMessage = $"[TREINO IA] Early stopping na época {epoch + 1}. Melhor val loss: {bestValLoss:F6}";
                                            DashboardServer.Instance.BroadcastState(state);
                                            break;
                                        }
                                    }

                                    if (_isTrainingInProgress)
                                    {
                                        if (valInputs.Length > 0)
                                            _brain.RestoreWeights(bestWeights.weights, bestWeights.biases);

                                        _isTrained = true;
                                        _brain.TotalTrainingCycles = 1;
                                        _brain.TotalEpochsTrained += Math.Min(ep, _brain.TotalEpochsTrained + ep);
                                        _brain.LastTrainingError = finalError;
                                        // Calibra o limiar DEPOIS do treino, em validação separada.
                                        if (valInputs.Length > 0)
                                            _brain.FindOptimalThreshold(valInputs, valTargets);
                                        _brain.SaveModel(MODEL_FILE);
                                        _normalizer.Save(NORMALIZER_FILE);

                                        var endState = GetDashboardStateWithLatestData();
                                        endState.SystemMessage = "[SUCESSO] Treinamento clássico concluído!";
                                        DashboardServer.Instance.BroadcastState(endState);
                                    }
                                    EndTraining();
                                }
                                else
                                {
                                    int size = 2000;
                                    int cycle = 1;
                                    int epochsPerCycle = 150;
                                    _isTrained = true;

                                    while (_isTrainingInProgress)
                                    {
                                        List<Candle> trainCandles = GetCandlesFromSource(TradingConfig.TrainingDataSource, size);
                                        List<Candle> valCandles = TradingConfig.TrainingDataSource == TradingConfig.ValidationDataSource ? trainCandles : GetCandlesFromSource(TradingConfig.ValidationDataSource, 2000);

                                        var prepared = PrepareTrainingData(trainCandles, valCandles, _brain);
                                        var trainInputs = prepared.trainInputs;
                                        var trainTargets = prepared.trainTargets;
                                        var valInputs = prepared.valInputs;
                                        var valTargets = prepared.valTargets;
                                        var testInputs = prepared.testInputs;
                                        var testTargets = prepared.testTargets;

                                        _normalizer = prepared.normalizer;
                                        _testInputs = testInputs;
                                        _testTargets = testTargets;
                                        NeuralNetwork.CurrentNormalizer = _normalizer;

                                        if (trainInputs.Length == 0)
                                        {
                                            size += 500;
                                            continue;
                                        }

                                        double finalError = 0;
                                        double currentLr = lr;
                                        for (int epoch = 0; epoch < epochsPerCycle; epoch++)
                                        {
                                            // STOP do dashboard precisa interromper também dentro do ciclo.
                                            if (!_isTrainingInProgress) break;

                                            double trainError = _brain.TrainEpoch(trainInputs, trainTargets, currentLr);
                                            _brain.LossHistory.Add(trainError);
                                            currentLr *= 0.995;
                                            finalError = trainError;

                                            var state = GetDashboardStateWithLatestData();
                                            state.BgStatus = "TREINANDO";
                                            state.BgCycles = cycle;
                                            state.MemorySetups = _brain.TotalEpochsTrained + epoch + 1;
                                            state.SystemMessage = $"[TREINO EVOLUCIONÁRIO] Ciclo {cycle} - Época {epoch + 1} - Erro: {trainError:F6}";
                                            state.TerminalLogs = new List<string> {
                                                $"<span class=\"text-cyan\">[EVO] Ciclo {cycle} com {size} candles.</span>",
                                                $"<span class=\"text-yellow\">[EVO] Época {epoch + 1}/{epochsPerCycle} | Erro: {trainError:F6}</span>"
                                            };
                                            DashboardServer.Instance.BroadcastState(state);
                                        }

                                        _brain.TotalTrainingCycles = cycle;
                                        _brain.TotalEpochsTrained += epochsPerCycle;
                                        _brain.LastTrainingError = finalError;
                                        // Calibra o limiar DEPOIS do treino, em validação separada.
                                        if (valInputs.Length > 0)
                                            _brain.FindOptimalThreshold(valInputs, valTargets);
                                        _brain.SaveModel(MODEL_FILE);
                                        _normalizer.Save(NORMALIZER_FILE);
                                        
                                        cycle++;
                                        size += 500;
                                        Thread.Sleep(800);
                                    }

                                    var endState = GetDashboardStateWithLatestData();
                                    endState.SystemMessage = "[SUCESSO] Treinamento evolucionário concluído/pausado!";
                                    DashboardServer.Instance.BroadcastState(endState);
                                }
                            }
                            catch (Exception ex)
                            {
                                EndTraining();
                                var state = GetDashboardStateWithLatestData();
                                state.SystemMessage = $"[ERRO] Falha no treinamento: {ex.Message}";
                                DashboardServer.Instance.BroadcastState(state);
                            }
                        });
                        break;

                    case "STOP_TRAINING":
                        EndTraining();
                        var stopState = GetDashboardStateWithLatestData();
                        stopState.SystemMessage = "[SISTEMA] Treinamento interrompido pelo usuário.";
                        DashboardServer.Instance.BroadcastState(stopState);
                        break;

                    case "TRAIN_CANDLE_NN":
                        if (!TryBeginTraining()) break;
                        Task.Run(() => TrainCandleBrain(500, 0.05));
                        break;

                    case "TRAIN_ENSEMBLE_NN":
                        if (_isTrainingInProgress) break;
                        if (!_isTrained || !_candleTrained)
                        {
                            var noTrainState = GetDashboardStateWithLatestData();
                            noTrainState.SystemMessage = "[ERRO] Treine primeiro as redes Indicadora e de Candles antes da Ensemble.";
                            DashboardServer.Instance.BroadcastState(noTrainState);
                            break;
                        }
                        if (!TryBeginTraining()) break;
                        Task.Run(() => TrainEnsembleBrain(300, 0.03));
                        break;

                    case "GET_AI_METRICS":
                        Task.Run(() =>
                        {
                            try
                            {
                                if (_testInputs == null || _testTargets == null || _testInputs.Length == 0)
                                {
                                    var metricsState = GetDashboardStateWithLatestData();
                                    metricsState.SystemMessage = "[DASHBOARD] Treine a IA primeiro para calcular métricas no teste.";
                                    DashboardServer.Instance.BroadcastState(metricsState);
                                    return;
                                }

                                // Avaliação única e consistente (limiar calibrado na validação).
                                var m = EvaluateBinary(_brain, _testInputs, _testTargets);
                                int tp = m.TruePositives;
                                int fp = m.FalsePositives;
                                int tn = m.TrueNegatives;
                                int fn = m.FalseNegatives;
                                int totalTests = m.Total;
                                double accuracy = m.Accuracy;
                                double precision = m.Precision;
                                double recall = m.Recall;
                                double f1Score = m.F1;

                                var state = GetDashboardStateWithLatestData();
                                state.AiAccuracy = accuracy;
                                state.AiPrecision = precision;
                                state.AiRecall = recall;
                                state.AiF1Score = f1Score;
                                state.AiTP = tp;
                                state.AiFP = fp;
                                state.AiTN = tn;
                                state.AiFN = fn;
                                state.AiTotalTests = totalTests;
                                state.SystemMessage = "[DASHBOARD] Métricas calculadas!";
                                DashboardServer.Instance.BroadcastState(state);
                            }
                            catch (Exception ex)
                            {
                                var state = GetDashboardStateWithLatestData();
                                state.SystemMessage = $"[ERRO] Métricas: {ex.Message}";
                                DashboardServer.Instance.BroadcastState(state);
                            }
                        });
                        break;

                    case "TEST_TELEGRAM":
                        Task.Run(async () =>
                        {
                            try
                            {
                                bool ok = await SignalBridge.TestTelegramAsync(TradingConfig.TelegramBotToken, TradingConfig.TelegramChatId);
                                var state = GetDashboardStateWithLatestData();
                                state.SystemMessage = ok ? "[SUCESSO] Alerta de teste do Telegram enviado!" : "[ERRO] Falha no teste do Telegram.";
                                DashboardServer.Instance.BroadcastState(state);
                            }
                            catch (Exception ex)
                            {
                                var state = GetDashboardStateWithLatestData();
                                state.SystemMessage = $"[ERRO] Telegram: {ex.Message}";
                                DashboardServer.Instance.BroadcastState(state);
                            }
                        });
                        break;

                    case "TEST_WEBHOOK":
                        Task.Run(async () =>
                        {
                            try
                            {
                                bool ok = await SignalBridge.TestWebhookAsync(TradingConfig.WebhookUrl);
                                var state = GetDashboardStateWithLatestData();
                                state.SystemMessage = ok ? "[SUCESSO] Webhook de teste disparado!" : "[ERRO] Falha no teste de Webhook.";
                                DashboardServer.Instance.BroadcastState(state);
                            }
                            catch (Exception ex)
                            {
                                var state = GetDashboardStateWithLatestData();
                                state.SystemMessage = $"[ERRO] Webhook: {ex.Message}";
                                DashboardServer.Instance.BroadcastState(state);
                            }
                        });
                        break;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DASHBOARD COMMAND ERROR] {ex.Message}");
            }
        }

        static void Main(string[] args)
        {
            // Capturar qualquer exceção não tratada para evitar que o terminal feche sozinho
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                Console.WriteLine($"\n[ERRO CRÍTICO NÃO TRATADO] {ex?.Message}");
                if (ex?.StackTrace != null) Console.WriteLine(ex.StackTrace);
                Console.WriteLine("\nPressione qualquer tecla para encerrar...");
                try { Console.ReadKey(); } catch { }
            };

            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                Console.WriteLine($"[ERRO ASSÍNCRONO] {e.Exception?.InnerException?.Message ?? e.Exception?.Message}");
                e.SetObserved();
            };

            try
            {
                // Forçar codificação UTF-8 para exibir os caracteres do Spectre.Console perfeitamente no Windows CMD/PowerShell
                Console.OutputEncoding = System.Text.Encoding.UTF8;

            // Encerra instâncias anteriores do RoboTrader para garantir a liberação de portas de soquete
            try
            {
                var current = System.Diagnostics.Process.GetCurrentProcess();
                foreach (var p in System.Diagnostics.Process.GetProcessesByName("RoboTrader"))
                {
                    if (p.Id != current.Id)
                    {
                        try { p.Kill(); } catch { }
                    }
                }
            }
            catch { }

            // Carrega as configurações salvas no disco
            TradingConfig.Load();

            // Inicializa o servidor do Dashboard
            DashboardServer.Instance.Start();
            DashboardServer.Instance.OnCommandReceived += HandleDashboardCommand;

            // 1. Carrega dados de mercado (simulados ou reais da Binance)
            LoadHistoricalData();

            // 2. Inicializa o cérebro do robô (Rede Neural) — arquitetura 9→16→8→1
            _brain = new NeuralNetwork(9, new int[] { 16, 8 }, 1);

            // Tenta carregar modelo pré-existente
            if (File.Exists(MODEL_FILE))
            {
                var loaded = NeuralNetwork.LoadModel(MODEL_FILE);
                if (loaded != null && loaded.InputSize == 9 && loaded.HiddenLayerSizes?.Length == 2)
                {
                    _brain = loaded;
                    _isTrained = true;
                    _normalizer = FeatureNormalizer.Load(NORMALIZER_FILE);
                    NeuralNetwork.CurrentNormalizer = _normalizer;
                }
                else
                {
                    AnsiConsole.MarkupLine("[bold yellow]⚠ Modelo salvo desatualizado ou incompatível (arquitetura antiga). Treine a nova IA (9 entradas, 2 camadas ocultas).[/]");
                    _isTrained = false;
                }
            }

            // 2b. Carrega rede de candles (10→16→8→1)
            _candleBrain = new NeuralNetwork(CandleFeatureExtractor.FeatureCount, new[] { 16, 8 }, 1);
            if (File.Exists(CANDLE_MODEL_FILE))
            {
                var loadedCandle = NeuralNetwork.LoadModel(CANDLE_MODEL_FILE);
                if (loadedCandle != null && loadedCandle.InputSize == CandleFeatureExtractor.FeatureCount)
                {
                    _candleBrain = loadedCandle;
                    _candleTrained = true;
                    _candleNormalizer = FeatureNormalizer.Load(CANDLE_NORMALIZER_FILE);
                }
            }

            // 2c. Carrega meta-ensemble (2→4→1)
            _ensembleBrain = new NeuralNetwork(2, new[] { 4 }, 1);
            if (File.Exists(ENSEMBLE_MODEL_FILE))
            {
                var loadedEnsemble = NeuralNetwork.LoadModel(ENSEMBLE_MODEL_FILE);
                if (loadedEnsemble != null && loadedEnsemble.InputSize == 2)
                {
                    _ensembleBrain = loadedEnsemble;
                    _ensembleTrained = true;
                }
            }

            // Atualiza o estado inicial no Dashboard
            UpdateInitialDashboardState();

            if (Console.IsOutputRedirected)
            {
                // Modo não-interativo / Background: Inicia simulação automaticamente
                LiveSimulator.Start(_brain, TradingConfig.ActiveStrategy, _historicalData,
                    _candleBrain, _ensembleBrain, _normalizer, _candleNormalizer);
                // Mantém o processo ativo
                while (true)
                {
                    Thread.Sleep(1000);
                }
            }

            // Inicia a simulação Live automaticamente por padrão na inicialização do console interativo
            AnsiConsole.MarkupLine("[bold green]▶ Iniciando Simulação Live automaticamente...[/]");
            AnsiConsole.MarkupLine("[grey]Pressione 'Q' no console a qualquer momento para pausar e abrir o menu.[/]");
            Thread.Sleep(1000);
            LiveSimulator.Start(_brain, TradingConfig.ActiveStrategy, _historicalData,
                    _candleBrain, _ensembleBrain, _normalizer, _candleNormalizer);

            bool showMenu = true;
            while (showMenu)
            {
                AnsiConsole.Clear();
                AnsiConsole.Write(
                    new FigletText("ROBO TRADER IA")
                        .Color(Color.DeepSkyBlue1));

                AnsiConsole.Write(new Rule("[bold grey]Robô Trader Inteligente com Indicadores & Rede Neural[/]").LeftJustified());
                AnsiConsole.WriteLine();

                // Status da IA
                if (_isTrained)
                {
                    AnsiConsole.MarkupLine("[bold green]✔ INTELIGÊNCIA ARTIFICIAL: Carregada e Treinada (Pronta para Operar!)[/]");
                }
                else
                {
                    AnsiConsole.MarkupLine("[bold red]❌ INTELIGÊNCIA ARTIFICIAL: Não Treinada (Sinais de IA serão aleatórios)[/]");
                }
                AnsiConsole.WriteLine();

                var choice = AnsiConsole.Prompt(
                    new SelectionPrompt<string>()
                        .Title("[bold white]Selecione uma opção:[/]")
                        .PageSize(10)
                        .AddChoices(new[] {
                            "1. Treinar Inteligência Artificial (MLP)",
                            "2. Carregar Inteligência Artificial salva",
                            "3. Executar Backtesting de Estratégias",
                            "4. Iniciar Simulação em Tempo Real (Live)",
                            "5. Configurar Períodos dos Indicadores",
                            "6. Visualizar Métricas de Performance da IA",
                            "7. Configurar Integração de Sinais (Telegram/Webhook)",
                            "8. Configurar Fonte de Dados de Mercado (Binance/Simulador)",
                            "9. Sair"
                        }));

                switch (choice)
                {
                    case "1. Treinar Inteligência Artificial (MLP)":
                        TrainBrain();
                        break;
                    case "2. Carregar Inteligência Artificial salva":
                        LoadBrain();
                        break;
                    case "3. Executar Backtesting de Estratégias":
                        RunBacktesting();
                        break;
                    case "4. Iniciar Simulação em Tempo Real (Live)":
                        LiveSimulator.Start(_brain, TradingConfig.ActiveStrategy, _historicalData,
                    _candleBrain, _ensembleBrain, _normalizer, _candleNormalizer);
                        // Após sair do simulador, volta a atualizar o estado inicial do menu
                        UpdateInitialDashboardState();
                        break;
                    case "5. Configurar Períodos dos Indicadores":
                        ConfigureIndicators();
                        break;
                    case "6. Visualizar Métricas de Performance da IA":
                        ShowAiMetrics();
                        break;
                    case "7. Configurar Integração de Sinais (Telegram/Webhook)":
                        ConfigureSignalBridge();
                        break;
                    case "8. Configurar Fonte de Dados de Mercado (Binance/Simulador)":
                        ConfigureMarketDataSource();
                        break;
                    case "9. Sair":
                        showMenu = false;
                        AnsiConsole.MarkupLine("[yellow]Obrigado por utilizar o Robo Trader IA! Até logo.[/]");
                        break;
                }

                if (showMenu)
                {
                    AnsiConsole.WriteLine();
                    AnsiConsole.MarkupLine("[grey]Pressione qualquer tecla para voltar ao menu...[/]");
                    Console.ReadKey(true);
                }
            }

            // Desliga o servidor de Dashboard na saída do programa
            DashboardServer.Instance.Stop();
            }
            catch (Exception ex)
            {
                AnsiConsole.MarkupLine($"[bold red]❌ Erro Fatal no RoboTrader: {ex.Message}[/]");
                Console.WriteLine(ex.StackTrace);
                Console.WriteLine("\nPressione qualquer tecla para encerrar...");
                try { Console.ReadKey(); } catch { }
            }
        }

        private static void TrainBrain()
        {
            AnsiConsole.Clear();
            AnsiConsole.Write(new Rule("[yellow]Treinamento da Rede Neural (MLP)[/]").Centered());
            AnsiConsole.WriteLine();

            var modeChoice = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("[bold white]Escolha o modo de treinamento da IA:[/]")
                    .AddChoices(new[] {
                        "1. Treinamento Clássico (Estático - 1 ciclo)",
                        "2. Treinamento Progressivo Contínuo (Simulador evolucionário)",
                        "3. Voltar"
                    }));

            if (modeChoice == "3. Voltar") return;

            double learningRate = AnsiConsole.Prompt(
                new TextPrompt<double>("Qual a taxa de aprendizado ([green]Learning Rate[/])?")
                    .DefaultValue(0.05)
                    .Validate(val => val > 0.0 && val <= 1.0));

            if (modeChoice == "1. Treinamento Clássico (Estático - 1 ciclo)")
            {
                _brain.LossHistory.Clear();
                var trainCandles = GetCandlesFromSource(TradingConfig.TrainingDataSource, 5000);
                var valCandles = TradingConfig.TrainingDataSource == TradingConfig.ValidationDataSource ? trainCandles : GetCandlesFromSource(TradingConfig.ValidationDataSource, 2000);
                var prepared = PrepareTrainingData(trainCandles, valCandles, _brain);
                var trainInputs = prepared.trainInputs;
                var trainTargets = prepared.trainTargets;
                var valInputs = prepared.valInputs;
                var valTargets = prepared.valTargets;
                var testInputs = prepared.testInputs;
                var testTargets = prepared.testTargets;

                _normalizer = prepared.normalizer;
                _testInputs = testInputs;
                _testTargets = testTargets;
                NeuralNetwork.CurrentNormalizer = _normalizer;

                if (trainInputs.Length == 0)
                {
                    AnsiConsole.MarkupLine("[red]Dados insuficientes para treinamento! Aumente o histórico.[/]");
                    return;
                }

                int epochs = AnsiConsole.Prompt(
                    new TextPrompt<int>("Quantas [green]épocas[/] de treinamento?")
                        .DefaultValue(500)
                        .ValidationErrorMessage("[red]Digite um número inteiro válido maior que 0.[/]")
                        .Validate(val => val > 0));

                AnsiConsole.WriteLine();

                double finalError = 0;
                double currentLr = learningRate;
                int patience = 20;
                int epochsNoImprove = 0;
                double bestValLoss = double.MaxValue;
                var bestWeights = _brain.GetWeightsCopy();

                AnsiConsole.Progress()
                    .Columns(new ProgressColumn[]
                    {
                        new TaskDescriptionColumn(),
                        new ProgressBarColumn(),
                        new PercentageColumn(),
                        new RemainingTimeColumn(),
                        new SpinnerColumn()
                    })
                    .Start(ctx =>
                    {
                        var task = ctx.AddTask("[green]Ajustando pesos e biases...[/]", true, epochs);

                        for (int epoch = 0; epoch < epochs; epoch++)
                        {
                            double trainError = _brain.TrainEpoch(trainInputs, trainTargets, currentLr);
                            _brain.LossHistory.Add(trainError);
                            finalError = trainError;

                            double valLoss = valInputs.Length > 0 ? _brain.ComputeLoss(valInputs, valTargets) : trainError;

                            if (valLoss < bestValLoss - 1e-4)
                            {
                                bestValLoss = valLoss;
                                bestWeights = _brain.GetWeightsCopy();
                                epochsNoImprove = 0;
                            }
                            else
                            {
                                epochsNoImprove++;
                                if (epochsNoImprove % 4 == 0 && currentLr > 0.0001)
                                {
                                    currentLr = Math.Max(0.0001, currentLr * 0.5);
                                }
                            }

                            task.Increment(1);
                            task.Description = $"[green]Época[/] {(epoch + 1):D4}/{epochs:D4} | Erro: [yellow]{trainError:F6}[/] | Val: [cyan]{valLoss:F6}[/]";

                            var state = new TradingState
                            {
                                WinRate = 0.0, // durante o treino ainda não há medição
                                GlobalAccuracy = 0.0,
                                MemorySetups = _brain.TotalEpochsTrained + epoch + 1,
                                TopSetup = "RSI/EMA Cross",
                                BgStatus = "PROCESSANDO_DADOS",
                                BgCycles = epoch + 1,
                                BgBestWr = 0.0,
                                BuyForce = 50,
                                CurrentSignal = "HOLD",
                                SystemMessage = $"[TREINANDO IA] Época {epoch + 1}/{epochs} - Erro: {trainError:F6} | Val: {valLoss:F6}",
                                TerminalLogs = new List<string> {
                                    "<span class=\"text-cyan\">[INFO] Treinamento com normalização + early stopping.</span>",
                                    $"<span class=\"text-yellow\">[TREINO] Época {(epoch + 1):D4}/{epochs:D4} | Treino: {trainError:F6} | Val: {valLoss:F6}</span>"
                                }
                            };
                            DashboardServer.Instance.BroadcastState(state);

                            if (epochsNoImprove >= patience && valInputs.Length > 0)
                            {
                                _brain.RestoreWeights(bestWeights.weights, bestWeights.biases);
                                AnsiConsole.MarkupLine($"[yellow]Early stopping na época {epoch + 1}. Melhor val loss: {bestValLoss:F6}[/]");
                                break;
                            }
                        }
                    });

                if (valInputs.Length > 0)
                    _brain.RestoreWeights(bestWeights.weights, bestWeights.biases);

                _isTrained = true;
                _brain.TotalTrainingCycles = 1;
                _brain.TotalEpochsTrained += epochs;
                _brain.LastTrainingError = finalError;
                if (valInputs.Length > 0)
                    _brain.FindOptimalThreshold(valInputs, valTargets);
                _brain.SaveModel(MODEL_FILE);
                _normalizer.Save(NORMALIZER_FILE);

                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine($"[bold green]✔ Treinamento concluído com sucesso![/]");
                AnsiConsole.MarkupLine($"Erro final da rede: [yellow]{finalError:F6}[/]");
                AnsiConsole.MarkupLine($"Modelo salvo localmente em: [cyan]{MODEL_FILE}[/]");
                
                UpdateInitialDashboardState();
            }
            else
            {
                _brain.LossHistory.Clear();
                // Treinamento Progressivo Contínuo
                AnsiConsole.Clear();
                AnsiConsole.Write(new Rule("[yellow]Simulador de Treino Evolucionário Progressivo[/]").Centered());
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine("[grey]A IA começará treinando com 500 candles, aumentando 500 candles a cada ciclo.[/]");
                AnsiConsole.MarkupLine("[grey]Novos dados de Random Walk serão simulados a cada ciclo (evitando overfitting).[/]");
                AnsiConsole.MarkupLine("[bold red]Pressione a tecla 'Q' a qualquer momento para pausar e salvar o modelo.[/]");
                AnsiConsole.WriteLine();

                int size = 2000;
                int cycle = 1;
                bool trainingInProgress = true;
                int epochsPerCycle = 150;

                while (Console.KeyAvailable) Console.ReadKey(true);

                while (trainingInProgress)
                {
                    AnsiConsole.MarkupLine($"[bold cyan]=== Ciclo {cycle}: Histórico de {size} candles ===[/]");

                    List<Candle> trainCandles = GetCandlesFromSource(TradingConfig.TrainingDataSource, size);
                    List<Candle> valCandles = TradingConfig.TrainingDataSource == TradingConfig.ValidationDataSource ? trainCandles : GetCandlesFromSource(TradingConfig.ValidationDataSource, 2000);

                    var prepared = PrepareTrainingData(trainCandles, valCandles, _brain);
                    var trainInputs = prepared.trainInputs;
                    var trainTargets = prepared.trainTargets;
                    var valInputs = prepared.valInputs;
                    var valTargets = prepared.valTargets;
                    var testInputs = prepared.testInputs;
                    var testTargets = prepared.testTargets;

                    _normalizer = prepared.normalizer;
                    _testInputs = testInputs;
                    _testTargets = testTargets;
                    NeuralNetwork.CurrentNormalizer = _normalizer;

                    if (trainInputs.Length == 0)
                    {
                        size += 500;
                        continue;
                    }

                    double finalError = 0;
                    double currentLr = learningRate;
                    AnsiConsole.Progress()
                        .Columns(new ProgressColumn[]
                        {
                            new TaskDescriptionColumn(),
                            new ProgressBarColumn(),
                            new PercentageColumn(),
                            new SpinnerColumn()
                        })
                        .Start(ctx =>
                        {
                            var task = ctx.AddTask($"Treinando ciclo {cycle}...", true, epochsPerCycle);

                            for (int epoch = 0; epoch < epochsPerCycle; epoch++)
                            {
                                if (!_isTrainingInProgress || !trainingInProgress) break;

                                double trainError = _brain.TrainEpoch(trainInputs, trainTargets, currentLr);
                                _brain.LossHistory.Add(trainError);
                                currentLr *= 0.995;
                                finalError = trainError;

                                task.Increment(1);
                                task.Description = $"[green]Ciclo {cycle}[/] | Época {epoch + 1}/{epochsPerCycle} | Erro: [yellow]{trainError:F6}[/]";

                                var state = new TradingState
                                {
                                    WinRate = 0.0, // durante o treino ainda não há medição
                                    GlobalAccuracy = 0.0,
                                    MemorySetups = _brain.TotalEpochsTrained + epoch + 1,
                                    TopSetup = "Evolução IA",
                                    BgStatus = "TREINANDO",
                                    BgCycles = cycle,
                                    BgBestWr = 0.0,
                                    BuyForce = 50,
                                    CurrentSignal = "HOLD",
                                    SystemMessage = $"[TREINO EVOLUCIONÁRIO] Ciclo {cycle} - Época {epoch + 1} - Erro: {trainError:F6}",
                                    TerminalLogs = new List<string> {
                                        $"<span class=\"text-cyan\">[EVO] Ciclo {cycle} iniciado com {size} candles.</span>",
                                        $"<span class=\"text-yellow\">[EVO] Época {epoch + 1}/{epochsPerCycle} | Erro: {trainError:F6}</span>"
                                    }
                                };
                                DashboardServer.Instance.BroadcastState(state);
                            }
                        });

                    AnsiConsole.MarkupLine($"[green]✔ Ciclo {cycle} finalizado. Erro Médio:[/] [yellow]{finalError:F6}[/]");
                    
                    _isTrained = true;
                    _brain.TotalTrainingCycles = cycle;
                    _brain.TotalEpochsTrained += epochsPerCycle;
                    _brain.LastTrainingError = finalError;
                    if (valInputs.Length > 0)
                        _brain.FindOptimalThreshold(valInputs, valTargets);
                    _brain.SaveModel(MODEL_FILE);
                    _normalizer.Save(NORMALIZER_FILE);

                    UpdateInitialDashboardState();
                    
                    AnsiConsole.WriteLine();

                    if (Console.KeyAvailable)
                    {
                        var key = Console.ReadKey(true).Key;
                        if (key == ConsoleKey.Q)
                        {
                            AnsiConsole.MarkupLine("[yellow]▶ Interrupção solicitada! Treinamento finalizado com sucesso.[/]");
                            AnsiConsole.MarkupLine($"[green]✔ Cérebro de IA salvo em {MODEL_FILE}![/]");
                            trainingInProgress = false;
                            break;
                        }
                    }

                    size += 500;
                    cycle++;
                    Thread.Sleep(800);
                }
            }
        }

        private static void TrainCandleBrain(int epochs = 500, double lr = 0.005)
        {
            try
            {
                if (_historicalData == null || _historicalData.Count < 20)
                {
                    EndTraining();
                    return;
                }

                if (_candleBrain == null)
                    _candleBrain = new NeuralNetwork(CandleFeatureExtractor.FeatureCount, new[] { 16, 8 }, 1);

                _candleBrain.LossHistory.Clear();

                var prepared = PrepareCandleTrainingData(_historicalData, _candleBrain);
                var trainInputs = prepared.trainInputs;
                var trainTargets = prepared.trainTargets;
                var valInputs = prepared.valInputs;
                var valTargets = prepared.valTargets;
                var testInputs = prepared.testInputs;
                var testTargets = prepared.testTargets;

                _candleNormalizer = prepared.normalizer;
                _candleTestInputs = testInputs;
                _candleTestTargets = testTargets;

                if (trainInputs.Length == 0)
                {
                    EndTraining();
                    var state = GetDashboardStateWithLatestData();
                    state.SystemMessage = "[ERRO] Dados insuficientes para treinar rede de candles!";
                    DashboardServer.Instance.BroadcastState(state);
                    return;
                }

                double currentLr = lr;
                int patience = 20;
                int epochsNoImprove = 0;
                double bestValLoss = double.MaxValue;
                var bestWeights = _candleBrain.GetWeightsCopy();

                for (int epoch = 0; epoch < epochs; epoch++)
                {
                    if (!_isTrainingInProgress) break;

                    double trainError = _candleBrain.TrainEpoch(trainInputs, trainTargets, currentLr);
                    _candleBrain.LossHistory.Add(trainError);

                    double valLoss = valInputs.Length > 0 ? _candleBrain.ComputeLoss(valInputs, valTargets) : trainError;

                    if (valLoss < bestValLoss - 1e-4)
                    {
                        bestValLoss = valLoss;
                        bestWeights = _candleBrain.GetWeightsCopy();
                        epochsNoImprove = 0;
                    }
                    else
                    {
                        epochsNoImprove++;
                        if (epochsNoImprove % 4 == 0 && currentLr > 0.0001)
                        {
                            currentLr = Math.Max(0.0001, currentLr * 0.5);
                        }
                    }

                    var state = GetDashboardStateWithLatestData();
                    state.BgStatus = "TREINANDO_CANDLES";
                    state.BgCycles = epoch + 1;
                    state.SystemMessage = $"[CANDLE NN] Época {epoch + 1}/{epochs} - Erro: {trainError:F6} | Val: {valLoss:F6}";
                    state.TerminalLogs = new List<string> {
                        $"<span class=\"text-cyan\">[CANDLE NN] Treinando rede de padrões de candle...</span>",
                        $"<span class=\"text-yellow\">[CANDLE NN] Época {(epoch + 1):D4}/{epochs:D4} | Treino: {trainError:F6} | Val: {valLoss:F6}</span>"
                    };
                    DashboardServer.Instance.BroadcastState(state);

                    if (epochsNoImprove >= patience && valInputs.Length > 0)
                    {
                        _candleBrain.RestoreWeights(bestWeights.weights, bestWeights.biases);
                        state.SystemMessage = $"[CANDLE NN] Early stopping na época {epoch + 1}. Melhor val loss: {bestValLoss:F6}";
                        DashboardServer.Instance.BroadcastState(state);
                        break;
                    }
                }

                if (_isTrainingInProgress && valInputs.Length > 0)
                    _candleBrain.RestoreWeights(bestWeights.weights, bestWeights.biases);

                _candleTrained = true;
                _candleBrain.TotalTrainingCycles = 1;
                _candleBrain.TotalEpochsTrained += epochs;
                _candleBrain.LastTrainingError = _candleBrain.ComputeLoss(trainInputs, trainTargets);
                if (valInputs.Length > 0)
                    _candleBrain.FindOptimalThreshold(valInputs, valTargets);
                _candleBrain.SaveModel(CANDLE_MODEL_FILE);
                _candleNormalizer.Save(CANDLE_NORMALIZER_FILE);

                EndTraining();

                var endState = GetDashboardStateWithLatestData();
                endState.SystemMessage = "[SUCESSO] Rede Neural de Candles treinada!";
                DashboardServer.Instance.BroadcastState(endState);
            }
            catch (Exception ex)
            {
                EndTraining();
                var state = GetDashboardStateWithLatestData();
                state.SystemMessage = $"[ERRO] Treinamento de candles: {ex.Message}";
                DashboardServer.Instance.BroadcastState(state);
            }
        }

        private static void TrainEnsembleBrain(int epochs = 300, double lr = 0.03)
        {
            try
            {
                if (_historicalData == null || _historicalData.Count < 20)
                {
                    EndTraining();
                    return;
                }

                if (_ensembleBrain == null)
                    _ensembleBrain = new NeuralNetwork(2, new[] { 4 }, 1);

                _ensembleBrain.LossHistory.Clear();

                var indicators = TechnicalIndicators.CalculateAll(_historicalData);

                var allInputs = new List<double[]>();
                var allTargets = new List<double[]>();

                int start = Math.Max(TradingConfig.EmaMacroPeriod, 30);
                for (int i = start; i < _historicalData.Count - 3; i++)
                {
                    double diff = (double)(_historicalData[i + 3].Close - _historicalData[i].Close);
                    double atrVal = (double)(indicators.Atr[i] ?? 0);
                    double threshold = atrVal * 0.5;

                    double label;
                    if (diff > threshold)
                        label = 1.0;
                    else if (diff < -threshold)
                        label = 0.0;
                    else
                        continue;

                    var indFeatures = Strategy.ExtractFeatures(_historicalData, indicators, i);
                    var candleFeatures = CandleFeatureExtractor.Extract(_historicalData, i);
                    if (indFeatures == null || candleFeatures == null) continue;

                    double indicatorPred = _brain.Predict(_normalizer.Normalize(indFeatures));
                    double candlePred = _candleBrain.Predict(_candleNormalizer.Normalize(candleFeatures));

                    allInputs.Add(new double[] { indicatorPred, candlePred });
                    allTargets.Add(new double[] { label });
                }

                if (allInputs.Count == 0)
                {
                    EndTraining();
                    var state = GetDashboardStateWithLatestData();
                    state.SystemMessage = "[ERRO] Dados insuficientes para treinar rede ensemble!";
                    DashboardServer.Instance.BroadcastState(state);
                    return;
                }

                // Embargo de 3 candles nas fronteiras + conjunto de teste próprio:
                // sobrescrever _testInputs com vetores de 2 features quebrava GET_AI_METRICS.
                const int embargo = 3;
                int total = allInputs.Count;
                int trainEnd = (int)(total * 0.6);
                int valEnd = (int)(total * 0.8);

                var trainInputs = allInputs.Take(Math.Max(0, trainEnd - embargo)).ToArray();
                var trainTargets = allTargets.Take(Math.Max(0, trainEnd - embargo)).ToArray();
                var valInputs = allInputs.Skip(trainEnd).Take(Math.Max(0, valEnd - trainEnd - embargo)).ToArray();
                var valTargets = allTargets.Skip(trainEnd).Take(Math.Max(0, valEnd - trainEnd - embargo)).ToArray();
                var testInputs = allInputs.Skip(valEnd).ToArray();
                var testTargets = allTargets.Skip(valEnd).ToArray();

                _ensembleTestInputs = testInputs;
                _ensembleTestTargets = testTargets;

                double currentLr = lr;
                int patience = 15;
                int epochsNoImprove = 0;
                double bestValLoss = double.MaxValue;
                var bestWeights = _ensembleBrain.GetWeightsCopy();

                for (int epoch = 0; epoch < epochs; epoch++)
                {
                    if (!_isTrainingInProgress) break;

                    double trainError = _ensembleBrain.TrainEpoch(trainInputs, trainTargets, currentLr);
                    _ensembleBrain.LossHistory.Add(trainError);
                    currentLr *= 0.995;

                    double valLoss = valInputs.Length > 0 ? _ensembleBrain.ComputeLoss(valInputs, valTargets) : trainError;

                    if (valLoss < bestValLoss)
                    {
                        bestValLoss = valLoss;
                        bestWeights = _ensembleBrain.GetWeightsCopy();
                        epochsNoImprove = 0;
                    }
                    else
                    {
                        epochsNoImprove++;
                    }

                    var state = GetDashboardStateWithLatestData();
                    state.BgStatus = "TREINANDO_ENSEMBLE";
                    state.BgCycles = epoch + 1;
                    state.SystemMessage = $"[ENSEMBLE NN] Época {epoch + 1}/{epochs} - Erro: {trainError:F6} | Val: {valLoss:F6}";
                    state.TerminalLogs = new List<string> {
                        $"<span class=\"text-cyan\">[ENSEMBLE NN] Treinando meta-ensemble...</span>",
                        $"<span class=\"text-yellow\">[ENSEMBLE NN] Época {(epoch + 1):D4}/{epochs:D4} | Treino: {trainError:F6} | Val: {valLoss:F6}</span>"
                    };
                    DashboardServer.Instance.BroadcastState(state);

                    if (epochsNoImprove >= patience && valInputs.Length > 0)
                    {
                        _ensembleBrain.RestoreWeights(bestWeights.weights, bestWeights.biases);
                        state.SystemMessage = $"[ENSEMBLE NN] Early stopping na época {epoch + 1}. Melhor val loss: {bestValLoss:F6}";
                        DashboardServer.Instance.BroadcastState(state);
                        break;
                    }
                }

                if (_isTrainingInProgress && valInputs.Length > 0)
                    _ensembleBrain.RestoreWeights(bestWeights.weights, bestWeights.biases);

                _ensembleTrained = true;
                _ensembleBrain.TotalTrainingCycles = 1;
                _ensembleBrain.TotalEpochsTrained += epochs;
                _ensembleBrain.LastTrainingError = _ensembleBrain.ComputeLoss(trainInputs, trainTargets);
                if (valInputs.Length > 0)
                    _ensembleBrain.FindOptimalThreshold(valInputs, valTargets);
                _ensembleBrain.SaveModel(ENSEMBLE_MODEL_FILE);

                EndTraining();

                var endState = GetDashboardStateWithLatestData();
                endState.SystemMessage = "[SUCESSO] Meta-Ensemble treinado!";
                DashboardServer.Instance.BroadcastState(endState);
            }
            catch (Exception ex)
            {
                EndTraining();
                var state = GetDashboardStateWithLatestData();
                state.SystemMessage = $"[ERRO] Treinamento ensemble: {ex.Message}";
                DashboardServer.Instance.BroadcastState(state);
            }
        }

        private static void LoadBrain()
        {
            if (File.Exists(MODEL_FILE))
            {
                var loaded = NeuralNetwork.LoadModel(MODEL_FILE);
                if (loaded != null)
                {
                    _brain = loaded;
                    _isTrained = true;
                    AnsiConsole.MarkupLine($"[green]✔ Modelo carregado com sucesso de {MODEL_FILE}![/]");
                }
                else
                {
                    AnsiConsole.MarkupLine("[red]❌ Falha ao carregar o modelo de rede neural.[/]");
                }
            }
            else
            {
                AnsiConsole.MarkupLine($"[red]❌ Nenhum modelo salvo encontrado em {MODEL_FILE}. Por favor, treine a IA primeiro.[/]");
            }
        }

        private static void RunBacktesting()
        {
            AnsiConsole.Clear();
            AnsiConsole.Write(new Rule("[yellow]Backtesting das Estratégias[/]").Centered());
            AnsiConsole.WriteLine();

            int totalData = _historicalData.Count;
            int trainLimit = (int)(totalData * 0.7);

            AnsiConsole.MarkupLine($"Período de teste: [cyan]{totalData - trainLimit}[/] candles (últimos 30% dos dados).");
            AnsiConsole.MarkupLine("Processando simulações...");
            AnsiConsole.WriteLine();

            // Roda o backtest nas 3 estratégias
            var technicalResult = Backtester.Run(_historicalData, StrategyType.TechnicalOnly, null, 10000m, 0.001m, trainLimit);
            var aiResult = Backtester.Run(_historicalData, StrategyType.AiOnly, _brain, 10000m, 0.001m, trainLimit);
            var ensembleResult = Backtester.Run(_historicalData, StrategyType.Ensemble, _brain, 10000m, 0.001m, trainLimit);

            // Exibe a tabela de comparação
            var table = new Table().Border(TableBorder.Rounded);
            table.AddColumn("[bold]Estratégia[/]");
            table.AddColumn("[bold]Capital Inicial[/]");
            table.AddColumn("[bold]Capital Final[/]");
            table.AddColumn("[bold]Lucro Líquido[/]");
            table.AddColumn("[bold]Trades[/]");
            table.AddColumn("[bold]Win Rate %[/]");
            table.AddColumn("[bold]Max Drawdown %[/]");

            AddResultRow(table, "Apenas Técnica", technicalResult);
            AddResultRow(table, "Apenas IA", aiResult);
            AddResultRow(table, "Híbrida (Ensemble)", ensembleResult);

            AnsiConsole.Write(table);
            AnsiConsole.WriteLine();

            // Exibir logs do Ensemble (Híbrida)
            if (ensembleResult.Trades.Count > 0)
            {
                AnsiConsole.Write(new Rule("[cyan]Últimos Trades da Estratégia Híbrida[/]").LeftJustified());
                var tradesTable = new Table().Border(TableBorder.Minimal);
                tradesTable.AddColumn("Entrada");
                tradesTable.AddColumn("Saída");
                tradesTable.AddColumn("Preço Ent.");
                tradesTable.AddColumn("Preço Saí.");
                tradesTable.AddColumn("Lucro %");
                tradesTable.AddColumn("Confiança IA");

                var lastTrades = ensembleResult.Trades.TakeLast(5).ToList();
                foreach (var trade in lastTrades)
                {
                    string plColor = trade.ProfitLossPercent >= 0 ? "green" : "red";
                    tradesTable.AddRow(
                        trade.EntryTime.ToString("yyyy-MM-dd HH:mm"),
                        trade.ExitTime.ToString("yyyy-MM-dd HH:mm"),
                        $"${trade.EntryPrice:F2}",
                        $"${trade.ExitPrice:F2}",
                        $"[{plColor}]{trade.ProfitLossPercent:F2}%[/]",
                        $"{trade.AiConfidenceAtEntry * 100:F1}%"
                    );
                }
                AnsiConsole.Write(tradesTable);
            }
            else
            {
                AnsiConsole.MarkupLine("[grey]Nenhum trade foi executado no período de testes pela estratégia Híbrida.[/]");
            }
        }

        private static void AddResultRow(Table table, string name, BacktestResult res)
        {
            string profitColor = res.NetProfit >= 0 ? "green" : "red";
            table.AddRow(
                name,
                $"${res.InitialBalance:N2}",
                $"${res.FinalBalance:N2}",
                $"[{profitColor}]+${res.NetProfit:N2} ({res.NetProfitPercent:F2}%)[/]",
                res.TotalTrades.ToString(),
                $"{res.WinRate:F1}%",
                $"[red]{res.MaxDrawdown:F2}%[/]"
            );
        }

        private static void ConfigureIndicators()
        {
            AnsiConsole.Clear();
            AnsiConsole.Write(new Rule("[yellow]Configuração de Indicadores[/]").Centered());
            AnsiConsole.WriteLine();

            AnsiConsole.MarkupLine($"Período RSI Atual: [green]{TradingConfig.RsiPeriod}[/]");
            AnsiConsole.MarkupLine($"Período SMA Curta Atual (SMA 7): [green]{TradingConfig.SmaShortPeriod}[/]");
            AnsiConsole.MarkupLine($"Período SMA Média Atual (SMA 14): [green]{TradingConfig.SmaMediumPeriod}[/]");
            AnsiConsole.MarkupLine($"Período SMA Longa Atual (SMA 50): [green]{TradingConfig.SmaLongPeriod}[/]");
            AnsiConsole.MarkupLine($"Período EMA Macro Atual (EMA 100): [green]{TradingConfig.EmaMacroPeriod}[/]");
            AnsiConsole.WriteLine();

            int rsi = AnsiConsole.Prompt(
                new TextPrompt<int>("Novo período para o [cyan]RSI[/]:")
                    .DefaultValue(TradingConfig.RsiPeriod)
                    .Validate(val => val > 2 && val < 50 ? ValidationResult.Success() : ValidationResult.Error("[red]O período do RSI deve ser entre 3 e 49.[/]")));

            int smaShort = AnsiConsole.Prompt(
                new TextPrompt<int>("Novo período para a [cyan]SMA Curta[/]:")
                    .DefaultValue(TradingConfig.SmaShortPeriod)
                    .Validate(val => val > 1 && val < TradingConfig.SmaMediumPeriod ? ValidationResult.Success() : ValidationResult.Error($"[red]A SMA Curta deve ser maior que 1 e menor que a SMA Média ({TradingConfig.SmaMediumPeriod}).[/]")));

            int smaMedium = AnsiConsole.Prompt(
                new TextPrompt<int>("Novo período para a [cyan]SMA Média[/]:")
                    .DefaultValue(TradingConfig.SmaMediumPeriod)
                    .Validate(val => val > smaShort && val < TradingConfig.SmaLongPeriod ? ValidationResult.Success() : ValidationResult.Error($"[red]A SMA Média deve ser maior que a SMA Curta ({smaShort}) e menor que a SMA Longa ({TradingConfig.SmaLongPeriod}).[/]")));

            int smaLong = AnsiConsole.Prompt(
                new TextPrompt<int>("Novo período para a [cyan]SMA Longa[/]:")
                    .DefaultValue(TradingConfig.SmaLongPeriod)
                    .Validate(val => val > smaMedium && val < TradingConfig.EmaMacroPeriod ? ValidationResult.Success() : ValidationResult.Error($"[red]A SMA Longa deve ser maior que a SMA Média ({smaMedium}) e menor que a EMA Macro ({TradingConfig.EmaMacroPeriod}).[/]")));

            int emaMacro = AnsiConsole.Prompt(
                new TextPrompt<int>("Novo período para a [cyan]EMA Macro[/]:")
                    .DefaultValue(TradingConfig.EmaMacroPeriod)
                    .Validate(val => val > smaLong && val <= 200 ? ValidationResult.Success() : ValidationResult.Error($"[red]A EMA Macro deve ser maior que a SMA Longa ({smaLong}) e menor ou igual a 200.[/]")));

            TradingConfig.RsiPeriod = rsi;
            TradingConfig.SmaShortPeriod = smaShort;
            TradingConfig.SmaMediumPeriod = smaMedium;
            TradingConfig.SmaLongPeriod = smaLong;
            TradingConfig.EmaMacroPeriod = emaMacro;

            TradingConfig.Save();

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[bold yellow]⚠ Atenção: Ao alterar os parâmetros dos indicadores, os dados de treino da IA mudam.[/]");
            AnsiConsole.MarkupLine("[bold yellow]Recomenda-se re-treinar a Inteligência Artificial (Opção 1) para calibrar as decisões.[/]");
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[green]✔ Configurações de indicadores salvas com sucesso![/]");
        }

        private static void ShowAiMetrics()
        {
            try
            {
                AnsiConsole.Clear();
            }
            catch (System.IO.IOException)
            {
                // Ignora se a saída estiver redirecionada (sem console interativo)
            }
            AnsiConsole.Write(new Rule("[yellow]Métricas de Performance da Inteligência Artificial[/]").Centered());
            AnsiConsole.WriteLine();

            if (!_isTrained)
            {
                AnsiConsole.MarkupLine("[bold red]❌ A Inteligência Artificial ainda não foi treinada ou carregada![/]");
                AnsiConsole.MarkupLine("[grey]Por favor, efetue o treinamento (Opção 1) antes de analisar as métricas.[/]");
                return;
            }

            // Estatísticas de Treino
            var infoTable = new Table().Border(TableBorder.Rounded).BorderColor(Color.Cyan);
            infoTable.AddColumn("[bold]Parâmetro[/]");
            infoTable.AddColumn("[bold]Valor Registrado[/]");
            string hiddenStr = string.Join("x", _brain.HiddenLayerSizes ?? new int[0]);
            infoTable.AddRow("Arquitetura da Rede", $"{_brain.InputSize} Inputs -> {hiddenStr} Hidden -> {_brain.OutputSize} Output");
            infoTable.AddRow("Ciclos de Treino Realizados", $"{_brain.TotalTrainingCycles}");
            infoTable.AddRow("Soma de Épocas de Treinamento", $"{_brain.TotalEpochsTrained}");
            infoTable.AddRow("Último Erro Médio de Treino", $"[yellow]{_brain.LastTrainingError:F6}[/]");
            
            AnsiConsole.Write(new Panel(infoTable).Header("[bold cyan] Metadados da Rede Neural (MLP) [/]").BorderColor(Color.Cyan));
            AnsiConsole.WriteLine();

            // Usa EXATAMENTE o conjunto de teste separado no treino (já normalizado)
            // e o mesmo limiar calibrado em validação. Antes havia uma quarta definição
            // de acurácia, com features cruas e rótulo sem filtro de ATR.
            var m = EvaluateBinary(_brain, _testInputs, _testTargets);
            int tp = m.TruePositives;
            int fp = m.FalsePositives;
            int tn = m.TrueNegatives;
            int fn = m.FalseNegatives;
            int totalTests = m.Total;
            double accuracy = m.Accuracy;
            double precision = m.Precision;
            double recall = m.Recall;
            double f1Score = m.F1;

            if (_testInputs == null || totalTests == 0)
            {
                AnsiConsole.MarkupLine("[red]Erro: treine a IA para gerar um conjunto de teste e calcular as métricas.[/]");
                return;
            }

            // Painel das métricas
            var metricsTable = new Table().Border(TableBorder.Rounded).BorderColor(Color.Green);
            metricsTable.AddColumn("[bold]Métrica[/]");
            metricsTable.AddColumn("[bold]Valor (%) / Detalhes[/]");
            metricsTable.AddRow("Acurácia (Assertividade Geral)", $"[bold green]{accuracy:F2}%[/]");
            metricsTable.AddRow("Precisão (Evita falsos BUYs)", $"{precision:F2}% (Taxa de acerto nos sinais de Alta)");
            metricsTable.AddRow("Sensibilidade (Recall)", $"{recall:F2}% (Alta capturada de movimentos reais)");
            metricsTable.AddRow("F1-Score (Média Ponderada)", $"{f1Score:F2}%");
            metricsTable.AddRow("Total de Exemplos de Teste", $"{totalTests} candles");

            AnsiConsole.Write(new Panel(metricsTable).Header("[bold green] Estatísticas de Classificação [/]").BorderColor(Color.Green));
            AnsiConsole.WriteLine();

            // Desenhar a Matriz de Confusão
            var matTable = new Table().Border(TableBorder.Square);
            matTable.AddColumn("Real \\ Previsto");
            matTable.AddColumn("PREVIU ALTA (p > 50%)");
            matTable.AddColumn("PREVIU QUEDA (p <= 50%)");
            
            matTable.AddRow("SUBIU REALMENTE", $"[green]Verdadeiro Positivo (TP): {tp}[/]", $"[red]Falso Negativo (FN): {fn}[/]");
            matTable.AddRow("CAIU REALMENTE", $"[red]Falso Positivo (FP): {fp}[/]", $"[green]Verdadeiro Negativo (TN): {tn}[/]");

            AnsiConsole.Write(new Panel(matTable).Header("[bold yellow] Matriz de Confusão [/]").BorderColor(Color.Yellow));
        }

        private static void ConfigureSignalBridge()
        {
            bool configuring = true;
            while (configuring)
            {
                AnsiConsole.Clear();
                AnsiConsole.Write(new Rule("[yellow]Configuração de Integração de Sinais[/]").Centered());
                AnsiConsole.WriteLine();

                AnsiConsole.MarkupLine($"Alertas do Telegram: {(TradingConfig.EnableTelegram ? "[green]ATIVADO[/]" : "[red]DESATIVADO[/]")}");
                AnsiConsole.MarkupLine($"Alertas do Webhook: {(TradingConfig.EnableWebhook ? "[green]ATIVADO[/]" : "[red]DESATIVADO[/]")}");
                if (TradingConfig.EnableTelegram)
                {
                    var maskedToken = string.IsNullOrEmpty(TradingConfig.TelegramBotToken)
                        ? "não cadastrado"
                        : new string('*', Math.Min(8, TradingConfig.TelegramBotToken.Length)) + " (oculto)";
                    AnsiConsole.MarkupLine($"  Bot Token: [grey]{maskedToken}[/]");
                    AnsiConsole.MarkupLine($"  Chat ID: [grey]{(string.IsNullOrEmpty(TradingConfig.TelegramChatId) ? "não cadastrado" : TradingConfig.TelegramChatId)}[/]");
                }
                if (TradingConfig.EnableWebhook)
                {
                    AnsiConsole.MarkupLine($"  Webhook URL: [grey]{(string.IsNullOrEmpty(TradingConfig.WebhookUrl) ? "não cadastrado" : TradingConfig.WebhookUrl)}[/]");
                }
                AnsiConsole.WriteLine();

                var choice = AnsiConsole.Prompt(
                    new SelectionPrompt<string>()
                        .Title("[bold white]Selecione uma opção de rede:[/]")
                        .AddChoices(new[] {
                            "1. Alternar Estado do Telegram Bot",
                            "2. Alternar Estado do Webhook",
                            "3. Cadastrar Token e Chat ID do Telegram",
                            "4. Cadastrar URL do Webhook",
                            "5. Testar Envio no Telegram Bot",
                            "6. Testar Conexão do Webhook",
                            "7. Voltar"
                        }));

                switch (choice)
                {
                    case "1. Alternar Estado do Telegram Bot":
                        TradingConfig.EnableTelegram = !TradingConfig.EnableTelegram;
                        TradingConfig.Save();
                        break;
                    case "2. Alternar Estado do Webhook":
                        TradingConfig.EnableWebhook = !TradingConfig.EnableWebhook;
                        TradingConfig.Save();
                        break;
                    case "3. Cadastrar Token e Chat ID do Telegram":
                        TradingConfig.TelegramBotToken = AnsiConsole.Ask<string>("Digite o [cyan]Telegram Bot Token[/]:");
                        TradingConfig.TelegramChatId = AnsiConsole.Ask<string>("Digite o [cyan]Telegram Chat ID/Canal[/]:");
                        TradingConfig.Save();
                        break;
                    case "4. Cadastrar URL do Webhook":
                        TradingConfig.WebhookUrl = AnsiConsole.Ask<string>("Digite a [cyan]URL do Webhook[/] (Ex: http://localhost:8888/api/signals):");
                        TradingConfig.Save();
                        break;
                    case "5. Testar Envio no Telegram Bot":
                        if (string.IsNullOrEmpty(TradingConfig.TelegramBotToken) || string.IsNullOrEmpty(TradingConfig.TelegramChatId))
                        {
                            AnsiConsole.MarkupLine("[red]Cadastre o Bot Token e Chat ID primeiro![/]");
                            Thread.Sleep(1500);
                        }
                        else
                        {
                            AnsiConsole.MarkupLine("[yellow]Enviando sinal de teste para o Telegram...[/]");
                            bool ok = SignalBridge.TestTelegramAsync(TradingConfig.TelegramBotToken, TradingConfig.TelegramChatId).GetAwaiter().GetResult();
                            if (ok) AnsiConsole.MarkupLine("[green]✔ Teste concluído! Verifique seu Telegram.[/]");
                            else AnsiConsole.MarkupLine("[red]❌ Falha ao enviar teste do Telegram. Verifique as credenciais e internet.[/]");
                            Thread.Sleep(2000);
                        }
                        break;
                    case "6. Testar Conexão do Webhook":
                        if (string.IsNullOrEmpty(TradingConfig.WebhookUrl))
                        {
                            AnsiConsole.MarkupLine("[red]Cadastre a URL do Webhook primeiro![/]");
                            Thread.Sleep(1500);
                        }
                        else
                        {
                            AnsiConsole.MarkupLine("[yellow]Enviando requisição POST de teste para o Webhook...[/]");
                            bool ok = SignalBridge.TestWebhookAsync(TradingConfig.WebhookUrl).GetAwaiter().GetResult();
                            if (ok) AnsiConsole.MarkupLine("[green]✔ Teste concluído! Webhook respondeu com sucesso.[/]");
                            else AnsiConsole.MarkupLine("[red]❌ Falha ao conectar ao Webhook. Verifique a URL ou o servidor local.[/]");
                            Thread.Sleep(2000);
                        }
                        break;
                    case "7. Voltar":
                        configuring = false;
                        break;
                }
            }
        }

        private static void ConfigureMarketDataSource()
        {
            bool configuring = true;
            while (configuring)
            {
                AnsiConsole.Clear();
                AnsiConsole.Write(new Rule("[yellow]Configuração de Fonte de Dados de Mercado[/]").Centered());
                AnsiConsole.WriteLine();

                AnsiConsole.MarkupLine($"Modo de Dados: {(TradingConfig.UseRealData ? "[green]MERCADO REAL (Binance)[/]" : "[yellow]SIMULADO (Random Walk)[/]")}");
                AnsiConsole.MarkupLine($"Ativo Real: [cyan]{TradingConfig.RealDataSymbol}[/]");
                AnsiConsole.MarkupLine($"Intervalo Real: [cyan]{TradingConfig.RealDataInterval}[/]");
                AnsiConsole.WriteLine();

                AnsiConsole.MarkupLine("\nPares disponíveis: ");
                foreach (var s in TradingConfig.GetSymbolsSnapshot())
                {
                    string marker = s == TradingConfig.RealDataSymbol ? "[green] ✓ ATIVO[/]" : "";
                    AnsiConsole.MarkupLine($"  [cyan]{s}[/]{marker}");
                }

                var choice = AnsiConsole.Prompt(
                    new SelectionPrompt<string>()
                        .Title("[bold white]Selecione uma opção:[/]")
                        .AddChoices(new[] {
                            "1. Alternar Modo de Dados (Simulado/Real)",
                            "2. Alterar Ativo (Símbolo da Binance)",
                            "3. Gerenciar Lista de Pares",
                            "4. Alterar Intervalo (1m, 3m, 5m, 15m, 30m, 1h)",
                            "5. Voltar"
                        }));

                switch (choice)
                {
                    case "1. Alternar Modo de Dados (Simulado/Real)":
                        TradingConfig.UseRealData = !TradingConfig.UseRealData;
                        TradingConfig.Save();
                        LoadHistoricalData();
                        break;
                    case "2. Alterar Ativo (Símbolo da Binance)":
                        string newSymbol = AnsiConsole.Ask<string>("Digite o símbolo do ativo da Binance (Ex: BTCUSDT, ETHUSDT):").ToUpper().Trim();
                        AnsiConsole.MarkupLine("[yellow]Verificando conectividade com a Binance para o ativo...[/]");
                        bool ok = BinanceService.TestConnectionAsync(newSymbol).GetAwaiter().GetResult();
                        if (ok)
                        {
                            if (IsValidSymbol(newSymbol))
                            {
                                TradingConfig.AddSymbol(newSymbol);
                                TradingConfig.RealDataSymbol = newSymbol;
                            }
                            else
                            {
                                AnsiConsole.MarkupLine("[red]Símbolo inválido.[/]");
                                break;
                            }
                            TradingConfig.Save();
                            AnsiConsole.MarkupLine($"[green]✔ Ativo configurado com sucesso para {newSymbol}![/]");
                            LoadHistoricalData();
                        }
                        else
                        {
                            AnsiConsole.MarkupLine("[red]❌ Ativo inválido ou falha de rede. Configuração não alterada.[/]");
                        }
                        Thread.Sleep(1500);
                        break;
                    case "3. Gerenciar Lista de Pares":
                        string action = AnsiConsole.Prompt(
                            new SelectionPrompt<string>()
                                .Title("Escolha uma ação:")
                                .AddChoices(new[] { "Adicionar par", "Remover par", "Voltar" }));
                        if (action == "Adicionar par")
                        {
                            string addSym = AnsiConsole.Ask<string>("Digite o símbolo para adicionar (Ex: ADAUSDT):").ToUpper().Trim();
                            if (IsValidSymbol(addSym) && TradingConfig.AddSymbol(addSym))
                            {
                                TradingConfig.Save();
                                AnsiConsole.MarkupLine($"[green]✔ {addSym} adicionado à lista![/]");
                            }
                            else
                            {
                                AnsiConsole.MarkupLine("[yellow]Símbolo já existe ou inválido.[/]");
                            }
                        }
                        else if (action == "Remover par")
                        {
                            var symbolSnapshot = TradingConfig.GetSymbolsSnapshot();
                            if (symbolSnapshot.Length <= 1)
                            {
                                AnsiConsole.MarkupLine("[red]Não é possível remover o único par da lista.[/]");
                            }
                            else
                            {
                                var remSym = AnsiConsole.Prompt(
                                    new SelectionPrompt<string>()
                                        .Title("Escolha o par para remover:")
                                        .AddChoices(symbolSnapshot));
                                if (TradingConfig.RemoveSymbol(remSym))
                                {
                                    TradingConfig.Save();
                                    AnsiConsole.MarkupLine($"[green]✔ {remSym} removido da lista![/]");
                                    LoadHistoricalData();
                                }
                            }
                        }
                        Thread.Sleep(1000);
                        break;
                    case "4. Alterar Intervalo (1m, 3m, 5m, 15m, 30m, 1h)":
                        string newInterval = AnsiConsole.Prompt(
                            new SelectionPrompt<string>()
                                .Title("Escolha o intervalo dos candles:")
                                .AddChoices(new[] { "1m", "3m", "5m", "15m", "30m", "1h" }));
                        TradingConfig.RealDataInterval = newInterval;
                        TradingConfig.Save();
                        AnsiConsole.MarkupLine($"[green]✔ Intervalo configurado para {newInterval}![/]");
                        LoadHistoricalData();
                        Thread.Sleep(1000);
                        break;
                    case "5. Voltar":
                        configuring = false;
                        break;
                }
            }
        }
    }
}
