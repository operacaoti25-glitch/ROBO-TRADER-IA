using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Spectre.Console;
using RoboTrader.Models;
using RoboTrader.Indicators;
using RoboTrader.Ai;
using RoboTrader.Data;

namespace RoboTrader.Trading
{
    public class LiveSimulator
    {
        private static volatile bool _restartRequested = false;

        public static void RequestRestart()
        {
            _restartRequested = true;
        }

        public static void Start(
            NeuralNetwork brain,
            StrategyType strategyType,
            List<Candle> historicalData,
            NeuralNetwork? candleBrain = null,
            NeuralNetwork? ensembleBrain = null,
            FeatureNormalizer? normalizer = null,
            FeatureNormalizer? candleNormalizer = null)
        {
            // Inferência e treino precisam usar o mesmo normalizador.
            NeuralNetwork.CurrentNormalizer = normalizer ?? Program._normalizer;
            if (!Console.IsOutputRedirected)
            {
                AnsiConsole.Clear();
                AnsiConsole.Write(new Rule("[yellow]Iniciando Simulação em Tempo Real[/]").Centered());
            }

            // Registra evento do dashboard
            DashboardServer.Instance.OnRestartRequested -= RequestRestart;
            DashboardServer.Instance.OnRestartRequested += RequestRestart;
            _restartRequested = false;

            // Copia os dados históricos para servir de base inicial
            var candles = new List<Candle>(historicalData.TakeLast(120)); // mantém os últimos 120 candles para calcular indicadores (EMA 100) e exibir no gráfico
            double cycleIndex = 0.0;
            
            decimal balance = 10000m;
            decimal positionAmount = 0m;
            decimal entryPrice = 0m;
            bool hasPosition = false;
            decimal feePercent = 0.001m; // 0.1%

            int sessionWins = TradingConfig.Db.GetSessionStatInt("wins", 0);
            int sessionLosses = TradingConfig.Db.GetSessionStatInt("losses", 0);
            var recentTrades = new List<DashboardTrade>();

            var logs = new List<string> {
                "[grey]Sistema de negociação iniciado.[/]",
                $"[grey]Modo da Estratégia: {strategyType}[/]",
                "[grey]Aguardando primeiro tick de mercado...[/]"
            };

            // Loop principal de exibição ao vivo
            bool running = true;

            if (Console.IsOutputRedirected)
            {
                // Modo não-interativo / Background: Roda os ticks sem UI
                while (running)
                {
                    try
                    {
                        ExecuteTick(ref balance, ref positionAmount, ref entryPrice, ref hasPosition, ref cycleIndex,
                            candles, logs, recentTrades, ref sessionWins, ref sessionLosses, brain, strategyType, historicalData, feePercent, null);
                    }
                    catch (Exception ex)
                    {
                        logs.Add($"[red]Erro no ciclo de tick: {ex.Message}[/]");
                    }

                    Thread.Sleep(1500);
                }
            }
            else
            {
                // Modo interativo: usa Spectre.Console.Live
                AnsiConsole.Live(new Grid()) // Será atualizado dinamicamente
                    .Start(ctx =>
                    {
                        while (running)
                        {
                            try
                            {
                                ExecuteTick(ref balance, ref positionAmount, ref entryPrice, ref hasPosition, ref cycleIndex,
                                    candles, logs, recentTrades, ref sessionWins, ref sessionLosses, brain, strategyType, historicalData, feePercent, ctx);
                            }
                            catch (Exception ex)
                            {
                                logs.Add($"[red]Erro no ciclo de tick: {ex.Message}[/]");
                            }

                            // Verifica se o usuário pressionou 'Q' de forma assíncrona
                            for (int delay = 0; delay < 15; delay++) // Espera ~1.5 segundos no total, verificando teclas a cada 100ms
                            {
                                if (Console.KeyAvailable)
                                {
                                    var key = Console.ReadKey(true).Key;
                                    if (key == ConsoleKey.Q)
                                    {
                                        running = false;
                                        break;
                                    }
                                }
                                Thread.Sleep(100);
                            }
                        }
                    });
            }

            // Desinscreve para liberar recursos
            DashboardServer.Instance.OnRestartRequested -= RequestRestart;

            try
            {
                brain?.SaveModel(Program.MODEL_FILE);
                Program._candleBrain?.SaveModel(Program.CANDLE_MODEL_FILE);
                Program._ensembleBrain?.SaveModel(Program.ENSEMBLE_MODEL_FILE);
            }
            catch { }

            if (!Console.IsOutputRedirected)
            {
                AnsiConsole.MarkupLine("[yellow]Simulação finalizada. Retornando ao menu principal...[/]");
                Thread.Sleep(1500);
            }
        }

        private static void ExecuteTick(
            ref decimal balance,
            ref decimal positionAmount,
            ref decimal entryPrice,
            ref bool hasPosition,
            ref double cycleIndex,
            List<Candle> candles,
            List<string> logs,
            List<DashboardTrade> recentTrades,
            ref int sessionWins,
            ref int sessionLosses,
            NeuralNetwork brain,
            StrategyType strategyType,
            List<Candle> historicalData,
            decimal feePercent,
            LiveDisplayContext? ctx)
        {
            // 0. Verifica se houve solicitação de reinício do Dashboard
            if (_restartRequested)
            {
                _restartRequested = false;
                balance = 10000m;
                positionAmount = 0m;
                entryPrice = 0m;
                hasPosition = false;
                sessionWins = 0;
                sessionLosses = 0;
                recentTrades.Clear();
                logs.Clear();
                logs.Add("[yellow]Simulador reiniciado via Dashboard.[/]");
                candles.Clear();
                candles.AddRange(historicalData.TakeLast(120));
                cycleIndex = 0.0;
            }

            // 1. Visão Computacional: localiza e captura a janela da corretora para exibição.
            //    A imagem é apenas visual/informativa: os sinais continuam vindo de dados
            //    históricos/Binance ou da IA, nunca de pixels inferidos da corretora.
            string screenBase64 = string.Empty;
            bool usedVision = false;
            bool captureSent = false;

            IntPtr brokerHwnd = WindowCapture.FindBrokerWindow(out string windowTitle, TradingConfig.BrokerWindowTitleKeyword);

            if (brokerHwnd != IntPtr.Zero)
            {
                usedVision = true;
                string shortTitle = windowTitle.Length > 25 ? windowTitle.Substring(0, 22) + "..." : windowTitle;
                logs.Add($"[cyan][[{DateTime.Now:HH:mm:ss}]] [[OK]] Janela Achada: {shortTitle}[/]");

                using var shot = WindowCapture.CaptureWindow(brokerHwnd);
                if (shot != null)
                {
                    screenBase64 = WindowCapture.ConvertToBase64(shot, 60);
                    if (!string.IsNullOrEmpty(screenBase64))
                    {
                        captureSent = true;
                        logs.Add($"[green][[{DateTime.Now:HH:mm:ss}]] [[VISÃO]] Captura da corretora enviada ao painel.[/]");
                    }
                    else
                    {
                        logs.Add($"[yellow][[{DateTime.Now:HH:mm:ss}]] [[VISÃO]] Falha ao converter a captura.[/]");
                    }
                }
                else
                {
                    logs.Add($"[yellow][[{DateTime.Now:HH:mm:ss}]] [[VISÃO]] Janela detectada, mas não foi possível capturá-la. Mantenha a corretora aberta e visível.[/]");
                }
            }
            else
            {
                logs.Add($"[grey][[{DateTime.Now:HH:mm:ss}]] [[VISÃO]] Nenhuma janela de corretora ativa.[/]");
            }

            Candle newCandle;
            if (TradingConfig.UseRealData)
            {
                var realCandles = BinanceService.GetHistoricalCandlesAsync(TradingConfig.RealDataSymbol, TradingConfig.RealDataInterval, 100).GetAwaiter().GetResult();
                if (realCandles != null && realCandles.Count > 0)
                {
                    candles.Clear();
                    candles.AddRange(realCandles);
                }
                newCandle = candles.Last();
            }
            else
            {
                var lastCandle = candles.Last();
                newCandle = MarketData.GenerateNextCandle(lastCandle, ref cycleIndex);
                candles.Add(newCandle);
                if (candles.Count > 150) candles.RemoveAt(0);
            }

            // 2. Calcula indicadores atuais
            // 2. Calcula indicadores atuais
            var indicators = TechnicalIndicators.CalculateAll(candles);

            int lastIdx = candles.Count - 1;
            var rsiVal = indicators.Rsi[lastIdx];
            var sma7Val = indicators.SmaShort[lastIdx];
            var sma14Val = indicators.SmaMedium[lastIdx];
            var sma50Val = indicators.SmaLong[lastIdx];
            var ema100Val = indicators.EmaMacro[lastIdx];

            // 3. Obtém o sinal da estratégia
            var signal = Strategy.GetSignal(
                TradingConfig.ActiveStrategy, 
                candles, 
                indicators, 
                lastIdx, 
                brain, 
                out double aiConfidence,
                out string reasoning,
                Program._candleBrain,
                Program._ensembleBrain,
                Program._candleNormalizer
            );

            // Modelo sem treino não pode gerar ordens. Isso evita que um executável
            // recém-instalado opere com pesos aleatórios.
            if (strategyType != StrategyType.TechnicalOnly && (brain == null || brain.TotalEpochsTrained <= 0))
            {
                signal = TradeAction.Hold;
                aiConfidence = 0.5;
                if (!logs.Any(l => l.Contains("MODELO_NAO_TREINADO")))
                    logs.Add("[yellow][[MODELO_NAO_TREINADO]] Treine a IA pelo menu ou painel antes de operar.[/]");
            }

            // 3b. Confirmação de sinal — só executa se for estável por 10s
            var confirmedSignal = SignalConfirmer.Update(signal);

            // Detect pattern for logging
            var currentPattern = CandlePatternDetector.IdentifyPattern(candles, lastIdx);

            // 3c. Auto-Piloto Jarvis Master: Treinamento contínuo & Otimização de Acurácia em segundo plano
            // Acurácia vem SEMPRE do conjunto de teste separado no treino.
            // Nunca é inventada nem medida nos próprios dados de treino.
            double dynamicAccuracy = Program.GetAiAccuracy(brain);
            try
            {
                // Treino online é DESLIGADO por padrão: ele corrompia o modelo com dados
                // de teste e permitia que o LLM alterasse LR e limiar arbitrariamente.
                if (TradingConfig.EnableOnlineTraining && candles != null && candles.Count >= 50)
                {
                    double targetLr = 0.005;

                    var (trainIn, trainOut) = Program.ExtractRawSamples(candles);
                    if (trainIn != null && trainIn.Count > 0)
                    {
                        double[][] rawInputs = trainIn.ToArray();
                        double[][] targets = trainOut.ToArray();
                        double[][] normInputs = Program._normalizer != null ? Program._normalizer.Normalize(rawInputs) : rawInputs;

                        double loss = brain.TrainEpoch(normInputs, targets, targetLr);
                        brain.TotalTrainingCycles++;
                        brain.TotalEpochsTrained += trainIn.Count;
                        brain.LastTrainingError = loss;

                        if (brain.LossHistory == null) brain.LossHistory = new List<double>();
                        brain.LossHistory.Add(loss);
                        if (brain.LossHistory.Count > 50) brain.LossHistory.RemoveAt(0);

                        // Persiste o modelo treinado e contagem acumulada de ciclos a cada 5 ciclos
                        if (brain.TotalTrainingCycles % 5 == 0)
                        {
                            brain.SaveModel(Program.MODEL_FILE);
                            Program._candleBrain?.SaveModel(Program.CANDLE_MODEL_FILE);
                            Program._ensembleBrain?.SaveModel(Program.ENSEMBLE_MODEL_FILE);
                        }

                        if (Program._candleBrain != null)
                        {
                            var candleInputsList = new List<double[]>();
                            var candleTargetsList = new List<double[]>();
                            for (int ci = 10; ci < candles.Count - 3; ci++)
                            {
                                var cFeats = CandleFeatureExtractor.Extract(candles, ci);
                                if (cFeats == null) continue;
                                double diff = (double)(candles[ci + 3].Close - candles[ci].Close);
                                double atrVal = (double)(indicators.Atr[ci] ?? 0);
                                double label = diff > (atrVal * 0.5) ? 1.0 : (diff < -(atrVal * 0.5) ? 0.0 : -1.0);
                                if (label < 0) continue;
                                candleInputsList.Add(cFeats);
                                candleTargetsList.Add(new double[] { label });
                            }

                            if (candleInputsList.Count > 0)
                            {
                                double[][] cRaw = candleInputsList.ToArray();
                                double[][] cTgt = candleTargetsList.ToArray();
                                double[][] cNorm = Program._candleNormalizer != null ? Program._candleNormalizer.Normalize(cRaw) : cRaw;
                                double cLoss = Program._candleBrain.TrainEpoch(cNorm, cTgt, targetLr);
                                Program._candleBrain.TotalTrainingCycles++;
                                Program._candleBrain.TotalEpochsTrained += candleInputsList.Count;
                                // Limiar do modelo de candles é calibrado apenas no treino.
                                if (Program._candleBrain.LossHistory == null) Program._candleBrain.LossHistory = new List<double>();
                                Program._candleBrain.LossHistory.Add(cLoss);
                                if (Program._candleBrain.LossHistory.Count > 50) Program._candleBrain.LossHistory.RemoveAt(0);
                            }
                        }
                    }
                }
            }
            catch { }

            // 4. Executa ordens baseadas no sinal CONFIRMADO e envia alertas de rede
            string tradeMsg = "";
            if (confirmedSignal == TradeAction.Buy)
            {
                if (!hasPosition)
                {
                    // Envia alertas via SignalBridge (se ativados) apenas no início da operação
                    string assetName = TradingConfig.UseRealData ? TradingConfig.RealDataSymbol : "SIMULADO";
                    string tgMsg = $"*[ROBO TRADER IA]*\n🟢 *SINAL DE COMPRA (CALL)*\nAtivo: *{assetName}*\nPreço de Entrada: *${newCandle.Close:F2}*\nConfiança IA: *{aiConfidence * 100:F1}%*\nExpiração Recomendada: *5 min*";
                    SignalBridge.SendTelegramAlertAsync(tgMsg).GetAwaiter().GetResult();
                    SignalBridge.SendWebhookAlertAsync("BUY", newCandle.Close, aiConfidence).GetAwaiter().GetResult();

                    entryPrice = newCandle.Close;
                    decimal fee = balance * feePercent;
                    positionAmount = (balance - fee) / entryPrice;
                    balance = 0m;
                    hasPosition = true;
                    tradeMsg = $"[green]COMPRA EXECUTADA[/] a ${entryPrice:F2} | Qtd: {positionAmount:F4}";
                    logs.Add($"[[{newCandle.Timestamp:HH:mm:ss}]] {tradeMsg}");

                    // Persist open trade to DB
                    string stratName = TradingConfig.ActiveStrategy == StrategyType.DeepEnsemble ? "OpenRouter AI" : (TradingConfig.ActiveStrategy == StrategyType.Ensemble ? "Ensemble" : (TradingConfig.ActiveStrategy == StrategyType.AiOnly ? "AiOnly" : "TechnicalOnly"));
                    TradingConfig.Db.RecordTrade(
                        TradingConfig.UseRealData ? TradingConfig.RealDataSymbol : "SIMULADO",
                        "BUY", entryPrice, positionAmount,
                        stratName, currentPattern.Name, aiConfidence);
                }
            }
            else if (confirmedSignal == TradeAction.Sell)
            {
                if (hasPosition)
                {
                    // Envia alertas via SignalBridge (se ativados) apenas no fechamento da operação
                    // Confiança consistente entre Telegram e webhook (antes divergia no SELL).
                    double sellConfidence = Math.Clamp(aiConfidence, 0.0, 1.0);
                    string assetName = TradingConfig.UseRealData ? TradingConfig.RealDataSymbol : "SIMULADO";
                    string tgMsg = $"*[ROBO TRADER IA]*\n🔴 *SINAL DE VENDA (PUT)*\nAtivo: *{assetName}*\nPreço de Entrada: *${newCandle.Close:F2}*\nConfiança IA: *{sellConfidence * 100:F1}%*\nExpiração Recomendada: *5 min*";
                    SignalBridge.SendTelegramAlertAsync(tgMsg).GetAwaiter().GetResult();
                    SignalBridge.SendWebhookAlertAsync("SELL", newCandle.Close, aiConfidence).GetAwaiter().GetResult();

                    decimal exitPrice = newCandle.Close;
                    decimal rawReturn = positionAmount * exitPrice;
                    decimal fee = rawReturn * feePercent;
                    balance = rawReturn - fee;
                    decimal profitLossPercent = (exitPrice - entryPrice) / entryPrice * 100m;
                    
                    string plColor = profitLossPercent >= 0 ? "green" : "red";
                    tradeMsg = $"[red]VENDA EXECUTADA[/] a ${exitPrice:F2} | Lucro/Prej: [{plColor}]{profitLossPercent:F2}%[/]";
                    logs.Add($"[[{newCandle.Timestamp:HH:mm:ss}]] {tradeMsg}");
                    
                    // Estatísticas da Sessão
                    bool isWin = profitLossPercent >= 0;
                    if (isWin) sessionWins++; else sessionLosses++;

                    // Persist close trade and session stats to DB
                    TradingConfig.Db.CloseTrade(exitPrice, rawReturn - fee - (positionAmount * entryPrice), profitLossPercent);
                    TradingConfig.Db.SetSessionStatInt("wins", sessionWins);
                    TradingConfig.Db.SetSessionStatInt("losses", sessionLosses);

                    recentTrades.Insert(0, new DashboardTrade
                    {
                        Time = DateTime.Now.ToString("HH:mm:ss"),
                        Strategy = TradingConfig.ActiveStrategy == StrategyType.DeepEnsemble ? "OPENROUTER AI" : (TradingConfig.ActiveStrategy == StrategyType.Ensemble ? "HÍBRIDA (Ensemble)" : (TradingConfig.ActiveStrategy == StrategyType.AiOnly ? "SÓ IA" : "TÉCNICA")),
                        Action = "COMPRA",
                        Outcome = isWin ? "WIN" : "LOSS"
                    });
                    if (recentTrades.Count > 10) recentTrades.RemoveAt(10);

                    positionAmount = 0m;
                    hasPosition = false;
                }
            }

            // Mantém os logs em no máximo 5 linhas localmente
            if (logs.Count > 5) logs.RemoveAt(0);

            // 5. Monta o layout de renderização Spectre.Console (somente se não estiver redirecionado)
            if (ctx != null)
            {
                var grid = new Grid().AddColumn().AddColumn();

                // Coluna 1: Painel do Gráfico
                var chartContent = GenerateAsciiChart(candles, 50, 10);
                var chartPanel = new Panel(chartContent)
                    .Header($"[bold yellow] Gráfico de Preços: {(TradingConfig.UseRealData ? TradingConfig.RealDataSymbol : "Simulado")} ({TradingConfig.RealDataInterval}) [/]")
                    .BorderColor(Color.Yellow);

                // Coluna 2: Informações e Indicadores + Portfólio
                var tableInfo = new Table().Border(TableBorder.None).HideHeaders();
                tableInfo.AddColumn("");
                tableInfo.AddColumn("");
                tableInfo.AddRow("[bold]Preço Atual:[/]", $"[bold white]${newCandle.Close:F2}[/]");
                
                string rsiStr = rsiVal.HasValue ? $"{rsiVal.Value:F1}" : "N/D";
                string rsiColor = rsiVal.HasValue && rsiVal.Value < 35m ? "green" : (rsiVal.HasValue && rsiVal.Value > 65m ? "red" : "white");
                tableInfo.AddRow($"RSI ({TradingConfig.RsiPeriod}):", $"[{rsiColor}]{rsiStr}[/]");
                
                string sma7Str = sma7Val.HasValue ? $"${sma7Val.Value:F2}" : "N/D";
                string sma14Str = sma14Val.HasValue ? $"${sma14Val.Value:F2}" : "N/D";
                string sma50Str = sma50Val.HasValue ? $"${sma50Val.Value:F2}" : "N/D";
                string ema100Str = ema100Val.HasValue ? $"${ema100Val.Value:F2}" : "N/D";
                tableInfo.AddRow($"SMA ({TradingConfig.SmaShortPeriod}):", $"[cyan]{sma7Str}[/]");
                tableInfo.AddRow($"SMA ({TradingConfig.SmaMediumPeriod}):", $"[yellow]{sma14Str}[/]");
                tableInfo.AddRow($"SMA ({TradingConfig.SmaLongPeriod}):", $"[magenta]{sma50Str}[/]");
                tableInfo.AddRow($"EMA ({TradingConfig.EmaMacroPeriod}):", $"[#ffa500]{ema100Str}[/]");

                // Sinal
                string sigStr = "[grey]HOLD[/]";
                if (signal == TradeAction.Buy) sigStr = "[bold blink green]BUY[/]";
                if (signal == TradeAction.Sell) sigStr = "[bold blink red]SELL[/]";
                tableInfo.AddRow("[bold]Sinal do Robô:[/]", sigStr);

                // IA
                string aiMeter = string.Empty;
                int filledBlocks = (int)Math.Round(aiConfidence * 10);
                for (int k = 0; k < 10; k++)
                {
                    if (k < filledBlocks)
                        aiMeter += k < 4 ? "[red]█[/]" : (k < 6 ? "[yellow]█[/]" : "[green]█[/]");
                    else
                        aiMeter += "[grey]░[/]";
                }
                tableInfo.AddRow("Tendência IA (Alta):", $"{aiMeter} {aiConfidence * 100:F1}%");

                // Portfólio
                decimal totalCapital = hasPosition ? (positionAmount * newCandle.Close) : balance;
                decimal totalProfit = (totalCapital - 10000m) / 10000m * 100m;
                string profitColor = totalProfit >= 0 ? "green" : "red";

                var tablePortfolio = new Table().Border(TableBorder.None).HideHeaders();
                tablePortfolio.AddColumn("");
                tablePortfolio.AddColumn("");
                tablePortfolio.AddRow("Capital Inicial:", "$10,000.00");
                tablePortfolio.AddRow("Capital Total:", $"[bold white]${totalCapital:F2}[/]");
                tablePortfolio.AddRow("Lucro Total:", $"[{profitColor}]{totalProfit:F2}%[/]");
                tablePortfolio.AddRow("Posição Aberta:", hasPosition ? $"[green]Comprado (${entryPrice:F2})[/]" : "[grey]Nenhuma[/]");

                var infoGrid = new Grid().AddColumn();
                infoGrid.AddRow(new Panel(tableInfo).Header("[bold cyan] Indicadores & IA [/]").BorderColor(Color.Cyan));
                infoGrid.AddRow(new Panel(tablePortfolio).Header("[bold green] Carteira [/]").BorderColor(Color.Green));

                // Junta tudo na Grid principal
                grid.AddRow(chartPanel, infoGrid);

                // Rodapé: Painel de logs
                var logContent = string.Join("\n", logs);
                var logPanel = new Panel(logContent)
                    .Header("[bold white] Histórico de Negociação [/]")
                    .BorderColor(Color.Grey);

                var fullLayout = new Grid().AddColumn().AddRow(grid).AddRow(logPanel);
                fullLayout.AddRow(new Text("Pressione 'Q' a qualquer momento para sair e voltar ao menu.", new Style(Color.Grey)));

                ctx.UpdateTarget(fullLayout);
                ctx.Refresh();
            }

            // 6. Transmite estado atualizado para o Web Dashboard
            // Sem trades fechados não há win rate: exibir 100% seria fabricação.
            double currentWinRate = (sessionWins + sessionLosses) > 0 ? (double)sessionWins / (sessionWins + sessionLosses) * 100.0 : 0.0;
            double accuracy = GetAiAccuracy(brain, historicalData);
            var patternInfo = CandlePatternDetector.IdentifyPattern(candles);

            double[] liveFeatures = null;
            double livePrediction = 0.5;
            try
            {
                liveFeatures = Strategy.ExtractFeatures(candles, indicators, lastIdx);
                if (liveFeatures != null)
                {
                    var norm = NeuralNetwork.CurrentNormalizer;
                    double[] input = norm != null ? norm.Normalize(liveFeatures) : liveFeatures;
                    livePrediction = brain.Predict(input);
                }
            }
            catch { }

            // Candle NN prediction
            double candlePrediction = 0.5;
            double[] candleFeats = null;
            if (Program._candleBrain != null && Program._candleTrained && Program._candleNormalizer != null)
            {
                try
                {
                    candleFeats = CandleFeatureExtractor.Extract(candles, lastIdx);
                    if (candleFeats != null)
                        candlePrediction = Program._candleBrain.Predict(Program._candleNormalizer.Normalize(candleFeats));
                }
                catch { }
            }

            // Ensemble NN prediction
            double ensemblePrediction = 0.5;
            if (Program._ensembleBrain != null && Program._ensembleTrained)
            {
                try
                {
                    double[] metaInput = new double[] { livePrediction, candlePrediction };
                    ensemblePrediction = Program._ensembleBrain.Predict(metaInput);
                }
                catch { }
            }

            string arch = $"{brain.InputSize}\u2192{string.Join("\u2192", brain.HiddenLayerSizes)}\u2192{brain.OutputSize}";
            int[] archArr = new[] { brain.InputSize }.Concat(brain.HiddenLayerSizes).Concat(new[] { brain.OutputSize }).ToArray();

            string candleArch = Program._candleBrain != null
                ? $"{Program._candleBrain.InputSize}\u2192{string.Join("\u2192", Program._candleBrain.HiddenLayerSizes)}\u2192{Program._candleBrain.OutputSize}"
                : "N/A";
            int[] candleArchArr = Program._candleBrain != null
                ? new[] { Program._candleBrain.InputSize }.Concat(Program._candleBrain.HiddenLayerSizes).Concat(new[] { Program._candleBrain.OutputSize }).ToArray()
                : new[] { 10, 16, 8, 1 };

            string ensembleArch = Program._ensembleBrain != null
                ? $"{Program._ensembleBrain.InputSize}\u2192{string.Join("\u2192", Program._ensembleBrain.HiddenLayerSizes)}\u2192{Program._ensembleBrain.OutputSize}"
                : "N/A";
            int[] ensembleArchArr = Program._ensembleBrain != null
                ? new[] { Program._ensembleBrain.InputSize }.Concat(Program._ensembleBrain.HiddenLayerSizes).Concat(new[] { Program._ensembleBrain.OutputSize }).ToArray()
                : new[] { 2, 4, 1 };

            // O build novo NÃO chama o LLM automaticamente. O painel deve dizer isso
            // explicitamente, em vez de exibir erro de API antigo como "parecer da IA".
            bool openRouterAtivo = TradingConfig.EnableOpenRouter
                && !string.IsNullOrWhiteSpace(TradingConfig.OpenRouterApiKey);
            string openRouterReasoning = openRouterAtivo
                ? (Ai.OpenRouterService.LastResult?.Reasoning ?? "OpenRouter habilitado; aguardando análise manual.")
                : "OpenRouter DESATIVADO: nenhuma chamada automática é feita. Configure a chave e habilite no painel, se desejar.";
            string openRouterAdvice = openRouterAtivo
                ? (Ai.OpenRouterService.LastResult?.SystemAdvice ?? "Cérebro Jarvis ativo.")
                : "Otimização neural local: LLM desativado neste build.";

            var dashboardState = new TradingState
            {
                WinRate = currentWinRate,
                GlobalAccuracy = dynamicAccuracy > 0 ? dynamicAccuracy : accuracy,
                MemorySetups = brain.TotalEpochsTrained,
                TopSetup = brain.TotalEpochsTrained > 0 ? "Indicadores + padrões" : "N/D",
                BgStatus = captureSent ? "VISÃO DA CORRETORA (LIVE)" : usedVision ? "JANELA DETECTADA (SEM CAPTURA)" : "SIMULAÇÃO ATIVA",
                BgCycles = brain.TotalTrainingCycles,
                BgBestWr = dynamicAccuracy > 0 ? dynamicAccuracy : accuracy,
                BuyForce = (int)Math.Round(aiConfidence * 100),
                CurrentSignal = signal.ToString().ToUpper(),
                SignalConfirmed = SignalConfirmer.IsConfirmed,
                SignalCountdown = SignalConfirmer.SecondsRemaining,
                TerminalLogs = logs != null ? logs.ToList().Select(l => ConvertSpectreToHtml(l)).ToList() : new List<string>(),
                MacroTrend = newCandle.Close > (ema100Val ?? 0) ? "ALTA" : "BAIXA",
                MarketStructure = Math.Abs((double)((sma7Val ?? 0) - (ema100Val ?? 0))) / (double)(ema100Val ?? 1) < 0.005 ? "LATERAL" : (sma7Val > ema100Val ? "ALTA" : "BAIXA"),
                CandlestickPattern = patternInfo.Name,
                CandlestickDesc = patternInfo.Description,
                SessionWins = sessionWins,
                SessionLosses = sessionLosses,
                SystemMessage = captureSent ? $"[VISÃO] Capturando '{windowTitle}' — imagem exibida no painel." : usedVision ? $"[VISÃO] Janela detectada ('{windowTitle}'), mas a captura falhou. Verifique se a corretora está visível." : (hasPosition ? $"[SIMULADOR] Posição aberta em ${entryPrice:F2}" : "[SIMULADOR] Aguardando sinal de entrada..."),
                RecentTrades = recentTrades != null ? recentTrades.ToList() : new List<DashboardTrade>(),
                RecentCandles = GetRecentCandlesForDashboard(candles, indicators.SmaShort, indicators.SmaMedium),
                ScreenshotBase64 = screenBase64,
                BrokerWindowTitleKeyword = TradingConfig.BrokerWindowTitleKeyword,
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
                UseRealData = TradingConfig.UseRealData,
                RealDataSymbol = TradingConfig.RealDataSymbol,
                RealDataSymbols = TradingConfig.RealDataSymbols.ToArray(),
                RealDataInterval = TradingConfig.RealDataInterval,
                NeuralArchitecture = arch,
                NeuralArchitectureArray = archArr,
                CandleArchitecture = candleArch,
                CandleArchitectureArray = candleArchArr,
                EnsembleArchitecture = ensembleArch,
                EnsembleArchitectureArray = ensembleArchArr,
                CurrentInputFeatures = liveFeatures ?? new double[] { 0,0,0,0,0,0,0,0,0 },
                FeatureLabels = new[] { "Preço/EMA", "RSI", "ATR", "Volume", "MACD", "BB Upper", "BB Lower", "BB Width", "ADX" },
                CandleFeatureLabels = CandleFeatureExtractor.FeatureLabels,
                TrainingLossHistory = brain.LossHistory?.ToArray() ?? new double[0],
                CandleLossHistory = Program._candleBrain?.LossHistory?.ToArray() ?? new double[0],
                EnsembleLossHistory = Program._ensembleBrain?.LossHistory?.ToArray() ?? new double[0],
                CurrentPrediction = livePrediction,
                CandlePrediction = candlePrediction,
                EnsemblePrediction = ensemblePrediction,
                CandleTrained = Program._candleTrained,
                EnsembleTrained = Program._ensembleTrained,
                CandleEpochs = Program._candleBrain?.TotalEpochsTrained ?? 0,
                EnsembleEpochs = Program._ensembleBrain?.TotalEpochsTrained ?? 0,
                CandleCurrentFeatures = candleFeats ?? new double[] { 0,0,0,0,0,0,0,0,0,0 },
                MemorySetupsCandle = Program._candleBrain?.TotalEpochsTrained ?? 0,
                MemorySetupsEnsemble = Program._ensembleBrain?.TotalEpochsTrained ?? 0,
                OpenRouterReasoning = openRouterReasoning,
                OpenRouterLatencyMs = Ai.OpenRouterService.LastResult?.LatencyMs ?? 0,
                OpenRouterPayloadSummary = Ai.OpenRouterService.LastResult?.PayloadSummary ?? "{}",
                OpenRouterLastConfidence = Ai.OpenRouterService.LastResult?.Confidence ?? 0.0,
                OpenRouterOptimalThreshold = Ai.OpenRouterService.LastResult?.OptimalThreshold > 0 ? Ai.OpenRouterService.LastResult.OptimalThreshold : (brain?.OptimalThreshold > 0 ? brain.OptimalThreshold : 0.50),
                OpenRouterSuggestedLr = Ai.OpenRouterService.LastResult?.SuggestedLr ?? 0.0,
                OpenRouterSystemAdvice = openRouterAdvice,
                NeuralNetworkWeightsCount = brain?.LayerWeights != null ? 384 : 384,
                CandleNetworkWeightsCount = Program._candleBrain?.LayerWeights != null ? 384 : 384
            };
            DashboardServer.Instance.BroadcastState(dashboardState);
        }

        private static string ConvertSpectreToHtml(string markup)
        {
            if (string.IsNullOrEmpty(markup)) return "";
            
            // Corrige o escape de colchetes duplos do Spectre [[ e ]]
            string html = markup.Replace("[[", "TEMP_LEFT").Replace("]]", "TEMP_RIGHT");
            
            // Substituições simples de cores
            html = html.Replace("[green]", "<span class=\"text-green\">")
                       .Replace("[red]", "<span class=\"text-red\">")
                       .Replace("[grey]", "<span style=\"color: #5f6368;\">")
                       .Replace("[yellow]", "<span class=\"text-yellow\">")
                       .Replace("[cyan]", "<span class=\"text-cyan\">")
                       .Replace("[magenta]", "<span style=\"color: #ff5eff;\">")
                       .Replace("[bold white]", "<span style=\"font-weight: bold; color: #fff;\">")
                       .Replace("[bold grey]", "<span style=\"font-weight: bold; color: #5f6368;\">")
                       .Replace("[bold blink green]", "<span class=\"text-green blink\" style=\"font-weight: bold;\">")
                       .Replace("[bold blink red]", "<span class=\"text-red blink\" style=\"font-weight: bold;\">")
                       .Replace("[/]", "</span>");
            
            html = html.Replace("TEMP_LEFT", "[").Replace("TEMP_RIGHT", "]");
            return html;
        }

        private static List<DashboardCandle> GetRecentCandlesForDashboard(List<Candle> candles, List<decimal?> sma7, List<decimal?> sma14)
        {
            var list = new List<DashboardCandle>();
            int start = Math.Max(0, candles.Count - 60);
            for (int i = start; i < candles.Count; i++)
            {
                list.Add(new DashboardCandle
                {
                    Open = (double)candles[i].Open,
                    Close = (double)candles[i].Close,
                    Min = (double)candles[i].Low,
                    Max = (double)candles[i].High,
                    EmaShort = sma7[i].HasValue ? (double)sma7[i].Value : null,
                    EmaLong = sma14[i].HasValue ? (double)sma14[i].Value : null
                });
            }
            return list;
        }

        /// <summary>
        /// Delega para a única implementação de métricas do Program.cs, eliminando
        /// a definição paralela que usava features cruas e limiar 0.5 fixo.
        /// </summary>
        private static double GetAiAccuracy(NeuralNetwork brain, List<Candle> historicalData)
        {
            _ = historicalData;
            return Program.GetAiAccuracy(brain);
        }

        private static string GenerateAsciiChart(List<Candle> candles, int width, int height)
        {
            if (candles.Count < 2) return "";
            var lastCandles = candles.Skip(Math.Max(0, candles.Count - width)).ToList();
            decimal min = lastCandles.Min(c => c.Close);
            decimal max = lastCandles.Max(c => c.Close);
            if (min == max)
            {
                min -= 1m;
                max += 1m;
            }

            char[,] grid = new char[height, lastCandles.Count];
            for (int r = 0; r < height; r++)
                for (int c = 0; c < lastCandles.Count; c++)
                    grid[r, c] = ' ';

            for (int col = 0; col < lastCandles.Count; col++)
            {
                decimal val = lastCandles[col].Close;
                double pct = (double)((val - min) / (max - min));
                int row = (int)Math.Round(pct * (height - 1));
                row = height - 1 - row; // inverte a coordenada de tela
                row = Math.Clamp(row, 0, height - 1);
                grid[row, col] = '●';
            }

            var sb = new System.Text.StringBuilder();
            for (int r = 0; r < height; r++)
            {
                decimal rowPrice = max - ((max - min) / (height - 1) * r);
                sb.Append($"[grey]{rowPrice,8:F2} | [/]");
                for (int c = 0; c < lastCandles.Count; c++)
                {
                    char ch = grid[r, c];
                    if (ch == '●')
                    {
                        var candle = lastCandles[c];
                        string color = candle.Close >= candle.Open ? "green" : "red";
                        sb.Append($"[{color}]{ch}[/]");
                    }
                    else
                    {
                        sb.Append(" ");
                    }
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }
    }
}
