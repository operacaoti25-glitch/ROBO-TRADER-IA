using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using RoboTrader.Data;

namespace RoboTrader.Trading
{
    public static class TradingConfig
    {
        private static readonly object _sync = new object();
        private static JarvisDatabase? _db;

        public static StrategyType ActiveStrategy { get; set; } = StrategyType.DeepEnsemble;
        public static int RsiPeriod { get; set; } = 14;
        public static int RsiOverbought { get; set; } = 60;
        public static int RsiOversold { get; set; } = 30;
        public static int SmaShortPeriod { get; set; } = 7;
        public static int SmaMediumPeriod { get; set; } = 14;
        public static int SmaLongPeriod { get; set; } = 50;
        public static int EmaMacroPeriod { get; set; } = 100;
        public static int BollingerPeriod { get; set; } = 20;
        public static int AtrPeriod { get; set; } = 14;
        public static int AdxPeriod { get; set; } = 14;
        public static int MacdFastPeriod { get; set; } = 12;
        public static int MacdSlowPeriod { get; set; } = 26;
        public static int MacdSignalPeriod { get; set; } = 9;

        public static string TelegramBotToken { get; set; } = "";
        public static string TelegramChatId { get; set; } = "";
        public static string WebhookUrl { get; set; } = "";
        public static bool EnableTelegram { get; set; } = false;
        public static bool EnableWebhook { get; set; } = false;

        // Nenhuma credencial é embedida no binário. Use a variável de ambiente
        // ROBOTRADER_OPENROUTER_KEY ou o painel para informar a chave.
        public static string OpenRouterApiKey { get; set; } = "";
        public static string OpenRouterModel { get; set; } = "openrouter/free";
        public static bool EnableOpenRouter { get; set; } = false;

        // Treino online no loop de ticks é desligado por default: ele misturava dados
        // de treino e teste e podia corromper o modelo durante a operação.
        public static bool EnableOnlineTraining { get; set; } = false;

        public static bool UseRealData { get; set; } = false;
        public static string RealDataSymbol { get; set; } = "BTCUSDT";
        public static List<string> RealDataSymbols { get; set; } = new List<string> { "BTCUSDT", "ETHUSDT", "SOLUSDT", "DOGEUSDT", "ADAUSDT" };
        public static string RealDataInterval { get; set; } = "5m";
        public static string BrokerWindowTitleKeyword { get; set; } = "binarium";

        public enum DataSource
        {
            Simulated,
            Binance,
            Dukascopy
        }

        public static DataSource TrainingDataSource { get; set; } = DataSource.Binance;
        public static DataSource ValidationDataSource { get; set; } = DataSource.Binance;
        public static string DukascopyCsvPath { get; set; } = "";

        public static JarvisDatabase Db
        {
            get
            {
                if (_db == null)
                {
                    lock (_sync)
                    {
                        _db ??= new JarvisDatabase("jarvis.db");
                    }
                }
                return _db;
            }
        }

        /// <summary>Snapshot imutável da lista de símbolos (seguro para usar em outras threads).</summary>
        public static string[] GetSymbolsSnapshot()
        {
            lock (_sync)
            {
                return RealDataSymbols.ToArray();
            }
        }

        public static bool AddSymbol(string symbol)
        {
            if (string.IsNullOrWhiteSpace(symbol)) return false;
            symbol = symbol.Trim().ToUpperInvariant();
            lock (_sync)
            {
                if (RealDataSymbols.Contains(symbol)) return false;
                RealDataSymbols.Add(symbol);
            }
            return true;
        }

        public static bool RemoveSymbol(string symbol)
        {
            if (string.IsNullOrWhiteSpace(symbol)) return false;
            symbol = symbol.Trim().ToUpperInvariant();
            lock (_sync)
            {
                if (RealDataSymbols.Count <= 1 || !RealDataSymbols.Contains(symbol)) return false;
                RealDataSymbols.Remove(symbol);
                if (RealDataSymbol == symbol) RealDataSymbol = RealDataSymbols[0];
            }
            return true;
        }

        public static void SetSymbols(IEnumerable<string> symbols)
        {
            var list = new List<string>();
            foreach (var s in symbols)
            {
                if (string.IsNullOrWhiteSpace(s)) continue;
                var up = s.Trim().ToUpperInvariant();
                if (!list.Contains(up)) list.Add(up);
            }
            if (list.Count == 0) return;
            lock (_sync)
            {
                RealDataSymbols = list;
                if (!list.Contains(RealDataSymbol)) RealDataSymbol = list[0];
            }
        }

        public static void Save()
        {
            try
            {
                var vals = new Dictionary<string, string>
                {
                    ["active_strategy"] = ActiveStrategy.ToString(),
                    ["rsi_period"] = RsiPeriod.ToString(),
                    ["rsi_overbought"] = RsiOverbought.ToString(),
                    ["rsi_oversold"] = RsiOversold.ToString(),
                    ["sma_short_period"] = SmaShortPeriod.ToString(),
                    ["sma_medium_period"] = SmaMediumPeriod.ToString(),
                    ["sma_long_period"] = SmaLongPeriod.ToString(),
                    ["ema_macro_period"] = EmaMacroPeriod.ToString(),
                    ["bollinger_period"] = BollingerPeriod.ToString(),
                    ["atr_period"] = AtrPeriod.ToString(),
                    ["adx_period"] = AdxPeriod.ToString(),
                    ["macd_fast_period"] = MacdFastPeriod.ToString(),
                    ["macd_slow_period"] = MacdSlowPeriod.ToString(),
                    ["macd_signal_period"] = MacdSignalPeriod.ToString(),
                    ["telegram_bot_token"] = TelegramBotToken,
                    ["telegram_chat_id"] = TelegramChatId,
                    ["webhook_url"] = WebhookUrl,
                    ["enable_telegram"] = EnableTelegram ? "1" : "0",
                    ["enable_webhook"] = EnableWebhook ? "1" : "0",
                    ["openrouter_api_key"] = OpenRouterApiKey,
                    ["openrouter_model"] = OpenRouterModel,
                    ["enable_openrouter"] = EnableOpenRouter ? "1" : "0",
                    ["enable_online_training"] = EnableOnlineTraining ? "1" : "0",
                    ["use_real_data"] = UseRealData ? "1" : "0",
                    ["real_data_symbol"] = RealDataSymbol,
                    ["real_data_symbols"] = string.Join(",", GetSymbolsSnapshot()),
                    ["real_data_interval"] = RealDataInterval,
                    ["broker_window_title_keyword"] = BrokerWindowTitleKeyword,
                    ["training_data_source"] = TrainingDataSource.ToString(),
                    ["validation_data_source"] = ValidationDataSource.ToString(),
                    ["dukascopy_csv_path"] = DukascopyCsvPath
                };
                Db.SaveAllConfig(vals);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CONFIG DB ERROR] Falha ao salvar configurações: {ex.Message}");
            }
        }

        public static void Load()
        {
            try
            {
                var vals = Db.LoadAllConfig();
                // config.json fornece valores padrão para chaves ainda não persistidas no DB.
                MergeJsonDefaults(vals);

                if (vals.TryGetValue("active_strategy", out var strat) &&
                    Enum.TryParse<StrategyType>(strat, out var parsedStrat))
                    ActiveStrategy = parsedStrat;

                if (vals.TryGetValue("rsi_period", out var v)) RsiPeriod = ParseInt(v, 14, 2, 50);
                if (vals.TryGetValue("rsi_overbought", out v)) RsiOverbought = ParseInt(v, 60, 1, 100);
                if (vals.TryGetValue("rsi_oversold", out v)) RsiOversold = ParseInt(v, 30, 1, 100);
                if (vals.TryGetValue("sma_short_period", out v)) SmaShortPeriod = ParseInt(v, 7, 2, 200);
                if (vals.TryGetValue("sma_medium_period", out v)) SmaMediumPeriod = ParseInt(v, 14, 3, 200);
                if (vals.TryGetValue("sma_long_period", out v)) SmaLongPeriod = ParseInt(v, 50, 4, 200);
                if (vals.TryGetValue("ema_macro_period", out v)) EmaMacroPeriod = ParseInt(v, 100, 5, 400);
                if (vals.TryGetValue("bollinger_period", out v)) BollingerPeriod = ParseInt(v, 20, 2, 200);
                if (vals.TryGetValue("atr_period", out v)) AtrPeriod = ParseInt(v, 14, 2, 200);
                if (vals.TryGetValue("adx_period", out v)) AdxPeriod = ParseInt(v, 14, 2, 200);
                if (vals.TryGetValue("macd_fast_period", out v)) MacdFastPeriod = ParseInt(v, 12, 2, 200);
                if (vals.TryGetValue("macd_slow_period", out v)) MacdSlowPeriod = ParseInt(v, 26, 3, 400);
                if (vals.TryGetValue("macd_signal_period", out v)) MacdSignalPeriod = ParseInt(v, 9, 2, 100);

                // Garante a ordenação das médias mesmo com configurações antigas/inválidas.
                SmaShortPeriod = Math.Min(SmaShortPeriod, SmaMediumPeriod - 1);
                SmaMediumPeriod = Math.Min(SmaMediumPeriod, SmaLongPeriod - 1);
                SmaLongPeriod = Math.Min(SmaLongPeriod, EmaMacroPeriod - 1);
                MacdFastPeriod = Math.Min(MacdFastPeriod, MacdSlowPeriod - 1);

                if (vals.TryGetValue("telegram_bot_token", out v)) TelegramBotToken = v;
                if (vals.TryGetValue("telegram_chat_id", out v)) TelegramChatId = v;
                if (vals.TryGetValue("webhook_url", out v)) WebhookUrl = v;
                if (vals.TryGetValue("enable_telegram", out v)) EnableTelegram = v == "1";
                if (vals.TryGetValue("enable_webhook", out v)) EnableWebhook = v == "1";

                // Variável de ambiente tem prioridade e nunca é gravada no banco.
                var envKey = Environment.GetEnvironmentVariable("ROBOTRADER_OPENROUTER_KEY");
                OpenRouterApiKey = !string.IsNullOrWhiteSpace(envKey)
                    ? envKey.Trim()
                    : (vals.TryGetValue("openrouter_api_key", out v) ? v.Trim() : "");
                if (vals.TryGetValue("openrouter_model", out v) && !string.IsNullOrWhiteSpace(v))
                    OpenRouterModel = v;
                if (vals.TryGetValue("enable_openrouter", out v)) EnableOpenRouter = v == "1";
                if (vals.TryGetValue("enable_online_training", out v)) EnableOnlineTraining = v == "1";

                if (vals.TryGetValue("use_real_data", out v)) UseRealData = v == "1";
                if (vals.TryGetValue("real_data_symbol", out v) && !string.IsNullOrWhiteSpace(v))
                    RealDataSymbol = v.Trim().ToUpperInvariant();
                if (vals.TryGetValue("real_data_symbols", out v))
                    SetSymbols(v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                if (!GetSymbolsSnapshot().Contains(RealDataSymbol))
                    AddSymbol(RealDataSymbol);
                if (vals.TryGetValue("real_data_interval", out v)) RealDataInterval = v;
                if (vals.TryGetValue("broker_window_title_keyword", out v)) BrokerWindowTitleKeyword = v;

                if (vals.TryGetValue("training_data_source", out v) && Enum.TryParse<DataSource>(v, out var tds))
                    TrainingDataSource = tds;
                if (vals.TryGetValue("validation_data_source", out v) && Enum.TryParse<DataSource>(v, out var vds))
                    ValidationDataSource = vds;
                if (vals.TryGetValue("dukascopy_csv_path", out v)) DukascopyCsvPath = v;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CONFIG DB ERROR] Falha ao carregar configurações: {ex.Message}");
            }
        }

        private static int ParseInt(string s, int def, int min, int max)
        {
            return int.TryParse(s, out var r) && r >= min && r <= max ? r : def;
        }

        /// <summary>
        /// Preenche apenas chaves ausentes a partir de config.json, para que um arquivo
        /// antigo continue funcionando mesmo depois de o DB já existir.
        /// </summary>
        private static void MergeJsonDefaults(Dictionary<string, string> vals)
        {
            try
            {
                const string jsonFile = "config.json";
                if (!File.Exists(jsonFile)) return;

                using var doc = JsonDocument.Parse(File.ReadAllText(jsonFile));
                var root = doc.RootElement;

                void Str(string jsonName, string key)
                {
                    if (!vals.ContainsKey(key) && root.TryGetProperty(jsonName, out var p) && p.ValueKind == JsonValueKind.String)
                        vals[key] = p.GetString() ?? "";
                }

                void Int(string jsonName, string key, int def)
                {
                    if (!vals.ContainsKey(key) && root.TryGetProperty(jsonName, out var p) && p.ValueKind == JsonValueKind.Number)
                        vals[key] = p.TryGetInt32(out var n) ? n.ToString() : def.ToString();
                }

                void Bool(string jsonName, string key)
                {
                    if (!vals.ContainsKey(key) && root.TryGetProperty(jsonName, out var p) &&
                        (p.ValueKind == JsonValueKind.True || p.ValueKind == JsonValueKind.False))
                        vals[key] = p.GetBoolean() ? "1" : "0";
                }

                Str("ActiveStrategy", "active_strategy");
                Int("RsiPeriod", "rsi_period", 14);
                Int("RsiOverbought", "rsi_overbought", 60);
                Int("RsiOversold", "rsi_oversold", 30);
                Int("SmaShortPeriod", "sma_short_period", 7);
                Int("SmaMediumPeriod", "sma_medium_period", 14);
                Int("SmaLongPeriod", "sma_long_period", 50);
                Int("EmaMacroPeriod", "ema_macro_period", 100);
                Int("BollingerPeriod", "bollinger_period", 20);
                Int("AtrPeriod", "atr_period", 14);
                Int("AdxPeriod", "adx_period", 14);
                Int("MacdFastPeriod", "macd_fast_period", 12);
                Int("MacdSlowPeriod", "macd_slow_period", 26);
                Int("MacdSignalPeriod", "macd_signal_period", 9);
                Str("TelegramBotToken", "telegram_bot_token");
                Str("TelegramChatId", "telegram_chat_id");
                Str("WebhookUrl", "webhook_url");
                Bool("EnableTelegram", "enable_telegram");
                Bool("EnableWebhook", "enable_webhook");
                Bool("UseRealData", "use_real_data");
                Str("RealDataSymbol", "real_data_symbol");
                Str("RealDataInterval", "real_data_interval");
                Str("BrokerWindowTitleKeyword", "broker_window_title_keyword");
                if (!vals.ContainsKey("real_data_symbols") &&
                    root.TryGetProperty("RealDataSymbols", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    var list = new List<string>();
                    foreach (var item in arr.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.String) list.Add(item.GetString() ?? "");
                    vals["real_data_symbols"] = string.Join(",", list);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CONFIG] Aviso: não foi possível mesclar config.json ({ex.Message})");
            }
        }
    }
}
