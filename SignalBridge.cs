using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace RoboTrader.Trading
{
    public static class SignalBridge
    {
        private static readonly HttpClient _client = new HttpClient();

        static SignalBridge()
        {
            // Timeout curto para evitar travamento do robô se o servidor de destino estiver lento
            _client.Timeout = TimeSpan.FromSeconds(3);
        }

        /// <summary>
        /// Envia uma notificação formatada para o canal/chat configurado do Telegram.
        /// O token faz parte do path da API do Telegram (não há alternativa), mas os
        /// demais dados vão no corpo POST para não aparecerem em logs de URL.
        /// </summary>
        public static async Task SendTelegramAlertAsync(string message)
        {
            if (!TradingConfig.EnableTelegram || string.IsNullOrWhiteSpace(TradingConfig.TelegramBotToken) || string.IsNullOrWhiteSpace(TradingConfig.TelegramChatId))
                return;

            try
            {
                await PostTelegramAsync(TradingConfig.TelegramBotToken, TradingConfig.TelegramChatId, message);
            }
            catch (Exception)
            {
                // Falha de rede silenciosa para não travar a simulação do robô
            }
        }

        /// <summary>
        /// Envia um payload JSON via HTTP POST para a URL do Webhook configurado.
        /// </summary>
        public static async Task SendWebhookAlertAsync(string action, decimal price, double confidence)
        {
            if (!TradingConfig.EnableWebhook || string.IsNullOrWhiteSpace(TradingConfig.WebhookUrl))
                return;

            try
            {
                var payload = new
                {
                    asset = "OPERACOES_ROBO_IA",
                    action = action.ToUpperInvariant(), // "BUY" ou "SELL"
                    price = price,
                    confidence = Math.Round(Math.Clamp(confidence, 0.0, 1.0) * 100, 1),
                    time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    expiration_minutes = 5 // Padrão clássico de opções binárias
                };

                string json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                await _client.PostAsync(TradingConfig.WebhookUrl, content);
            }
            catch (Exception)
            {
                // Falha de rede silenciosa para não travar a simulação do robô
            }
        }

        /// <summary>
        /// Envia uma mensagem de teste para o Telegram para validar as credenciais.
        /// HTTP 200 com "ok":false NÃO é sucesso.
        /// </summary>
        public static async Task<bool> TestTelegramAsync(string token, string chatId)
        {
            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(chatId))
                return false;

            try
            {
                string testMsg = "*[Robo Trader IA]*\n✔ Conexão de teste efetuada com sucesso!";
                return await PostTelegramAsync(token, chatId, testMsg);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static async Task<bool> PostTelegramAsync(string token, string chatId, string message)
        {
            string url = $"https://api.telegram.org/bot{token}/sendMessage";
            var body = JsonSerializer.Serialize(new
            {
                chat_id = chatId,
                text = message,
                parse_mode = "Markdown"
            });
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await _client.PostAsync(url, content);
            if (!response.IsSuccessStatusCode) return false;

            string json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
        }

        /// <summary>
        /// Envia uma requisição POST de teste para o Webhook.
        /// </summary>
        public static async Task<bool> TestWebhookAsync(string url)
        {
            try
            {
                var payload = new { test = true, message = "Robo Trader C# Test Connection" };
                string json = JsonSerializer.Serialize(payload);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await _client.PostAsync(url, content);
                return response.IsSuccessStatusCode;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
