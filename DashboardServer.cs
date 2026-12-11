using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RoboTrader.Models;

namespace RoboTrader.Trading
{
    public class DashboardServer
    {
        // O painel é estritamente local: escuta apenas em loopback e na porta 8888.
        private const int DashboardPort = 8888;
        private const int MaxHeaderBytes = 64 * 1024;
        private const int MaxWebSocketMessageBytes = 1024 * 1024;
        private const int SendTimeoutSeconds = 5;
        private const int MaxSendFailures = 3;

        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly string[] AllowedOrigins =
        {
            "http://127.0.0.1:8888",
            "http://localhost:8888"
        };

        // Cabeçalhos de segurança de todas as respostas HTTP do painel local.
        private const string SecurityHeaders =
            "X-Content-Type-Options: nosniff\r\n" +
            "Content-Security-Policy: default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; font-src 'self' https://fonts.gstatic.com data:; img-src 'self' data:; connect-src 'self' ws://127.0.0.1:8888 ws://localhost:8888; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'\r\n" +
            "Cache-Control: no-store\r\n" +
            "Referrer-Policy: no-referrer\r\n" +
            "X-Frame-Options: DENY\r\n";

        private static readonly JsonSerializerOptions _jsonOptions = new JsonSerializerOptions
        {
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
            PropertyNameCaseInsensitive = true
        };

        private static readonly PropertyInfo[] _stateProperties =
            typeof(TradingState).GetProperties(BindingFlags.Public | BindingFlags.Instance);

        private static DashboardServer? _instance;
        public static DashboardServer Instance => _instance ??= new DashboardServer();

        private readonly List<TcpListener> _listeners = new List<TcpListener>();
        private readonly ConcurrentBag<ClientEntry> _clients = new ConcurrentBag<ClientEntry>();
        private bool _isRunning = false;
        private CancellationTokenSource? _cts;

        public event Action? OnRestartRequested;
        public event Action<string, JsonElement>? OnCommandReceived;

        private TradingState _currentState = new TradingState();

        private DashboardServer() { }

        // Cliente WebSocket com trava própria para serializar envios e contador de falhas.
        private sealed class ClientEntry
        {
            public ClientEntry(WebSocket socket) { Socket = socket; }
            public WebSocket Socket { get; }
            public SemaphoreSlim SendLock { get; } = new SemaphoreSlim(1, 1);
            public int Failures;
        }

        public void Start()
        {
            if (_isRunning) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _isRunning = true;

            try
            {
                var listener = new TcpListener(IPAddress.Loopback, DashboardPort);
                listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.Start();
                _listeners.Add(listener);
                // Endereço real de escuta (loopback), sem portas adicionais.
                Console.WriteLine($"[DASHBOARD] Servidor iniciado em http://127.0.0.1:{DashboardPort} (apenas loopback)");
                _ = Task.Run(() => ListenLoopAsync(listener, token));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DASHBOARD AVISO] Porta {DashboardPort} indisponível: {ex.Message}");
                _isRunning = false;
                _cts?.Dispose();
                _cts = null;
            }
        }

        public void Stop()
        {
            if (!_isRunning) return;
            _isRunning = false;
            _cts?.Cancel();

            foreach (var listener in _listeners)
            {
                try { listener.Stop(); } catch { }
            }
            _listeners.Clear();

            // Remove todos os clientes da coleção antes de encerrá-los.
            var clients = _clients.ToList();
            while (_clients.TryTake(out _)) { }

            foreach (var client in clients)
            {
                TryCloseAsync(client.Socket, WebSocketCloseStatus.NormalClosure, "Servidor desligando", CancellationToken.None)
                    .GetAwaiter().GetResult();
                try { client.Socket.Dispose(); } catch { }
                client.SendLock.Dispose();
            }

            _cts?.Dispose();
            _cts = null;
        }

        private async Task ListenLoopAsync(TcpListener listener, CancellationToken token)
        {
            while (_isRunning && !token.IsCancellationRequested)
            {
                try
                {
                    var tcpClient = await listener.AcceptTcpClientAsync();
                    _ = HandleClientAsync(tcpClient, token);
                }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { break; }
                catch (Exception) { }
            }
        }

        // Lê o cabeçalho HTTP por completo (até linha em branco), sem consumir bytes do frame WS.
        private static async Task<string> ReadHttpRequestAsync(NetworkStream stream, CancellationToken token)
        {
            using var buffer = new MemoryStream();
            byte[] oneByte = new byte[1];

            while (buffer.Length < MaxHeaderBytes)
            {
                int read = await stream.ReadAsync(oneByte, 0, 1, token);
                if (read == 0) break;
                buffer.WriteByte(oneByte[0]);

                int len = (int)buffer.Length;
                if (len < 4) continue;

                byte[] data = buffer.GetBuffer();
                bool crlfEnd = data[len - 4] == (byte)'\r' && data[len - 3] == (byte)'\n' &&
                               data[len - 2] == (byte)'\r' && data[len - 1] == (byte)'\n';
                bool lfEnd = data[len - 2] == (byte)'\n' && data[len - 1] == (byte)'\n';
                if (crlfEnd || lfEnd) break;
            }

            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }

        private async Task HandleClientAsync(TcpClient tcpClient, CancellationToken token)
        {
            try
            {
                var stream = tcpClient.GetStream();
                string requestText = await ReadHttpRequestAsync(stream, token);
                if (requestText.Length == 0) return;

                string[] lines = requestText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                if (lines.Length == 0) return;

                string[] requestLine = lines[0].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (requestLine.Length < 2) return;

                string method = requestLine[0].ToUpperInvariant();
                string path = NormalizePath(requestLine[1]);

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Length; i++)
                {
                    if (string.IsNullOrEmpty(lines[i])) break;
                    int colonIdx = lines[i].IndexOf(':');
                    if (colonIdx <= 0) continue;

                    string key = lines[i].Substring(0, colonIdx).Trim();
                    string val = lines[i].Substring(colonIdx + 1).Trim();
                    headers[key] = val;
                }

                if (headers.TryGetValue("Upgrade", out var upgrade) &&
                    upgrade.Trim().Equals("websocket", StringComparison.OrdinalIgnoreCase))
                {
                    await HandleWebSocketUpgrade(stream, method, path, headers, token);
                }
                else if (method == "GET")
                {
                    await ServeStaticFile(stream, path, token);
                }
                else
                {
                    await WriteHttpErrorAsync(stream, "404 Not Found", token);
                }
            }
            catch (Exception) { }
            finally
            {
                tcpClient.Close();
            }
        }

        private static string NormalizePath(string rawPath)
        {
            int query = rawPath.IndexOf('?');
            if (query >= 0) rawPath = rawPath.Substring(0, query);
            return rawPath.ToLowerInvariant();
        }

        private async Task HandleWebSocketUpgrade(NetworkStream stream, string method, string path,
            Dictionary<string, string> headers, CancellationToken token)
        {
            // Caminho restrito e origem obrigatória: conexões de outras páginas são rejeitadas.
            if (method != "GET" || path != "/ws")
            {
                await WriteHttpErrorAsync(stream, "403 Forbidden", token);
                return;
            }

            if (!headers.TryGetValue("Origin", out var originHeader) ||
                !AllowedOrigins.Contains(originHeader.Trim().TrimEnd('/'), StringComparer.OrdinalIgnoreCase))
            {
                Console.WriteLine("[DASHBOARD WS] Origem não autorizada em tentativa de upgrade.");
                await WriteHttpErrorAsync(stream, "403 Forbidden", token);
                return;
            }

            bool upgradeOk = headers.TryGetValue("Upgrade", out var upgrade) &&
                             upgrade.Trim().Equals("websocket", StringComparison.OrdinalIgnoreCase);
            bool connectionOk = headers.TryGetValue("Connection", out var connection) &&
                                HasHeaderToken(connection, "Upgrade");
            bool versionOk = headers.TryGetValue("Sec-WebSocket-Version", out var version) &&
                             version.Trim() == "13";
            bool keyOk = headers.TryGetValue("Sec-WebSocket-Key", out var webSocketKey) &&
                         IsValidWebSocketKey(webSocketKey);

            if (!upgradeOk || !connectionOk || !versionOk || !keyOk)
            {
                await WriteHttpErrorAsync(stream, "401 Unauthorized", token);
                return;
            }

            const string magicGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
            string acceptKey;
            using (var sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.ASCII.GetBytes(webSocketKey.Trim() + magicGuid));
                acceptKey = Convert.ToBase64String(hash);
            }

            byte[] response = Encoding.ASCII.GetBytes(
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {acceptKey}\r\n" +
                "\r\n");
            await WriteWithTimeoutAsync(stream, response, token);

            WebSocket ws = WebSocket.CreateFromStream(stream, true, null, TimeSpan.FromSeconds(120));
            var client = new ClientEntry(ws);
            _clients.Add(client);

            using var messageBuffer = new MemoryStream();
            byte[] recvBuffer = new byte[4096];

            try
            {
                await SendStateAsync(client, _currentState, token);

                while (ws.State == WebSocketState.Open && _isRunning && !token.IsCancellationRequested)
                {
                    WebSocketReceiveResult result;
                    try
                    {
                        result = await ws.ReceiveAsync(new ArraySegment<byte>(recvBuffer), token);
                    }
                    catch (WebSocketException) { break; }
                    catch (IOException) { break; }
                    catch (OperationCanceledException) { break; }

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await TryCloseAsync(ws, WebSocketCloseStatus.NormalClosure, "Fechado pelo cliente", token);
                        break;
                    }

                    if (result.MessageType != WebSocketMessageType.Text &&
                        result.MessageType != WebSocketMessageType.Binary)
                        continue;

                    // Acumula fragmentos até EndOfMessage, limitando o tamanho total.
                    if (messageBuffer.Length + result.Count > MaxWebSocketMessageBytes)
                    {
                        Console.WriteLine("[DASHBOARD WS] Mensagem do cliente excedeu o limite e foi descartada.");
                        await TryCloseAsync(ws, WebSocketCloseStatus.MessageTooBig, "Mensagem muito grande", token);
                        break;
                    }

                    messageBuffer.Write(recvBuffer, 0, result.Count);
                    if (!result.EndOfMessage) continue;

                    string message;
                    try
                    {
                        // Decodifica UTF-8 somente após a mensagem completa.
                        message = StrictUtf8.GetString(messageBuffer.GetBuffer(), 0, (int)messageBuffer.Length);
                    }
                    catch (ArgumentException)
                    {
                        await TryCloseAsync(ws, WebSocketCloseStatus.InvalidPayloadData, "UTF-8 inválido", token);
                        break;
                    }
                    finally
                    {
                        messageBuffer.SetLength(0);
                    }

                    HandleIncomingMessage(message);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DASHBOARD WS] Sessão encerrada: {ex.Message}");
            }
            finally
            {
                RemoveClient(client);
                try { ws.Dispose(); } catch { }
                client.SendLock.Dispose();
            }
        }

        private static bool HasHeaderToken(string value, string expected)
        {
            foreach (var part in value.Split(','))
            {
                if (part.Trim().Equals(expected, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static bool IsValidWebSocketKey(string key)
        {
            Span<byte> decoded = stackalloc byte[24];
            return Convert.TryFromBase64String(key.Trim(), decoded, out int written) && written == 16;
        }

        private async Task ServeStaticFile(NetworkStream stream, string path, CancellationToken token)
        {
            // Lista de permissões explícita: impede travessia de diretórios.
            string? filename = path switch
            {
                "/" or "/index.html" => "index.html",
                "/style.css" => "style.css",
                "/app.js" => "app.js",
                _ => null
            };

            if (filename == null)
            {
                await WriteHttpErrorAsync(stream, "404 Not Found", token);
                return;
            }

            string basePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wwwroot");
            string fullPath = Path.Combine(basePath, filename);

            if (!File.Exists(fullPath))
            {
                basePath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
                fullPath = Path.Combine(basePath, filename);
            }

            if (!File.Exists(fullPath))
            {
                await WriteHttpErrorAsync(stream, "404 Not Found", token);
                return;
            }

            try
            {
                byte[] content = File.ReadAllBytes(fullPath);
                string contentType = filename switch
                {
                    "index.html" => "text/html; charset=utf-8",
                    "style.css" => "text/css; charset=utf-8",
                    "app.js" => "application/javascript; charset=utf-8",
                    _ => "application/octet-stream"
                };

                string header = $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {content.Length}\r\n{SecurityHeaders}\r\n";
                await WriteWithTimeoutAsync(stream, Encoding.UTF8.GetBytes(header), token);
                await WriteWithTimeoutAsync(stream, content, token);
            }
            catch
            {
                await WriteHttpErrorAsync(stream, "500 Internal Server Error", token);
            }
        }

        private async Task WriteHttpErrorAsync(NetworkStream stream, string status, CancellationToken token)
        {
            string response = $"HTTP/1.1 {status}\r\n" +
                              "Content-Type: text/plain; charset=utf-8\r\n" +
                              "Content-Length: 0\r\n" +
                              "Connection: close\r\n" +
                              SecurityHeaders +
                              "\r\n";
            await WriteWithTimeoutAsync(stream, Encoding.UTF8.GetBytes(response), token);
        }

        private static async Task WriteWithTimeoutAsync(NetworkStream stream, byte[] bytes, CancellationToken serverToken)
        {
            // Nunca usa CancellationToken.None: sempre com prazo e vinculado ao servidor.
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
            cts.CancelAfter(TimeSpan.FromSeconds(SendTimeoutSeconds));
            await stream.WriteAsync(bytes, 0, bytes.Length, cts.Token);
        }

        private static async Task TryCloseAsync(WebSocket ws, WebSocketCloseStatus status, string reason,
            CancellationToken serverToken)
        {
            if (ws.State != WebSocketState.Open && ws.State != WebSocketState.CloseReceived) return;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
                cts.CancelAfter(TimeSpan.FromSeconds(SendTimeoutSeconds));
                await ws.CloseAsync(status, reason, cts.Token);
            }
            catch
            {
                try { ws.Abort(); } catch { }
            }
        }

        private void HandleIncomingMessage(string msg)
        {
            if (string.IsNullOrWhiteSpace(msg)) return;
            if (msg == "RESTART")
            {
                OnRestartRequested?.Invoke();
                return;
            }
            try
            {
                using (var doc = JsonDocument.Parse(msg))
                {
                    var root = doc.RootElement;
                    if (root.TryGetProperty("type", out var typeProp))
                    {
                        string type = typeProp.GetString() ?? "";
                        if (type == "RESTART_SIMULATION")
                        {
                            OnRestartRequested?.Invoke();
                        }
                        else
                        {
                            OnCommandReceived?.Invoke(type, root);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DASHBOARD WS ERROR] Falha ao processar mensagem do cliente: {ex.Message}");
            }
        }

        private async Task SendStateAsync(ClientEntry client, TradingState state, CancellationToken serverToken)
        {
            string json = JsonSerializer.Serialize(state, _jsonOptions);
            await SendBytesAsync(client, Encoding.UTF8.GetBytes(json), serverToken);
        }

        private static async Task SendBytesAsync(ClientEntry client, byte[] bytes, CancellationToken serverToken)
        {
            if (client.Socket.State != WebSocketState.Open) return;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
            cts.CancelAfter(TimeSpan.FromSeconds(SendTimeoutSeconds));

            // Serializa os envios deste cliente para evitar frames interlaçados.
            await client.SendLock.WaitAsync(cts.Token);
            try
            {
                if (client.Socket.State != WebSocketState.Open) return;
                await client.Socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cts.Token);
            }
            finally
            {
                client.SendLock.Release();
            }
        }

        private void RemoveClient(ClientEntry client)
        {
            // ConcurrentBag não remove por valor: drena e reapresenta todos exceto o alvo.
            while (_clients.TryTake(out var item))
            {
                if (!ReferenceEquals(item, client)) _clients.Add(item);
            }
        }

        private void DropFailingClient(ClientEntry client)
        {
            RemoveClient(client);
            try { client.Socket.Abort(); } catch { }
        }

        public void BroadcastState(TradingState state)
        {
            try
            {
                // Cópia sanitizada: o estado recebido pelo chamador nunca é alterado.
                _currentState = SanitizeState(state);
                var token = _cts?.Token;
                if (_clients.IsEmpty || token == null) return;

                string json = JsonSerializer.Serialize(_currentState, _jsonOptions);
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                var clients = _clients.ToList();

                _ = Task.Run(async () =>
                {
                    foreach (var client in clients)
                    {
                        try
                        {
                            await SendBytesAsync(client, bytes, token.Value);
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[DASHBOARD WS] Falha ao enviar estado: {ex.Message}");
                            if (Interlocked.Increment(ref client.Failures) >= MaxSendFailures)
                                DropFailingClient(client);
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DASHBOARD BROADCAST ERROR] {ex.Message}");
            }
        }

        private static TradingState SanitizeState(TradingState state)
        {
            if (state == null) return new TradingState();

            // Clona o estado e todas as coleções mutáveis antes de sanitizar.
            var copy = CloneState(state);

            copy.TerminalLogs = CloneCollection(state.TerminalLogs);
            copy.RecentTrades = CloneCollection(state.RecentTrades);
            copy.RecentCandles = state.RecentCandles == null
                ? new List<DashboardCandle>()
                : state.RecentCandles.Select(c => c == null ? new DashboardCandle() : new DashboardCandle
                {
                    Open = c.Open,
                    Close = c.Close,
                    Min = c.Min,
                    Max = c.Max,
                    EmaShort = c.EmaShort,
                    EmaLong = c.EmaLong
                }).ToList();
            copy.BacktestResults = state.BacktestResults == null
                ? new List<BacktestSummaryDto>()
                : state.BacktestResults.Select(b => b == null ? new BacktestSummaryDto() : new BacktestSummaryDto
                {
                    StrategyName = b.StrategyName,
                    InitialBalance = b.InitialBalance,
                    FinalBalance = b.FinalBalance,
                    NetProfit = b.NetProfit,
                    NetProfitPercent = b.NetProfitPercent,
                    TotalTrades = b.TotalTrades,
                    WinRate = b.WinRate,
                    MaxDrawdown = b.MaxDrawdown
                }).ToList();

            copy.TrainingLossHistory = CloneArray(state.TrainingLossHistory);
            copy.CurrentInputFeatures = CloneArray(state.CurrentInputFeatures);
            copy.CandleLossHistory = CloneArray(state.CandleLossHistory);
            copy.EnsembleLossHistory = CloneArray(state.EnsembleLossHistory);
            copy.CandleCurrentFeatures = CloneArray(state.CandleCurrentFeatures);
            copy.NeuralArchitectureArray = CloneArray(state.NeuralArchitectureArray);
            copy.CandleArchitectureArray = CloneArray(state.CandleArchitectureArray);
            copy.EnsembleArchitectureArray = CloneArray(state.EnsembleArchitectureArray);
            copy.FeatureLabels = CloneArray(state.FeatureLabels);
            copy.CandleFeatureLabels = CloneArray(state.CandleFeatureLabels);
            copy.RealDataSymbols = CloneArray(state.RealDataSymbols);

            // Números não finitos viram 0; porcentagens ficam em [0,100] e probabilidades em [0,1].
            double San(double v) => double.IsFinite(v) ? v : 0.0;
            double? SanNullable(double? v) => v.HasValue ? (double.IsFinite(v.Value) ? v.Value : (double?)null) : null;
            double Pct(double v) => double.IsFinite(v) ? Math.Clamp(v, 0.0, 100.0) : 0.0;
            double Prob(double v) => double.IsFinite(v) ? Math.Clamp(v, 0.0, 1.0) : 0.0;

            copy.WinRate = Pct(state.WinRate);
            copy.GlobalAccuracy = Pct(state.GlobalAccuracy);
            copy.BgBestWr = Pct(state.BgBestWr);
            copy.BuyForce = (int)Pct(state.BuyForce);
            copy.AiAccuracy = Pct(state.AiAccuracy);
            copy.AiPrecision = Pct(state.AiPrecision);
            copy.AiRecall = Pct(state.AiRecall);
            copy.AiF1Score = Pct(state.AiF1Score);
            copy.OpenRouterLastConfidence = Prob(state.OpenRouterLastConfidence);
            copy.OpenRouterOptimalThreshold = Prob(state.OpenRouterOptimalThreshold);
            copy.OpenRouterSuggestedLr = San(state.OpenRouterSuggestedLr);
            copy.CurrentPrediction = Prob(state.CurrentPrediction);
            copy.CandlePrediction = Prob(state.CandlePrediction);
            copy.EnsemblePrediction = Prob(state.EnsemblePrediction);

            SanitizeArray(copy.TrainingLossHistory, San);
            SanitizeArray(copy.CurrentInputFeatures, San);
            SanitizeArray(copy.CandleLossHistory, San);
            SanitizeArray(copy.EnsembleLossHistory, San);
            SanitizeArray(copy.CandleCurrentFeatures, San);

            foreach (var candle in copy.RecentCandles)
            {
                candle.Open = San(candle.Open);
                candle.Close = San(candle.Close);
                candle.Min = San(candle.Min);
                candle.Max = San(candle.Max);
                candle.EmaShort = SanNullable(candle.EmaShort);
                candle.EmaLong = SanNullable(candle.EmaLong);
            }

            foreach (var backtest in copy.BacktestResults)
            {
                backtest.InitialBalance = San(backtest.InitialBalance);
                backtest.FinalBalance = San(backtest.FinalBalance);
                backtest.NetProfit = San(backtest.NetProfit);
                backtest.NetProfitPercent = Pct(backtest.NetProfitPercent);
                backtest.WinRate = Pct(backtest.WinRate);
                backtest.MaxDrawdown = Pct(backtest.MaxDrawdown);
            }

            return copy;
        }

        // Cópia rasa via reflexão (propriedades públicas graváveis) para não depender de MemberwiseClone.
        private static TradingState CloneState(TradingState state)
        {
            var copy = new TradingState();
            foreach (var prop in _stateProperties)
            {
                if (!prop.CanRead || !prop.CanWrite || prop.GetIndexParameters().Length > 0) continue;
                try { prop.SetValue(copy, prop.GetValue(state)); } catch { }
            }
            return copy;
        }

        private static List<T> CloneCollection<T>(List<T>? source) =>
            source == null ? new List<T>() : new List<T>(source);

        private static T[] CloneArray<T>(T[]? source) =>
            source == null ? Array.Empty<T>() : (T[])source.Clone();

        private static void SanitizeArray(double[] values, Func<double, double> sanitize)
        {
            for (int i = 0; i < values.Length; i++) values[i] = sanitize(values[i]);
        }
    }
}
