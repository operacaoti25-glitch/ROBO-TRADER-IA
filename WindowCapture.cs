using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using RoboTrader.Models;

namespace RoboTrader.Trading
{
    public class WindowCapture
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, ref Rect rect);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

        /// <summary>
        /// Localiza a janela do navegador que contém a corretora.
        /// Caso não encontre, retorna a janela em primeiro plano (foreground).
        /// </summary>
        public static IntPtr FindBrokerWindow(out string windowTitle, string customKeyword = "")
        {
            IntPtr foundHwnd = IntPtr.Zero;
            string foundTitle = "Nenhuma janela detectada";

            // Lista de títulos ou palavras-chave de janelas para excluir (evita capturar o próprio painel, consoles e IDEs)
            var blacklist = new[] { "jarvis engine", "localhost:50", "127.0.0.1:50", "visual studio", "vscode", "powershell", "cmd.exe", "command prompt", "conhost" };

            // Lista todas as janelas visíveis primeiro
            var windows = new List<(IntPtr Hwnd, string Title)>();
            EnumWindows((hWnd, lParam) =>
            {
                if (IsWindowVisible(hWnd))
                {
                    int length = GetWindowTextLength(hWnd);
                    if (length > 0)
                    {
                        var sb = new StringBuilder(length + 1);
                        GetWindowText(hWnd, sb, sb.Capacity);
                        string titleStr = sb.ToString();
                        string titleLower = titleStr.ToLower();

                        // Verifica se a janela está na blacklist
                        bool isBlacklisted = false;
                        foreach (var item in blacklist)
                        {
                            if (titleLower.Contains(item))
                            {
                                isBlacklisted = true;
                                break;
                            }
                        }

                        if (!isBlacklisted)
                        {
                            windows.Add((hWnd, titleStr));
                        }
                    }
                }
                return true; // Continua enumerando
            }, IntPtr.Zero);

            // Passagem 1: Busca por termos fortes (customKeyword prioritário + corretoras comuns)
            var strongKeywords = new List<string>();
            if (!string.IsNullOrWhiteSpace(customKeyword))
            {
                strongKeywords.Add(customKeyword.ToLower());
            }
            strongKeywords.AddRange(new[] { "quotex", "qxbroker", "qx broker", "binarium", "trading", "broker", "corretora" });

            foreach (var win in windows)
            {
                string t = win.Title.ToLower();
                foreach (var kw in strongKeywords)
                {
                    if (t.Contains(kw))
                    {
                        windowTitle = win.Title;
                        Console.WriteLine($"[VISÃO] Janela correspondida (Forte): '{win.Title}'");
                        return win.Hwnd;
                    }
                }
            }

            // Fallbacks de navegador/janela ativa removidos: capturar qualquer janela
            // aleatória (YouTube, e-mail, etc.) era um risco de privacidade e não
            // trazia informação de mercado confiável.
            windowTitle = foundTitle;
            return foundHwnd;
        }

        /// <summary>
        /// Tira um print de tela da janela indicada.
        /// </summary>
        public static Bitmap? CaptureWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return null;
            try
            {
                if (IsIconic(hWnd)) return null;

                var rect = new Rect();
                if (!GetWindowRect(hWnd, ref rect)) return null;

                int width = rect.Right - rect.Left;
                int height = rect.Bottom - rect.Top;

                // Evita capturas inválidas de janelas minimizadas
                if (width <= 100 || height <= 100) return null;

                using (var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        // PW_RENDERFULLCONTENT captura o conteúdo real do Chrome mesmo
                        // quando outra janela (painel/IDE) está na frente.
                        IntPtr hdc = g.GetHdc();
                        bool printed = false;
                        try
                        {
                            printed = PrintWindow(hWnd, hdc, 2);
                        }
                        finally
                        {
                            g.ReleaseHdc(hdc);
                        }

                        if (printed && HasVisibleContent(bmp))
                            return new Bitmap(bmp);

                        // Fallback seguro: só copia a tela se a janela da corretora
                        // estiver realmente em primeiro plano, para não exibir outra janela.
                        if (GetForegroundWindow() == hWnd)
                        {
                            g.CopyFromScreen(rect.Left, rect.Top, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);
                            return new Bitmap(bmp);
                        }
                    }
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Evita enviar ao painel uma imagem preta/branca retornada por PrintWindow
        /// em janelas com renderização acelerada.
        /// </summary>
        private static bool HasVisibleContent(Bitmap bmp)
        {
            int stepX = Math.Max(1, bmp.Width / 40);
            int stepY = Math.Max(1, bmp.Height / 40);
            int withContent = 0;

            for (int y = 0; y < bmp.Height; y += stepY)
            {
                for (int x = 0; x < bmp.Width; x += stepX)
                {
                    Color p = bmp.GetPixel(x, y);
                    int max = Math.Max(p.R, Math.Max(p.G, p.B));
                    int min = Math.Min(p.R, Math.Min(p.G, p.B));
                    if (max > 40 && min < 230 && ++withContent >= 3) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Converte o bitmap da captura em string Base64 JPEG compactada para envio web.
        /// </summary>
        public static string ConvertToBase64(Bitmap bmp, int quality = 60)
        {
            try
            {
                using (var ms = new MemoryStream())
                {
                    var jpgEncoder = GetEncoder(ImageFormat.Jpeg);
                    var myEncoder = System.Drawing.Imaging.Encoder.Quality;
                    var myEncoderParameters = new EncoderParameters(1);
                    var myEncoderParameter = new EncoderParameter(myEncoder, (long)quality);
                    myEncoderParameters.Param[0] = myEncoderParameter;

                    if (jpgEncoder != null)
                    {
                        bmp.Save(ms, jpgEncoder, myEncoderParameters);
                    }
                    else
                    {
                        bmp.Save(ms, ImageFormat.Jpeg);
                    }
                    return Convert.ToBase64String(ms.ToArray());
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CONVERT ERRO] Falha ao converter imagem: {ex.Message}");
                return string.Empty;
            }
        }

        private static ImageCodecInfo? GetEncoder(ImageFormat format)
        {
            var codecs = ImageCodecInfo.GetImageEncoders();
            foreach (var codec in codecs)
            {
                if (codec.FormatID == format.Guid)
                {
                    return codec;
                }
            }
            return null;
        }

        /// <summary>
        /// Analisa os pixels do print para detectar as velas e gerar dados numéricos.
        /// </summary>
        public static List<Candle>? AnalyzeCandles(Bitmap bmp, out string analysisLog)
        {
            analysisLog = string.Empty;
            int width = bmp.Width;
            int height = bmp.Height;

            // Define a área de varredura do gráfico (exclui laterais para evitar menus/painel de ordens)
            int xStart = (int)(width * 0.82); // Exclui painel de compra/venda na direita
            int xEnd = (int)(width * 0.22);   // Exclui barra lateral esquerda
            int yStart = (int)(height * 0.20); // Exclui cabeçalho
            int yEnd = (int)(height * 0.80);   // Exclui barra de volume/rodapé

            if (xStart <= xEnd)
            {
                analysisLog = "Largura da janela insuficiente para varredura.";
                return null;
            }

            // Mapeia colunas verticais como VERDE, VERMELHO ou VAZIO
            var columnColors = new List<(int X, string Color)>();
            int stepX = 4; // Escaneia a cada 4 pixels para precisão

            for (int x = xStart; x >= xEnd; x -= stepX)
            {
                int greenCount = 0;
                int redCount = 0;

                for (int y = yStart; y < yEnd; y += 3) // Pula 3 pixels para performance
                {
                    Color pixel = bmp.GetPixel(x, y);

                    // Detecção cromática Quotex (Verde vs Vermelho)
                    // Verde: G dominante
                    if (pixel.G > 100 && pixel.G > pixel.R * 1.25f && pixel.G > pixel.B * 1.25f)
                    {
                        greenCount++;
                    }
                    // Vermelho: R dominante
                    else if (pixel.R > 100 && pixel.R > pixel.G * 1.25f && pixel.R > pixel.B * 1.25f)
                    {
                        redCount++;
                    }
                }

                string color = "EMPTY";
                if (greenCount > 10 && greenCount > redCount * 2)
                    color = "GREEN";
                else if (redCount > 10 && redCount > greenCount * 2)
                    color = "RED";

                columnColors.Add((x, color));
            }

            // Agrupa as colunas em blocos de Velas (Candlesticks)
            var detectedCandles = new List<(string Color, int Width)>();
            string currentType = "EMPTY";
            int currentWidth = 0;
            int emptyStreak = 0;

            foreach (var col in columnColors)
            {
                if (col.Color == "EMPTY")
                {
                    emptyStreak++;
                    if (emptyStreak > 3 && currentType != "EMPTY")
                    {
                        // Fecha a vela atual
                        detectedCandles.Add((currentType, currentWidth));
                        currentType = "EMPTY";
                        currentWidth = 0;
                    }
                }
                else
                {
                    emptyStreak = 0;
                    if (currentType == "EMPTY")
                    {
                        currentType = col.Color;
                        currentWidth = stepX;
                    }
                    else if (currentType == col.Color)
                    {
                        currentWidth += stepX;
                    }
                    else // Mudança de cor
                    {
                        detectedCandles.Add((currentType, currentWidth));
                        currentType = col.Color;
                        currentWidth = stepX;
                    }
                }
            }

            // Se sobrar uma vela ativa no final, adiciona
            if (currentType != "EMPTY" && currentWidth > 0)
            {
                detectedCandles.Add((currentType, currentWidth));
            }

            // Filtra velas com largura muito pequena (ruído de linhas)
            var filtered = detectedCandles.Where(c => c.Width >= 8).ToList();

            if (filtered.Count < 3)
            {
                analysisLog = $"Poucas velas identificadas ({filtered.Count}). Ajuste o zoom do gráfico.";
                return null;
            }

            // Cria a série histórica reconstruída de trás para frente (mais antigo para mais recente)
            // Para isso, invertemos a lista para processar do mais antigo (esquerda) ao mais recente (direita)
            filtered.Reverse();

            var candlesResult = new List<Candle>();
            decimal currentPrice = 100.00m; // Preço base arbitrário
            DateTime time = DateTime.Now.AddMinutes(-filtered.Count);

            foreach (var candleInfo in filtered)
            {
                decimal open = currentPrice;
                // O tamanho do candle determina o tamanho do movimento do preço
                decimal change = 0.05m * (candleInfo.Width / 12.0m);
                decimal close = open;

                if (candleInfo.Color == "GREEN")
                {
                    close = open + change;
                }
                else
                {
                    close = open - change;
                }

                decimal high = Math.Max(open, close) + 0.02m;
                decimal low = Math.Min(open, close) - 0.02m;
                decimal volume = candleInfo.Width * 100m;

                candlesResult.Add(new Candle(time, open, high, low, close, volume));
                currentPrice = close;
                time = time.AddMinutes(1);
            }

            analysisLog = $"Sucesso! Detectou {candlesResult.Count} velas (Última: {filtered.Last().Color}).";
            return candlesResult;
        }
    }
}
