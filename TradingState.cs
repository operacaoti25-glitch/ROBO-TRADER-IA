using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace RoboTrader.Models
{
    public class TradingState
    {
        [JsonPropertyName("WinRate")]
        public double WinRate { get; set; } = 100.0;

        [JsonPropertyName("GlobalAccuracy")]
        public double GlobalAccuracy { get; set; } = 0.0;

        [JsonPropertyName("MemorySetups")]
        public int MemorySetups { get; set; } = 0;

        [JsonPropertyName("TopSetup")]
        public string TopSetup { get; set; } = "RSI/EMA Cross";

        [JsonPropertyName("BgStatus")]
        public string BgStatus { get; set; } = "AGUARDANDO";

        [JsonPropertyName("BgCycles")]
        public int BgCycles { get; set; } = 0;

        [JsonPropertyName("BgBestWr")]
        public double BgBestWr { get; set; } = 0.0;

        [JsonPropertyName("BuyForce")]
        public int BuyForce { get; set; } = 50;

        [JsonPropertyName("CurrentSignal")]
        public string CurrentSignal { get; set; } = "HOLD";

        [JsonPropertyName("SignalConfirmed")]
        public bool SignalConfirmed { get; set; } = false;

        [JsonPropertyName("SignalCountdown")]
        public int SignalCountdown { get; set; } = 0;

        [JsonPropertyName("TerminalLogs")]
        public List<string> TerminalLogs { get; set; } = new List<string>();

        [JsonPropertyName("MacroTrend")]
        public string MacroTrend { get; set; } = "LATERAL";

        [JsonPropertyName("MarketStructure")]
        public string MarketStructure { get; set; } = "LATERAL";

        [JsonPropertyName("CandlestickPattern")]
        public string CandlestickPattern { get; set; } = "PADRÃO NÃO IDENTIFICADO";

        [JsonPropertyName("CandlestickDesc")]
        public string CandlestickDesc { get; set; } = "Análise técnica padrão.";

        [JsonPropertyName("SessionWins")]
        public int SessionWins { get; set; } = 0;

        [JsonPropertyName("SessionLosses")]
        public int SessionLosses { get; set; } = 0;

        [JsonPropertyName("SystemMessage")]
        public string SystemMessage { get; set; } = "[SISTEMA] Aguardando sinal de entrada...";

        [JsonPropertyName("RecentTrades")]
        public List<DashboardTrade> RecentTrades { get; set; } = new List<DashboardTrade>();

        [JsonPropertyName("RecentCandles")]
        public List<DashboardCandle> RecentCandles { get; set; } = new List<DashboardCandle>();

        [JsonPropertyName("ScreenshotBase64")]
        public string ScreenshotBase64 { get; set; } = string.Empty;

        [JsonPropertyName("StrategyType")]
        public string StrategyType { get; set; } = "Ensemble";

        [JsonPropertyName("RsiPeriod")]
        public int RsiPeriod { get; set; } = 14;

        [JsonPropertyName("SmaShortPeriod")]
        public int SmaShortPeriod { get; set; } = 7;

        [JsonPropertyName("SmaMediumPeriod")]
        public int SmaMediumPeriod { get; set; } = 14;

        [JsonPropertyName("SmaLongPeriod")]
        public int SmaLongPeriod { get; set; } = 50;

        [JsonPropertyName("EmaMacroPeriod")]
        public int EmaMacroPeriod { get; set; } = 100;

        [JsonPropertyName("TelegramBotToken")]
        [JsonIgnore] // Credenciais nunca são serializadas para o painel.
        public string TelegramBotToken { get; set; } = "";

        [JsonPropertyName("TelegramChatId")]
        [JsonIgnore]
        public string TelegramChatId { get; set; } = "";

        [JsonPropertyName("WebhookUrl")]
        [JsonIgnore]
        public string WebhookUrl { get; set; } = "";

        [JsonPropertyName("EnableTelegram")]
        public bool EnableTelegram { get; set; } = false;

        [JsonPropertyName("EnableWebhook")]
        public bool EnableWebhook { get; set; } = false;

        [JsonPropertyName("OpenRouterApiKey")]
        [JsonIgnore]
        public string OpenRouterApiKey { get; set; } = "";

        [JsonPropertyName("OpenRouterModel")]
        public string OpenRouterModel { get; set; } = "openrouter/free";

        [JsonPropertyName("EnableOpenRouter")]
        public bool EnableOpenRouter { get; set; } = false;

        [JsonPropertyName("OpenRouterReasoning")]
        public string OpenRouterReasoning { get; set; } = "OpenRouter desativado: nenhuma chamada automática é feita.";

        [JsonPropertyName("OpenRouterLatencyMs")]
        public long OpenRouterLatencyMs { get; set; } = 0;

        [JsonPropertyName("OpenRouterPayloadSummary")]
        public string OpenRouterPayloadSummary { get; set; } = "";

        [JsonPropertyName("OpenRouterLastConfidence")]
        public double OpenRouterLastConfidence { get; set; } = 0.0;

        [JsonPropertyName("OpenRouterOptimalThreshold")]
        public double OpenRouterOptimalThreshold { get; set; } = 0.50;

        [JsonPropertyName("OpenRouterSuggestedLr")]
        public double OpenRouterSuggestedLr { get; set; } = 0.0;

        [JsonPropertyName("OpenRouterSystemAdvice")]
        public string OpenRouterSystemAdvice { get; set; } = "Otimização neural local: LLM desativado neste build.";

        [JsonPropertyName("NeuralNetworkWeightsCount")]
        public int NeuralNetworkWeightsCount { get; set; } = 384;

        [JsonPropertyName("CandleNetworkWeightsCount")]
        public int CandleNetworkWeightsCount { get; set; } = 384;

        [JsonPropertyName("UseRealData")]
        public bool UseRealData { get; set; } = false;

        [JsonPropertyName("RealDataSymbol")]
        public string RealDataSymbol { get; set; } = "BTCUSDT";

        [JsonPropertyName("RealDataSymbols")]
        public string[] RealDataSymbols { get; set; } = new[] { "BTCUSDT", "ETHUSDT", "SOLUSDT", "DOGEUSDT", "ADAUSDT" };

        [JsonPropertyName("RealDataInterval")]
        public string RealDataInterval { get; set; } = "5m";

        [JsonPropertyName("BrokerWindowTitleKeyword")]
        public string BrokerWindowTitleKeyword { get; set; } = "binarium";

        [JsonPropertyName("TrainingDataSource")]
        public string TrainingDataSource { get; set; } = "Binance";

        [JsonPropertyName("ValidationDataSource")]
        public string ValidationDataSource { get; set; } = "Binance";

        [JsonPropertyName("DukascopyCsvPath")]
        public string DukascopyCsvPath { get; set; } = "";

        [JsonPropertyName("AiAccuracy")]
        public double AiAccuracy { get; set; } = 0.0;

        [JsonPropertyName("AiPrecision")]
        public double AiPrecision { get; set; } = 0.0;

        [JsonPropertyName("AiRecall")]
        public double AiRecall { get; set; } = 0.0;

        [JsonPropertyName("AiF1Score")]
        public double AiF1Score { get; set; } = 0.0;

        [JsonPropertyName("AiTP")]
        public int AiTP { get; set; } = 0;

        [JsonPropertyName("AiFP")]
        public int AiFP { get; set; } = 0;

        [JsonPropertyName("AiTN")]
        public int AiTN { get; set; } = 0;

        [JsonPropertyName("AiFN")]
        public int AiFN { get; set; } = 0;

        [JsonPropertyName("AiTotalTests")]
        public int AiTotalTests { get; set; } = 0;

        [JsonPropertyName("BacktestResults")]
        public List<BacktestSummaryDto> BacktestResults { get; set; } = new List<BacktestSummaryDto>();

        [JsonPropertyName("NeuralArchitecture")]
        public string NeuralArchitecture { get; set; } = "N/A";

        [JsonPropertyName("NeuralArchitectureArray")]
        public int[] NeuralArchitectureArray { get; set; } = new int[0];

        [JsonPropertyName("CandleArchitecture")]
        public string CandleArchitecture { get; set; } = "N/A";

        [JsonPropertyName("CandleArchitectureArray")]
        public int[] CandleArchitectureArray { get; set; } = new int[0];

        [JsonPropertyName("EnsembleArchitecture")]
        public string EnsembleArchitecture { get; set; } = "N/A";

        [JsonPropertyName("EnsembleArchitectureArray")]
        public int[] EnsembleArchitectureArray { get; set; } = new int[0];

        [JsonPropertyName("CurrentInputFeatures")]
        public double[] CurrentInputFeatures { get; set; } = new double[0];

        [JsonPropertyName("FeatureLabels")]
        public string[] FeatureLabels { get; set; } = new string[0];

        [JsonPropertyName("TrainingLossHistory")]
        public double[] TrainingLossHistory { get; set; } = new double[0];

        [JsonPropertyName("CurrentPrediction")]
        public double CurrentPrediction { get; set; } = 0.5;

        [JsonPropertyName("CandleFeatureLabels")]
        public string[] CandleFeatureLabels { get; set; } = new string[0];

        [JsonPropertyName("CandlePrediction")]
        public double CandlePrediction { get; set; } = 0.5;

        [JsonPropertyName("EnsemblePrediction")]
        public double EnsemblePrediction { get; set; } = 0.5;

        [JsonPropertyName("CandleTrained")]
        public bool CandleTrained { get; set; } = false;

        [JsonPropertyName("EnsembleTrained")]
        public bool EnsembleTrained { get; set; } = false;

        [JsonPropertyName("CandleLossHistory")]
        public double[] CandleLossHistory { get; set; } = new double[0];

        [JsonPropertyName("EnsembleLossHistory")]
        public double[] EnsembleLossHistory { get; set; } = new double[0];

        [JsonPropertyName("CandleEpochs")]
        public int CandleEpochs { get; set; } = 0;

        [JsonPropertyName("EnsembleEpochs")]
        public int EnsembleEpochs { get; set; } = 0;

        [JsonPropertyName("CandleCurrentFeatures")]
        public double[] CandleCurrentFeatures { get; set; } = new double[0];

        [JsonPropertyName("MemorySetupsCandle")]
        public int MemorySetupsCandle { get; set; } = 0;

        [JsonPropertyName("MemorySetupsEnsemble")]
        public int MemorySetupsEnsemble { get; set; } = 0;
    }

    public class BacktestSummaryDto
    {
        [JsonPropertyName("StrategyName")]
        public string StrategyName { get; set; } = "";

        [JsonPropertyName("InitialBalance")]
        public double InitialBalance { get; set; }

        [JsonPropertyName("FinalBalance")]
        public double FinalBalance { get; set; }

        [JsonPropertyName("NetProfit")]
        public double NetProfit { get; set; }

        [JsonPropertyName("NetProfitPercent")]
        public double NetProfitPercent { get; set; }

        [JsonPropertyName("TotalTrades")]
        public int TotalTrades { get; set; }

        [JsonPropertyName("WinRate")]
        public double WinRate { get; set; }

        [JsonPropertyName("MaxDrawdown")]
        public double MaxDrawdown { get; set; }
    }

    public class DashboardTrade
    {
        [JsonPropertyName("Time")]
        public string Time { get; set; } = string.Empty;

        [JsonPropertyName("Strategy")]
        public string Strategy { get; set; } = "EVOLUÇÃO PURA";

        [JsonPropertyName("Action")]
        public string Action { get; set; } = "COMPRA"; // "COMPRA" ou "VENDA"

        [JsonPropertyName("Outcome")]
        public string Outcome { get; set; } = "WIN"; // "WIN" ou "LOSS"
    }

    public class DashboardCandle
    {
        [JsonPropertyName("Open")]
        public double Open { get; set; }

        [JsonPropertyName("Close")]
        public double Close { get; set; }

        [JsonPropertyName("Min")]
        public double Min { get; set; }

        [JsonPropertyName("Max")]
        public double Max { get; set; }

        [JsonPropertyName("EmaShort")]
        public double? EmaShort { get; set; }

        [JsonPropertyName("EmaLong")]
        public double? EmaLong { get; set; }
    }
}
