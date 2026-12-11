// Elementos do DOM
const elWinrateValue = document.getElementById('winrate-value');
const elWinrateBar = document.getElementById('winrate-bar');
const elGlobalAccuracy = document.getElementById('global-accuracy');
const elMemorySetups = document.getElementById('memory-setups');
const elTopSetup = document.getElementById('top-setup');
const elBgStatus = document.getElementById('bg-status');
const elBgCycles = document.getElementById('bg-cycles');
const elBgBestWr = document.getElementById('bg-best-wr');
const elBuyForceVal = document.getElementById('buy-force-val');
const elSellForceVal = document.getElementById('sell-force-val');
const elBuyForceBar = document.getElementById('buy-force-bar');
const elSellForceBar = document.getElementById('sell-force-bar');
const elBtnRestart = document.getElementById('btn-restart');
const elExpertStatus = document.getElementById('expert-status');
const elTerminalLogs = document.getElementById('terminal-logs');
const elMacroTrendBadge = document.getElementById('macro-trend-badge');
const elExpertSignalText = document.getElementById('expert-signal-text');
const elFallbackWarning = document.getElementById('fallback-warning');
const elMarketStructure = document.getElementById('market-structure');
const elCandleVisionPattern = document.getElementById('candle-vision-pattern');
const elCandleVisionDesc = document.getElementById('candle-vision-desc');
const elSessionStats = document.getElementById('session-stats');
const elOperationsList = document.getElementById('operations-list');
const elLiveTimestamp = document.getElementById('live-timestamp');
const elScreenshot = document.getElementById('live-screenshot');
const elConnectionBadge = document.getElementById('terminal-connection-badge');

// Canvas Config (Live Chart)
const canvas = document.getElementById('live-chart-canvas');
const ctx = canvas.getContext('2d');

// Loss Chart Canvas
const lossCanvas = document.getElementById('loss-chart-canvas');
const lossCtx = lossCanvas ? lossCanvas.getContext('2d') : null;

// Neural Monitor DOM Elements
const elNeuralArchitecture = document.getElementById('neural-architecture');
const elNeuralEpochs = document.getElementById('neural-epochs');
const elNeuralCycles = document.getElementById('neural-cycles');
const elNeuralLastError = document.getElementById('neural-last-error');
const elNeuralAccuracyVal = document.getElementById('neural-accuracy-val');
const elFeaturesGrid = document.getElementById('features-grid');
const elNeuralPrediction = document.getElementById('neural-prediction');
const elNeuralLossInfo = document.getElementById('neural-loss-info');

let _selectedNN = 0; // 0=indicadores, 1=velas, 2=ensemble
let meshAnimFrameId = null; // única cadeia de animação do grafo neural

let ws = null;
let lastState = null;
let reconnectTimer = null;

// O sinal exibido acompanha sempre o estado mais recente do backend (sem retenção artificial).

// Função para ajustar resolução do Canvas
function resizeCanvas() {
    const rect = canvas.parentElement.getBoundingClientRect();
    canvas.width = rect.width * window.devicePixelRatio;
    canvas.height = rect.height * window.devicePixelRatio;
    ctx.scale(window.devicePixelRatio, window.devicePixelRatio);
    drawChart();
}

window.addEventListener('resize', resizeCanvas);
// Executa o ajuste após um curto tempo para garantir carregamento do layout
setTimeout(resizeCanvas, 200);

// Init network canvas on load
setTimeout(resizeNetworkCanvas, 400);

// Loss Chart resize
function resizeLossChart() {
    if (!lossCanvas || !lossCtx) return;
    const rect = lossCanvas.parentElement.getBoundingClientRect();
    lossCanvas.width = rect.width * window.devicePixelRatio;
    lossCanvas.height = rect.height * window.devicePixelRatio;
    lossCtx.scale(window.devicePixelRatio, window.devicePixelRatio);
    // Re-draw with selected NN loss data
    const lossData = _selectedNN === 0 ? (lastState?.TrainingLossHistory)
        : _selectedNN === 1 ? (lastState?.CandleLossHistory)
        : (lastState?.EnsembleLossHistory);
    drawLossChart(lossData);
}
window.addEventListener('resize', () => {
    if (contentNeural.classList.contains('active')) {
        resizeLossChart();
        resizeNetworkCanvas();
    }
});

// Network Diagram resize (SVG handles resize via viewBox)
function resizeNetworkCanvas() {}

// Terminal do Motor - Toggle Minimizar
const terminalBox = document.getElementById('terminal-box');
const btnToggleTerminal = document.getElementById('btn-toggle-terminal');
let terminalCollapsed = false;

function toggleTerminal() {
    terminalCollapsed = !terminalCollapsed;
    if (terminalBox) terminalBox.classList.toggle('collapsed', terminalCollapsed);
    if (btnToggleTerminal) {
        btnToggleTerminal.textContent = terminalCollapsed ? '+' : '−';
        btnToggleTerminal.title = terminalCollapsed ? 'Expandir terminal' : 'Minimizar terminal';
    }
}

if (btnToggleTerminal) {
    btnToggleTerminal.addEventListener('click', toggleTerminal);
}

let _portIndex = 0;
const _portsToTry = ['8888']; // A porta 5000 não é mais escutada pelo servidor.

// Configuração da Conexão WebSocket
function connect() {
    if (window.location.protocol === 'file:') {
        elFallbackWarning.innerText = '[SISTEMA] Abra o painel em http://127.0.0.1:8888 para conectar.';
        elFallbackWarning.style.color = '#ffb703';
        return;
    }

    const protocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
    const host = window.location.host || `127.0.0.1:${_portsToTry[_portIndex % _portsToTry.length]}`;
    const url = `${protocol}//${host}/ws`;

    elFallbackWarning.innerText = `[SISTEMA] Conectando ao robô em ${url}...`;
    elFallbackWarning.style.color = '#ffb703';

    try {
        if (ws) {
            try { ws.close(); } catch (e) {}
        }
        const socket = new WebSocket(url);
        ws = socket;

        socket.onopen = () => {
            if (ws !== socket) return; // ignora eventos de conexões antigas
            if (elConnectionBadge) {
                elConnectionBadge.textContent = 'CONECTADO';
                elConnectionBadge.style.color = 'var(--neon-green)';
                elConnectionBadge.style.animation = '';
            }
            elFallbackWarning.innerText = '[CONEXÃO] Estabelecida com sucesso.';
            elFallbackWarning.style.color = '#00ff88';
            console.log('Conectado ao WebSocket do RoboTrader em ' + url);
            if (reconnectTimer) {
                clearInterval(reconnectTimer);
                reconnectTimer = null;
            }
        };

        socket.onmessage = (event) => {
            if (ws !== socket) return;
            try {
                const state = JSON.parse(event.data);
                updateDashboard(state);
            } catch (err) {
                console.error('Erro ao processar dados do WebSocket:', err);
            }
        };

        socket.onclose = () => {
            if (ws !== socket) return;
            if (elConnectionBadge) {
                elConnectionBadge.textContent = 'DESCONECTADO';
                elConnectionBadge.style.color = '#ff4a5a';
                elConnectionBadge.style.animation = 'none';
            }
            elFallbackWarning.innerText = '[SISTEMA] Reconectando ao backend C#...';
            elFallbackWarning.style.color = '#ff4a5a';
            showDisconnectedValues();
            _portIndex++;
            scheduleReconnect();
        };

        socket.onerror = (err) => {
            console.warn('Erro na conexão WebSocket:', err);
            try { socket.close(); } catch (e) {}
        };
    } catch (e) {
        _portIndex++;
        scheduleReconnect();
    }
}

function scheduleReconnect() {
    if (!reconnectTimer) {
        reconnectTimer = setInterval(() => {
            connect();
        }, 2000);
    }
}

// Sem backend, nenhum indicador deve permanecer com valor aparente de sucesso.
function showDisconnectedValues() {
    lastState = null;
    elWinrateValue.textContent = 'N/D';
    elWinrateBar.style.width = '0%';
    elGlobalAccuracy.textContent = 'N/D';
    elBgStatus.textContent = '--';
    elBgCycles.textContent = '--';
    elBgBestWr.textContent = 'N/D';
    elBuyForceVal.textContent = '--';
    elSellForceVal.textContent = '--';
    elBuyForceBar.style.width = '0%';
    elSellForceBar.style.width = '0%';
    elExpertStatus.textContent = 'AGUARDANDO CONEXÃO...';
    elExpertStatus.style.color = 'var(--text-secondary)';
    const badge = document.getElementById('signal-confirm-badge');
    if (badge) {
        badge.textContent = '';
        badge.className = 'signal-confirm-badge';
    }
    elSessionStats.textContent = '-- W / -- L';
}

// Botões e abas do DOM adicionais
const tabLive = document.getElementById('tab-live');
const tabSettings = document.getElementById('tab-settings');
const tabNeural = document.getElementById('tab-neural');
const contentLive = document.getElementById('content-live');
const contentSettings = document.getElementById('content-settings');
const contentNeural = document.getElementById('content-neural');

// Alternância de Abas
tabLive.addEventListener('click', () => {
    tabLive.classList.add('active');
    tabSettings.classList.remove('active');
    tabNeural.classList.remove('active');
    contentLive.classList.add('active');
    contentSettings.classList.remove('active');
    contentNeural.classList.remove('active');
    setTimeout(resizeCanvas, 100);
});

tabSettings.addEventListener('click', () => {
    tabSettings.classList.add('active');
    tabLive.classList.remove('active');
    tabNeural.classList.remove('active');
    contentSettings.classList.add('active');
    contentLive.classList.remove('active');
    contentNeural.classList.remove('active');
});

tabNeural.addEventListener('click', () => {
    tabNeural.classList.add('active');
    tabLive.classList.remove('active');
    tabSettings.classList.remove('active');
    contentNeural.classList.add('active');
    contentLive.classList.remove('active');
    contentSettings.classList.remove('active');
    setTimeout(() => {
        updateNeuralView();
        ensureMeshLoop();
        resizeNetworkCanvas();
    }, 100);
});

// NN Architecture Tabs (event delegation - works even if elements load later)
document.addEventListener('click', (e) => {
    const btn = e.target.closest('.nn-tab');
    if (!btn) return;
    document.querySelectorAll('.nn-tab').forEach(b => b.classList.remove('active'));
    btn.classList.add('active');
    _selectedNN = parseInt(btn.dataset.nn);
    if (lastState) updateNeuralView();
});

// Botão de reiniciar sistema
elBtnRestart.addEventListener('click', () => {
    if (ws && ws.readyState === WebSocket.OPEN) {
        if (confirm("Deseja realmente reiniciar o sistema de simulação do RoboTrader?")) {
            ws.send("RESTART");
        }
    } else {
        alert("Sem conexão ativa com o robô.");
    }
});

// Lê a lista atual de símbolos dos chips no DOM
function getSymbolsFromChips() {
    const chips = document.querySelectorAll('#symbol-list .symbol-chip');
    const symbols = [];
    chips.forEach(chip => {
        const sym = chip.getAttribute('data-symbol');
        if (sym) symbols.push(sym);
    });
    return symbols.length > 0 ? symbols : ['BTCUSDT'];
}

// Função genérica para salvar configurações no backend
function saveConfig() {
    if (!ws || ws.readyState !== WebSocket.OPEN) {
        alert("Sem conexão ativa com o robô.");
        return;
    }
    const symbols = getSymbolsFromChips();
    const config = {
        type: "SET_CONFIG",
        activeStrategy: "DeepEnsemble",
        trainingDataSource: document.getElementById('cfg-train-source') ? document.getElementById('cfg-train-source').value : "Binance",
        validationDataSource: document.getElementById('cfg-val-source') ? document.getElementById('cfg-val-source').value : "Binance",
        dukascopyCsvPath: document.getElementById('cfg-dukascopy-path') ? document.getElementById('cfg-dukascopy-path').value : "",
        realDataSymbol: document.getElementById('cfg-symbol') ? document.getElementById('cfg-symbol').value : "BTCUSDT",
        realDataSymbols: symbols,
        realDataInterval: document.getElementById('cfg-interval') ? document.getElementById('cfg-interval').value : "5m",
        brokerWindowTitleKeyword: document.getElementById('cfg-broker-keyword') ? document.getElementById('cfg-broker-keyword').value.trim() : "quotex",
        rsiPeriod: document.getElementById('cfg-rsi-period') ? parseInt(document.getElementById('cfg-rsi-period').value) : 14,
        smaShortPeriod: document.getElementById('cfg-sma-short') ? parseInt(document.getElementById('cfg-sma-short').value) : 7,
        smaMediumPeriod: document.getElementById('cfg-sma-medium') ? parseInt(document.getElementById('cfg-sma-medium').value) : 14,
        smaLongPeriod: document.getElementById('cfg-sma-long') ? parseInt(document.getElementById('cfg-sma-long').value) : 50,
        emaMacroPeriod: document.getElementById('cfg-ema-macro') ? parseInt(document.getElementById('cfg-ema-macro').value) : 100,
        enableTelegram: document.getElementById('cfg-enable-tg') ? document.getElementById('cfg-enable-tg').value === "true" : false,
        telegramBotToken: document.getElementById('cfg-tg-token') ? document.getElementById('cfg-tg-token').value.trim() : "",
        telegramChatId: document.getElementById('cfg-tg-chat') ? document.getElementById('cfg-tg-chat').value.trim() : "",
        enableWebhook: document.getElementById('cfg-enable-wh') ? document.getElementById('cfg-enable-wh').value === "true" : false,
        webhookUrl: document.getElementById('cfg-wh-url') ? document.getElementById('cfg-wh-url').value.trim() : "",
        enableOpenRouter: document.getElementById('cfg-enable-openrouter') ? document.getElementById('cfg-enable-openrouter').value === "true" : true,
        openRouterModel: document.getElementById('cfg-openrouter-model') ? document.getElementById('cfg-openrouter-model').value.trim() : "openrouter/free",
        openRouterApiKey: document.getElementById('cfg-openrouter-key') ? document.getElementById('cfg-openrouter-key').value.trim() : ""
    };
    ws.send(JSON.stringify(config));
    console.log("Configurações enviadas ao backend (credenciais não exibidas).");
}

// Renderiza chips dos símbolos disponíveis
function renderSymbolChips(symbols, activeSymbol) {
    const container = document.getElementById('symbol-list');
    if (!container) return;
    container.innerHTML = '';
    symbols.forEach(s => {
        const chip = document.createElement('span');
        chip.className = 'symbol-chip' + (s === activeSymbol ? ' active' : '');
        chip.setAttribute('data-symbol', s);
        chip.appendChild(document.createTextNode(String(s) + ' '));
        const remove = document.createElement('span');
        remove.className = 'symbol-chip-remove';
        remove.setAttribute('data-symbol', s);
        remove.textContent = '×';
        chip.appendChild(remove);
        container.appendChild(chip);
    });
    // Add remove listeners
    document.querySelectorAll('.symbol-chip-remove').forEach(el => {
        el.addEventListener('click', function(e) {
            e.stopPropagation();
            const sym = this.getAttribute('data-symbol');
            if (!sym) return;
            const symbols = getSymbolsFromChips();
            if (symbols.length <= 1) {
                alert("Deve haver pelo menos um par na lista.");
                return;
            }
            if (ws && ws.readyState === WebSocket.OPEN) {
                ws.send(JSON.stringify({ type: "REMOVE_SYMBOL", symbol: sym }));
            }
        });
    });
}

// Adicionar novo símbolo à lista
const btnAddSymbol = document.getElementById('btn-add-symbol');
if (btnAddSymbol) {
    btnAddSymbol.addEventListener('click', () => {
        const input = document.getElementById('cfg-new-symbol');
        if (!input) return;
        const sym = input.value.trim().toUpperCase();
        if (!sym) return;
        const current = getSymbolsFromChips();
        if (current.includes(sym)) {
            alert(`Par ${sym} já está na lista.`);
            return;
        }
        if (ws && ws.readyState === WebSocket.OPEN) {
            ws.send(JSON.stringify({ type: "ADD_SYMBOL", symbol: sym }));
            input.value = '';
        } else {
            alert("Sem conexão ativa com o robô.");
        }
    });
}

const cfgNewSymbolInput = document.getElementById('cfg-new-symbol');
if (cfgNewSymbolInput) {
    cfgNewSymbolInput.addEventListener('keydown', (e) => {
        if (e.key === 'Enter' && btnAddSymbol) btnAddSymbol.click();
    });
}

// Trocar símbolo ativo ao mudar o dropdown
const cfgSymbolSelect = document.getElementById('cfg-symbol');
if (cfgSymbolSelect) {
    cfgSymbolSelect.addEventListener('change', function() {
        if (ws && ws.readyState === WebSocket.OPEN) {
            ws.send(JSON.stringify({ type: "SWITCH_SYMBOL", symbol: this.value }));
        }
    });
}

// Ouvintes para botões do Painel de Controle
if (document.getElementById('btn-save-market')) document.getElementById('btn-save-market').addEventListener('click', saveConfig);
if (document.getElementById('btn-save-indicators')) document.getElementById('btn-save-indicators').addEventListener('click', saveConfig);
if (document.getElementById('btn-save-integration')) document.getElementById('btn-save-integration').addEventListener('click', saveConfig);
if (document.getElementById('btn-save-openrouter')) document.getElementById('btn-save-openrouter').addEventListener('click', saveConfig);

if (document.getElementById('btn-test-openrouter')) {
    document.getElementById('btn-test-openrouter').addEventListener('click', () => {
        if (ws && ws.readyState === WebSocket.OPEN) {
            saveConfig();
            const apiKeyEl = document.getElementById('cfg-openrouter-key');
            const modelEl = document.getElementById('cfg-openrouter-model');
            const apiKey = apiKeyEl ? apiKeyEl.value : '';
            const model = modelEl ? modelEl.value : '';
            setTimeout(() => {
                ws.send(JSON.stringify({ type: "TEST_OPENROUTER", apiKey: apiKey, model: model }));
            }, 300);
        } else {
            alert("Sem conexão ativa com o robô.");
        }
    });
}

if (document.getElementById('btn-start-train')) {
    document.getElementById('btn-start-train').addEventListener('click', () => {
        if (ws && ws.readyState === WebSocket.OPEN) {
            const modeEl = document.getElementById('train-mode');
            const lrEl = document.getElementById('train-lr');
            const epochsEl = document.getElementById('train-epochs');
            ws.send(JSON.stringify({
                type: "START_TRAINING",
                mode: modeEl ? modeEl.value : 'classic',
                learningRate: lrEl ? parseFloat(lrEl.value) : 0.005,
                epochs: epochsEl ? parseInt(epochsEl.value) : 2615
            }));
        } else {
            alert("Sem conexão ativa com o robô.");
        }
    });
}

if (document.getElementById('btn-stop-train')) {
    document.getElementById('btn-stop-train').addEventListener('click', () => {
        if (ws && ws.readyState === WebSocket.OPEN) {
            ws.send(JSON.stringify({ type: "STOP_TRAINING" }));
        } else {
            alert("Sem conexão ativa com o robô.");
        }
    });
}

if (document.getElementById('btn-load-model')) {
    document.getElementById('btn-load-model').addEventListener('click', () => {
        if (ws && ws.readyState === WebSocket.OPEN) {
            ws.send(JSON.stringify({ type: "LOAD_BRAIN" }));
        } else {
            alert("Sem conexão ativa com o robô.");
        }
    });
}

if (document.getElementById('btn-train-candle-nn')) {
    document.getElementById('btn-train-candle-nn').addEventListener('click', () => {
        if (ws && ws.readyState === WebSocket.OPEN) {
            ws.send(JSON.stringify({ type: "TRAIN_CANDLE_NN" }));
        } else {
            alert("Sem conexão ativa com o robô.");
        }
    });
}

if (document.getElementById('btn-train-ensemble-nn')) {
    document.getElementById('btn-train-ensemble-nn').addEventListener('click', () => {
        if (ws && ws.readyState === WebSocket.OPEN) {
            ws.send(JSON.stringify({ type: "TRAIN_ENSEMBLE_NN" }));
        } else {
            alert("Sem conexão ativa com o robô.");
        }
    });
}

if (document.getElementById('btn-test-tg')) {
    document.getElementById('btn-test-tg').addEventListener('click', () => {
        if (ws && ws.readyState === WebSocket.OPEN) {
            saveConfig();
            setTimeout(() => {
                ws.send(JSON.stringify({ type: "TEST_TELEGRAM" }));
            }, 300);
        } else {
            alert("Sem conexão ativa com o robô.");
        }
    });
}

if (document.getElementById('btn-test-wh')) {
    document.getElementById('btn-test-wh').addEventListener('click', () => {
        if (ws && ws.readyState === WebSocket.OPEN) {
            saveConfig();
            setTimeout(() => {
                ws.send(JSON.stringify({ type: "TEST_WEBHOOK" }));
            }, 300);
        } else {
            alert("Sem conexão ativa com o robô.");
        }
    });
}

if (document.getElementById('btn-refresh-metrics')) {
    document.getElementById('btn-refresh-metrics').addEventListener('click', () => {
        if (ws && ws.readyState === WebSocket.OPEN) {
            ws.send(JSON.stringify({ type: "GET_AI_METRICS" }));
        } else {
            alert("Sem conexão ativa com o robô.");
        }
    });
}

if (document.getElementById('btn-run-backtest')) {
    document.getElementById('btn-run-backtest').addEventListener('click', () => {
        if (ws && ws.readyState === WebSocket.OPEN) {
            ws.send(JSON.stringify({ type: "RUN_BACKTEST" }));
        } else {
            alert("Sem conexão ativa com o robô.");
        }
    });
}

// Atualiza o relógio do Jarvis Live Overlay
setInterval(() => {
    const now = new Date();
    const timeStr = now.toLocaleTimeString('pt-BR');
    const msStr = String(now.getMilliseconds()).padStart(3, '0').substring(0, 1);
    elLiveTimestamp.innerText = `HORA LOCAL: ${timeStr}.${msStr}`;
}, 100);

// Função para atualizar os elementos visuais do Dashboard
function updateDashboard(state) {
    lastState = state;

    // Sincroniza os inputs do Painel de Controle com as configurações atuais do Backend (uma única vez na inicialização)
    if (!window.inputsInitialized) {
        if (document.getElementById('cfg-strategy')) document.getElementById('cfg-strategy').value = state.StrategyType || "DeepEnsemble";
        if (document.getElementById('cfg-train-source') && state.TrainingDataSource) document.getElementById('cfg-train-source').value = state.TrainingDataSource;
        if (document.getElementById('cfg-val-source') && state.ValidationDataSource) document.getElementById('cfg-val-source').value = state.ValidationDataSource;
        if (document.getElementById('cfg-dukascopy-path') && state.DukascopyCsvPath !== undefined) document.getElementById('cfg-dukascopy-path').value = state.DukascopyCsvPath;

        // Populate symbol dropdown and chips from available symbols
        const symbols = state.RealDataSymbols && state.RealDataSymbols.length > 0
            ? state.RealDataSymbols : ['BTCUSDT', 'ETHUSDT', 'SOLUSDT'];
        const sel = document.getElementById('cfg-symbol');
        if (sel) {
            sel.innerHTML = '';
            symbols.forEach(s => {
                const opt = document.createElement('option');
                opt.value = s;
                opt.textContent = s;
                if (s === state.RealDataSymbol) opt.selected = true;
                sel.appendChild(opt);
            });
        }
        renderSymbolChips(symbols, state.RealDataSymbol);

        if (document.getElementById('cfg-interval')) document.getElementById('cfg-interval').value = state.RealDataInterval || "5m";
        if (document.getElementById('cfg-broker-keyword')) document.getElementById('cfg-broker-keyword').value = state.BrokerWindowTitleKeyword || "quotex";
        
        if (document.getElementById('cfg-rsi-period')) document.getElementById('cfg-rsi-period').value = state.RsiPeriod || 14;
        if (document.getElementById('cfg-sma-short')) document.getElementById('cfg-sma-short').value = state.SmaShortPeriod || 7;
        if (document.getElementById('cfg-sma-medium')) document.getElementById('cfg-sma-medium').value = state.SmaMediumPeriod || 14;
        if (document.getElementById('cfg-sma-long')) document.getElementById('cfg-sma-long').value = state.SmaLongPeriod || 50;
        if (document.getElementById('cfg-ema-macro')) document.getElementById('cfg-ema-macro').value = state.EmaMacroPeriod || 100;

        if (document.getElementById('cfg-enable-tg')) document.getElementById('cfg-enable-tg').value = state.EnableTelegram ? "true" : "false";
        if (document.getElementById('cfg-tg-token')) document.getElementById('cfg-tg-token').value = state.TelegramBotToken || "";
        if (document.getElementById('cfg-tg-chat')) document.getElementById('cfg-tg-chat').value = state.TelegramChatId || "";
        if (document.getElementById('cfg-enable-wh')) document.getElementById('cfg-enable-wh').value = state.EnableWebhook ? "true" : "false";
        if (document.getElementById('cfg-wh-url')) document.getElementById('cfg-wh-url').value = state.WebhookUrl || "";

        if (document.getElementById('cfg-enable-openrouter'))
            document.getElementById('cfg-enable-openrouter').value = state.EnableOpenRouter ? "true" : "false";
        if (document.getElementById('cfg-openrouter-model'))
            document.getElementById('cfg-openrouter-model').value = state.OpenRouterModel || "openrouter/free";
        if (document.getElementById('cfg-openrouter-key'))
            document.getElementById('cfg-openrouter-key').value = state.OpenRouterApiKey || "";

        window.inputsInitialized = true;
    }

    const modelDisp = document.getElementById('openrouter-model-display');
    if (modelDisp && state.OpenRouterModel) modelDisp.textContent = state.OpenRouterModel;

    const orBadge = document.getElementById('openrouter-badge');
    if (orBadge) {
        if (state.EnableOpenRouter) {
            orBadge.textContent = "HABILITADO";
            orBadge.className = "badge bg-yellow";
        } else {
            orBadge.textContent = "FALLBACK LOCAL";
            orBadge.className = "badge bg-gray";
        }
    }

    // Always update symbol selector and chips on state refresh if element exists
    const sel = document.getElementById('cfg-symbol');
    if (sel && state.RealDataSymbols && state.RealDataSymbols.length > 0 && window.inputsInitialized) {
        const currentVal = sel.value;
        // Rebuild options if the list changed
        const opts = Array.from(sel.options).map(o => o.value);
        const newSymbols = state.RealDataSymbols;
        if (opts.length !== newSymbols.length || opts.some((v, i) => v !== newSymbols[i])) {
            sel.innerHTML = '';
            newSymbols.forEach(s => {
                const opt = document.createElement('option');
                opt.value = s;
                opt.textContent = s;
                if (s === state.RealDataSymbol) opt.selected = true;
                sel.appendChild(opt);
            });
        } else {
            sel.value = state.RealDataSymbol;
        }
        renderSymbolChips(state.RealDataSymbols, state.RealDataSymbol);
    }

    // Sinal exibido = valor real do backend; HOLD sempre que não houver BUY/SELL.
    const displayedSignal = (state.CurrentSignal === "BUY" || state.CurrentSignal === "SELL")
        ? state.CurrentSignal
        : "HOLD";

    // 1. Win Rate da Sessão (apenas valor recebido, limitado a [0,100])
    const winRate = Number.isFinite(state.WinRate) ? Math.min(100, Math.max(0, state.WinRate)) : null;
    elWinrateValue.innerText = winRate === null ? 'N/D' : `${winRate.toFixed(1)}%`;
    elWinrateBar.style.width = winRate === null ? '0%' : `${winRate}%`;

    // 2. Inteligência Jarvis
    elGlobalAccuracy.innerText = state.GlobalAccuracy > 0 ? `${state.GlobalAccuracy.toFixed(2)}%` : "N/D";
    elMemorySetups.innerText = `${state.MemorySetups} setups`;
    elTopSetup.innerText = state.TopSetup || "N/D";

    // 3. Evolução em Background
    if (state.BgStatus === "PROCESSANDO_DADOS" || state.BgStatus === "TREINANDO") {
        elBgStatus.className = "info-value text-yellow blink";
    } else {
        elBgStatus.className = "info-value text-green";
    }
    elBgStatus.innerText = state.BgStatus || '--';
    elBgCycles.innerText = Number.isFinite(state.BgCycles) ? state.BgCycles : '--';
    elBgBestWr.innerText = Number.isFinite(state.BgBestWr) ? `${state.BgBestWr.toFixed(1)}%` : 'N/D';

    // 4. Força de Compra/Venda
    const buyForce = Number.isFinite(state.BuyForce) ? Math.min(100, Math.max(0, state.BuyForce)) : 0;
    const sellForce = 100 - buyForce;
    elBuyForceVal.innerText = `${buyForce}%`;
    elSellForceVal.innerText = `${sellForce}%`;
    elBuyForceBar.style.width = `${buyForce}%`;
    elSellForceBar.style.width = `${sellForce}%`;

    // 5. Status do Especialista (Centro - onde fica o Átomo)
    let actionText = "AGUARDANDO SINAL DO BACKEND";
    const elCentralCore = document.querySelector('.central-core');
    const rings = document.querySelectorAll('.orbit-ring');

    if (displayedSignal === "BUY") {
        actionText = "★ SINAL DE COMPRA (CALL) ★";
        elExpertStatus.style.color = 'var(--neon-green)';
        elExpertStatus.className = "scanning-text text-green blink";
        
        // Estilização do Átomo (Fração de Compra - Neon Green)
        if (elCentralCore) {
            elCentralCore.style.background = 'radial-gradient(circle, #ffffff 10%, var(--neon-green) 60%, transparent 100%)';
            elCentralCore.style.boxShadow = '0 0 35px var(--neon-green), 0 0 65px rgba(0, 255, 136, 0.7)';
            elCentralCore.style.transform = 'scale(1.5)';
        }
        rings.forEach(ring => {
            ring.style.borderColor = 'rgba(0, 255, 136, 0.6)';
            ring.style.borderStyle = 'solid';
        });
    } else if (displayedSignal === "SELL") {
        actionText = "★ SINAL DE VENDA (PUT) ★";
        elExpertStatus.style.color = 'var(--neon-red)';
        elExpertStatus.className = "scanning-text text-red blink";
        
        // Estilização do Átomo (Fração de Venda - Neon Red)
        if (elCentralCore) {
            elCentralCore.style.background = 'radial-gradient(circle, #ffffff 10%, var(--neon-red) 60%, transparent 100%)';
            elCentralCore.style.boxShadow = '0 0 35px var(--neon-red), 0 0 65px rgba(255, 74, 90, 0.7)';
            elCentralCore.style.transform = 'scale(1.5)';
        }
        rings.forEach(ring => {
            ring.style.borderColor = 'rgba(255, 74, 90, 0.6)';
            ring.style.borderStyle = 'solid';
        });
    } else {
        elExpertStatus.style.color = 'var(--text-secondary)';
        elExpertStatus.className = "scanning-text";
        
        // Restaura Átomo ao padrão (Cyan)
        if (elCentralCore) {
            elCentralCore.style.background = '';
            elCentralCore.style.boxShadow = '';
            elCentralCore.style.transform = '';
        }
        rings.forEach(ring => {
            ring.style.borderColor = '';
            ring.style.borderStyle = '';
        });
    }
    elExpertStatus.innerText = actionText;

    // 5b. Badge de confirmação de sinal (10s)
    const elConfirmBadge = document.getElementById('signal-confirm-badge');
    if (elConfirmBadge) {
        if (state.SignalConfirmed && displayedSignal !== "HOLD") {
            elConfirmBadge.innerText = "✅ SINAL CONFIRMADO";
            elConfirmBadge.className = "signal-confirm-badge confirmed" + (displayedSignal === "SELL" ? " sell" : "");
        } else if (!state.SignalConfirmed && displayedSignal !== "HOLD" && state.SignalCountdown > 0) {
            elConfirmBadge.innerText = `⏳ CONFIRMANDO... (${state.SignalCountdown}s)`;
            elConfirmBadge.className = "signal-confirm-badge confirming";
        } else {
            elConfirmBadge.innerText = "";
            elConfirmBadge.className = "signal-confirm-badge";
        }
    }

    // 6. Terminal do Motor Logs
    if (state.TerminalLogs && state.TerminalLogs.length > 0) {
        elTerminalLogs.textContent = state.TerminalLogs.join('\n');
        elTerminalLogs.scrollTop = elTerminalLogs.scrollHeight;
    }

    // 7. Coluna Direita - Análise do Especialista (Sincronizado com o sinal persistido)
    const isUp = state.MacroTrend === "ALTA";
    elMacroTrendBadge.innerText = `MACRO: ${state.MacroTrend}`;
    elMacroTrendBadge.className = `badge ${isUp ? 'bg-green' : 'bg-red'}`;

    if (displayedSignal === "BUY") {
        elExpertSignalText.innerText = "COMPRA";
        elExpertSignalText.style.color = 'var(--neon-green)';
        elExpertSignalText.style.textShadow = '0 0 10px rgba(0, 255, 136, 0.5)';
    } else if (displayedSignal === "SELL") {
        elExpertSignalText.innerText = "VENDA";
        elExpertSignalText.style.color = 'var(--neon-red)';
        elExpertSignalText.style.textShadow = '0 0 10px rgba(255, 74, 90, 0.5)';
    } else {
        elExpertSignalText.innerText = "AGUARDANDO";
        elExpertSignalText.style.color = 'var(--text-primary)';
        elExpertSignalText.style.textShadow = 'none';
    }

    // 7b. Stacked Ensemble: 3 NNs / OpenRouter
    function fmtPred(val, label) {
        const el = document.getElementById(label);
        if (!el) return;
        if (!Number.isFinite(val)) {
            el.textContent = '--';
            el.className = 'ensemble-value';
        } else if (val > 0.55) { el.textContent = `${(val * 100).toFixed(0)}% BUY`; el.className = 'ensemble-value bullish'; }
        else if (val < 0.45) { el.textContent = `${((1.0 - val) * 100).toFixed(0)}% SELL`; el.className = 'ensemble-value bearish'; }
        else { el.textContent = `${(val * 100).toFixed(0)}% HOLD`; el.className = 'ensemble-value neutral'; }
    }
    fmtPred(state.CurrentPrediction, 'nn-indicator-pred');
    fmtPred(state.CandlePrediction, 'nn-candle-pred');
    fmtPred(state.EnsemblePrediction, 'nn-ensemble-pred');

    if (state.NeuralArchitecture) document.getElementById('nn-arch-indicator').textContent = 'I: ' + state.NeuralArchitecture;
    if (state.CandleArchitecture) document.getElementById('nn-arch-candle').textContent = 'C: ' + state.CandleArchitecture;
    if (state.EnsembleArchitecture) document.getElementById('nn-arch-ensemble').textContent = 'E: ' + state.EnsembleArchitecture;

    if (state.SystemMessage) {
        elFallbackWarning.innerText = state.SystemMessage;
        if (state.SystemMessage.includes("Erro") || state.SystemMessage.includes("Falha")) {
            elFallbackWarning.style.color = '#ff4a5a';
            elFallbackWarning.style.background = 'rgba(255, 74, 90, 0.05)';
        } else {
            elFallbackWarning.style.color = '#00ff88';
            elFallbackWarning.style.background = 'rgba(0, 255, 136, 0.03)';
        }
    }

    // Telemetria OpenRouter IA (Engenharia Neural & Painel Lateral)
    const elOrModel = document.getElementById('or-telemetry-model');
    const elOrLat = document.getElementById('or-telemetry-latency');
    const elOrConf = document.getElementById('or-telemetry-conf');
    const elOrReasoning = document.getElementById('or-telemetry-reasoning');
    const elOrPayload = document.getElementById('or-telemetry-payload');

    if (elOrModel) elOrModel.textContent = state.OpenRouterModel || '--';
    if (elOrLat) elOrLat.textContent = Number.isFinite(state.OpenRouterLatencyMs) ? `${state.OpenRouterLatencyMs} ms` : '--';
    if (elOrConf) elOrConf.textContent = Number.isFinite(state.OpenRouterLastConfidence) ? `${(state.OpenRouterLastConfidence * 100).toFixed(1)}%` : 'N/D';
    if (elOrReasoning && state.OpenRouterReasoning) elOrReasoning.textContent = state.OpenRouterReasoning;
    if (elOrPayload && state.OpenRouterPayloadSummary) {
        try {
            const parsed = JSON.parse(state.OpenRouterPayloadSummary);
            elOrPayload.textContent = JSON.stringify(parsed, null, 2);
        } catch {
            elOrPayload.textContent = state.OpenRouterPayloadSummary;
        }
    }

    const elOrCycles = document.getElementById('or-brain-cycles');
    const elOrSetups = document.getElementById('or-brain-setups');
    const elOrWr = document.getElementById('or-brain-wr');
    if (elOrCycles) elOrCycles.textContent = Number.isFinite(state.BgCycles) ? state.BgCycles : '--';
    if (elOrSetups) elOrSetups.textContent = Number.isFinite(state.MemorySetups) ? `${state.MemorySetups.toLocaleString()} setups` : '--';
    if (elOrWr) elOrWr.textContent = Number.isFinite(state.BgBestWr) ? `${state.BgBestWr.toFixed(2)}%` : 'N/D';

    // Telemetria do Controlador Master Jarvis AI (Sinapses & Auto-Tuning)
    const elSynLr = document.getElementById('synapse-lr-display');
    const elSynThresh = document.getElementById('synapse-thresh-display');
    const elSynAdvice = document.getElementById('synapse-advice-display');
    if (elSynLr) elSynLr.textContent = Number.isFinite(state.OpenRouterSuggestedLr) ? `${state.OpenRouterSuggestedLr.toFixed(3)} (ReduceLROnPlateau)` : '--';
    if (elSynThresh) elSynThresh.textContent = Number.isFinite(state.OpenRouterOptimalThreshold) ? `${state.OpenRouterOptimalThreshold.toFixed(2)} (Calibrado)` : '--';
    if (elSynAdvice && state.OpenRouterSystemAdvice) elSynAdvice.textContent = state.OpenRouterSystemAdvice;

    // 8. Estrutura e Candlestick Vision
    elMarketStructure.innerText = state.MarketStructure || "--";
    elCandleVisionPattern.innerText = state.CandlestickPattern || "--";
    elCandleVisionDesc.innerText = state.CandlestickDesc || "--";

    // 9. Histórico de Trades
    elSessionStats.innerText = `${state.SessionWins} W / ${state.SessionLosses} L`;
    
    elOperationsList.textContent = '';
    if (state.RecentTrades && state.RecentTrades.length > 0) {
        state.RecentTrades.forEach(trade => {
            const div = document.createElement('div');
            div.className = 'operation-item';

            const resultClass = trade.Outcome === 'WIN' ? 'op-result-win' : 'op-result-loss';
            const descColorClass = trade.Action === 'COMPRA' ? 'text-green' : 'text-red';

            const left = document.createElement('div');
            left.className = 'op-left';
            const badge = document.createElement('span');
            badge.className = 'op-badge';
            badge.textContent = 'AI';
            const time = document.createElement('span');
            time.className = 'op-time';
            time.textContent = trade.Time || '--';
            const desc = document.createElement('span');
            desc.className = 'op-desc';
            desc.appendChild(document.createTextNode((trade.Strategy || '--') + ': '));
            const action = document.createElement('span');
            action.className = descColorClass;
            action.textContent = trade.Action || '--';
            desc.appendChild(action);
            left.appendChild(badge);
            left.appendChild(time);
            left.appendChild(desc);

            const result = document.createElement('span');
            result.className = resultClass;
            result.textContent = trade.Outcome || '--';

            div.appendChild(left);
            div.appendChild(result);
            elOperationsList.appendChild(div);
        });
    } else {
        const empty = document.createElement('div');
        empty.className = 'no-operations';
        empty.textContent = 'Nenhuma operação nesta sessão.';
        elOperationsList.appendChild(empty);
    }

    // 9.5. Sincroniza Métricas de IA e Backtest
    if (state.AiAccuracy > 0) {
        document.getElementById('met-accuracy').innerText = `${state.AiAccuracy.toFixed(2)}%`;
        document.getElementById('met-precision').innerText = `${state.AiPrecision.toFixed(2)}%`;
        document.getElementById('met-recall').innerText = `${state.AiRecall.toFixed(2)}%`;
        document.getElementById('met-f1').innerText = `${state.AiF1Score.toFixed(2)}%`;
        
        document.getElementById('met-tp').innerText = state.AiTP;
        document.getElementById('met-fp').innerText = state.AiFP;
        document.getElementById('met-tn').innerText = state.AiTN;
        document.getElementById('met-fn').innerText = state.AiFN;
        document.getElementById('met-total-tests').innerText = `Exemplos testados: ${state.AiTotalTests} candles`;
    }

    if (state.BacktestResults && state.BacktestResults.length > 0) {
        const tbody = document.querySelector('#backtest-results-table tbody');
        if (tbody) {
            tbody.textContent = '';
            const addCell = (row, text, style) => {
                const td = document.createElement('td');
                td.textContent = text;
                if (style) td.setAttribute('style', style);
                row.appendChild(td);
            };
            const num = (value, digits) => Number.isFinite(value) ? value.toFixed(digits) : '--';
            state.BacktestResults.forEach(res => {
                const tr = document.createElement('tr');
                const profitColor = res.NetProfit >= 0 ? 'var(--neon-green)' : 'var(--neon-red)';
                addCell(tr, res.StrategyName || '--', 'text-align:left;font-weight:bold;');
                addCell(tr, '$' + num(res.InitialBalance, 2));
                addCell(tr, '$' + num(res.FinalBalance, 2));
                addCell(tr, '+$' + num(res.NetProfit, 2) + ' (' + num(res.NetProfitPercent, 2) + '%)', 'color:' + profitColor + ';font-weight:bold;');
                addCell(tr, Number.isFinite(res.TotalTrades) ? String(res.TotalTrades) : '--');
                addCell(tr, num(res.WinRate, 1) + '%');
                addCell(tr, num(res.MaxDrawdown, 2) + '%', 'color:var(--neon-red);');
                tbody.appendChild(tr);
            });
        }
    }

    // 10. Exibe a captura real da corretora quando o backend envia a imagem;
    //     sem captura, mantém o gráfico local de candle como fallback.
    if (elScreenshot && state.ScreenshotBase64) {
        elScreenshot.src = 'data:image/jpeg;base64,' + state.ScreenshotBase64;
        elScreenshot.style.display = 'block';
        canvas.style.display = 'none';
    } else {
        if (elScreenshot) {
            elScreenshot.style.display = 'none';
            elScreenshot.removeAttribute('src');
        }
        canvas.style.display = 'block';
        drawChart();
    }
    // 11. Neural Monitor Updates (delegate to dynamic view)
    updateNeuralView();
}

// Desenha o gráfico de preços no Canvas
function drawChart() {
    if (!lastState || !lastState.RecentCandles || lastState.RecentCandles.length === 0) {
        // Desenha tela vazia
        ctx.clearRect(0, 0, canvas.width, canvas.height);
        ctx.fillStyle = '#5f6368';
        ctx.font = '14px "Share Tech Mono"';
        ctx.textAlign = 'center';
        ctx.fillText("Sem dados gráficos disponíveis.", canvas.width / (2 * window.devicePixelRatio), canvas.height / (2 * window.devicePixelRatio));
        return;
    }

    const candles = lastState.RecentCandles;
    const paddingLeft = 10;
    const paddingRight = 60;
    const paddingTop = 20;
    const paddingBottom = 20;

    const w = canvas.width / window.devicePixelRatio;
    const h = canvas.height / window.devicePixelRatio;

    const graphWidth = w - paddingLeft - paddingRight;
    const graphHeight = h - paddingTop - paddingBottom;

    ctx.clearRect(0, 0, w, h);

    // Calcular valores de mínimo e máximo
    let minPrice = Infinity;
    let maxPrice = -Infinity;

    candles.forEach(c => {
        if (c.Min < minPrice) minPrice = c.Min;
        if (c.Max > maxPrice) maxPrice = c.Max;
    });

    // Margem de segurança de preço nas bordas (5%)
    const priceDiff = maxPrice - minPrice || 2.0;
    minPrice -= priceDiff * 0.05;
    maxPrice += priceDiff * 0.05;

    // Escalonadores
    const getX = (index) => paddingLeft + (index / (candles.length - 1)) * graphWidth;
    const getY = (price) => paddingTop + graphHeight - ((price - minPrice) / (maxPrice - minPrice)) * graphHeight;

    // 1. Desenhar Grid Lines de Preço
    ctx.strokeStyle = 'rgba(255, 255, 255, 0.03)';
    ctx.lineWidth = 1;
    ctx.font = '10px "Share Tech Mono"';
    ctx.fillStyle = '#5f6368';
    ctx.textAlign = 'left';

    const gridLinesCount = 5;
    for (let i = 0; i < gridLinesCount; i++) {
        const pct = i / (gridLinesCount - 1);
        const price = maxPrice - pct * (maxPrice - minPrice);
        const y = getY(price);
        
        // Linha
        ctx.beginPath();
        ctx.moveTo(paddingLeft, y);
        ctx.lineTo(w - paddingRight, y);
        ctx.stroke();

        // Texto Preço
        ctx.fillText(`$${price.toFixed(2)}`, w - paddingRight + 5, y + 4);
    }

    // 2. Desenhar as Médias Móveis (se calculadas)
    // EMA Curta (Cyan)
    ctx.beginPath();
    ctx.lineWidth = 1.5;
    ctx.strokeStyle = 'rgba(0, 229, 255, 0.5)';
    let firstEmaShort = true;
    candles.forEach((c, idx) => {
        if (c.EmaShort != null) {
            const x = getX(idx);
            const y = getY(c.EmaShort);
            if (firstEmaShort) {
                ctx.moveTo(x, y);
                firstEmaShort = false;
            } else {
                ctx.lineTo(x, y);
            }
        }
    });
    ctx.stroke();

    // EMA Longa (Magenta)
    ctx.beginPath();
    ctx.lineWidth = 1.5;
    ctx.strokeStyle = 'rgba(255, 94, 255, 0.5)';
    let firstEmaLong = true;
    candles.forEach((c, idx) => {
        if (c.EmaLong != null) {
            const x = getX(idx);
            const y = getY(c.EmaLong);
            if (firstEmaLong) {
                ctx.moveTo(x, y);
                firstEmaLong = false;
            } else {
                ctx.lineTo(x, y);
            }
        }
    });
    ctx.stroke();

    // 3. Desenhar Velas (Candlesticks)
    const candleWidth = Math.max(2, (graphWidth / candles.length) * 0.7);

    candles.forEach((c, idx) => {
        const x = getX(idx);
        const yOpen = getY(c.Open);
        const yClose = getY(c.Close);
        const yMin = getY(c.Min);
        const yMax = getY(c.Max);

        const isGreen = c.Close >= c.Open;
        const color = isGreen ? '#00ff88' : '#ff4a5a';

        ctx.strokeStyle = color;
        ctx.fillStyle = color;
        ctx.lineWidth = 1.5;

        // Wick (Sombra)
        ctx.beginPath();
        ctx.moveTo(x, yMin);
        ctx.lineTo(x, yMax);
        ctx.stroke();

        // Body (Corpo)
        const top = Math.min(yOpen, yClose);
        const bottom = Math.max(yOpen, yClose);
        const bodyHeight = Math.max(1, bottom - top);

        if (isGreen) {
            // Corpo de Alta (Pode ser preenchido ou oco, preenchido com glow fica melhor)
            ctx.shadowBlur = 4;
            ctx.shadowColor = 'rgba(0, 255, 136, 0.4)';
            ctx.fillRect(x - candleWidth / 2, top, candleWidth, bodyHeight);
        } else {
            // Corpo de Baixa
            ctx.shadowBlur = 4;
            ctx.shadowColor = 'rgba(255, 74, 90, 0.4)';
            ctx.fillRect(x - candleWidth / 2, top, candleWidth, bodyHeight);
        }
        ctx.shadowBlur = 0; // Desativa glow para o restante
    });

    // 4. Efeito de Linha de Varredura Laser de Radar (Scanner Overlay)
    const time = Date.now() / 1000;
    const scanY = paddingTop + (0.5 + 0.5 * Math.sin(time * 2)) * graphHeight;
    ctx.strokeStyle = 'rgba(0, 255, 136, 0.08)';
    ctx.lineWidth = 2;
    ctx.beginPath();
    ctx.moveTo(paddingLeft, scanY);
    ctx.lineTo(w - paddingRight, scanY);
    ctx.stroke();

    // Gradiente abaixo da linha laser
    const grad = ctx.createLinearGradient(0, scanY - 15, 0, scanY + 15);
    grad.addColorStop(0, 'transparent');
    grad.addColorStop(0.5, 'rgba(0, 255, 136, 0.04)');
    grad.addColorStop(1, 'transparent');
    ctx.fillStyle = grad;
    ctx.fillRect(paddingLeft, scanY - 15, graphWidth, 30);
}

// Update neural engineering view
function updateNeuralView() {
    if (!lastState || !contentNeural || !contentNeural.classList.contains('active')) return;
    renderSynapseMeshCanvas(lastState);
    ensureMeshLoop();
}

// Uma única cadeia requestAnimationFrame para o grafo neural (sem loops duplicados).
function ensureMeshLoop() {
    if (meshAnimFrameId !== null || !contentNeural || !contentNeural.classList.contains('active')) return;
    const tick = () => {
        if (!contentNeural.classList.contains('active') || !lastState) {
            meshAnimFrameId = null;
            return;
        }
        renderSynapseMeshCanvas(lastState);
        meshAnimFrameId = requestAnimationFrame(tick);
    };
    meshAnimFrameId = requestAnimationFrame(tick);
}

// Fallback JS-side feature labels when backend does not send them
function CandleFeatureExtractor_FeatureLabels() {
    return ['Corpo/Range', 'SombraSup', 'SombraInf', 'Alta/Baixa', 'Gap %', 'CorpoAnt', 'Tendencia3', 'Tendencia6', 'VolumeRel', 'Range %'];
}

// Draw Loss Chart (Curva de Aprendizado) — accepts loss data array
function drawLossChart(data) {
    if (!lossCanvas || !lossCtx) return;
    const w = lossCanvas.width / window.devicePixelRatio;
    const h = lossCanvas.height / window.devicePixelRatio;

    lossCtx.clearRect(0, 0, w, h);

    if (!data || data.length < 2) {
        lossCtx.fillStyle = '#5f6368';
        lossCtx.font = '14px "Share Tech Mono"';
        lossCtx.textAlign = 'center';
        lossCtx.fillText("Sem dados de treinamento disponíveis.", w / 2, h / 2);
        return;
    }
    const padding = { top: 20, bottom: 25, left: 10, right: 15 };
    const graphW = w - padding.left - padding.right;
    const graphH = h - padding.top - padding.bottom;

    let minVal = Math.min(...data);
    let maxVal = Math.max(...data);
    const range = maxVal - minVal || 0.1;
    minVal -= range * 0.05;
    maxVal += range * 0.05;

    // Grid
    lossCtx.strokeStyle = 'rgba(255,255,255,0.03)';
    lossCtx.lineWidth = 1;
    for (let i = 0; i < 4; i++) {
        const y = padding.top + (i / 3) * graphH;
        lossCtx.beginPath();
        lossCtx.moveTo(padding.left, y);
        lossCtx.lineTo(w - padding.right, y);
        lossCtx.stroke();
    }

    // Loss line
    lossCtx.beginPath();
    lossCtx.strokeStyle = '#ffb703';
    lossCtx.lineWidth = 2;
    lossCtx.shadowBlur = 6;
    lossCtx.shadowColor = 'rgba(255, 183, 3, 0.4)';
    for (let i = 0; i < data.length; i++) {
        const x = padding.left + (i / (data.length - 1)) * graphW;
        const y = padding.top + graphH - ((data[i] - minVal) / (maxVal - minVal)) * graphH;
        if (i === 0) lossCtx.moveTo(x, y);
        else lossCtx.lineTo(x, y);
    }
    lossCtx.stroke();
    lossCtx.shadowBlur = 0;

    // Labels
    lossCtx.fillStyle = '#5f6368';
    lossCtx.font = '10px "Share Tech Mono"';
    lossCtx.textAlign = 'left';
    lossCtx.fillText(`Min: ${minVal.toFixed(6)}`, padding.left, h - 2);
    lossCtx.textAlign = 'right';
    lossCtx.fillText(`Max: ${maxVal.toFixed(6)}`, w - padding.right, h - 2);

    // Current loss value
    const lastVal = data[data.length - 1];
    lossCtx.textAlign = 'center';
    lossCtx.fillStyle = '#ffb703';
    lossCtx.font = '11px "Share Tech Mono"';
    lossCtx.fillText(`Loss atual: ${lastVal.toFixed(6)}`, w / 2, padding.top - 4);
}

// Renderizador do Grafo Neural Interativo & Sinapses (CONEXÕES & SINAPSES IA)
function renderSynapseMeshCanvas(state) {
    const canvas = document.getElementById('synapses-mesh-canvas');
    if (!canvas) return;
    const ctx = canvas.getContext('2d');
    const w = canvas.offsetWidth || 800;
    const h = canvas.offsetHeight || 380;
    if (canvas.width !== w || canvas.height !== h) {
        canvas.width = w;
        canvas.height = h;
    }

    ctx.clearRect(0, 0, w, h);

    // Grid de Fundo Cyberpunk
    ctx.strokeStyle = 'rgba(0, 255, 136, 0.05)';
    ctx.lineWidth = 1;
    for (let x = 0; x < w; x += 40) {
        ctx.beginPath(); ctx.moveTo(x, 0); ctx.lineTo(x, h); ctx.stroke();
    }
    for (let y = 0; y < h; y += 40) {
        ctx.beginPath(); ctx.moveTo(0, y); ctx.lineTo(w, y); ctx.stroke();
    }

    const t = Date.now() * 0.002;

    const nodes = [
        // Layer 0: Inputs (Features de Entrada)
        { id: 'i1', x: w * 0.1, y: h * 0.15, label: 'RSI 14', col: '#00ffcc' },
        { id: 'i2', x: w * 0.1, y: h * 0.30, label: 'MACD Hist', col: '#00ffcc' },
        { id: 'i3', x: w * 0.1, y: h * 0.45, label: 'ADX Força', col: '#00ffcc' },
        { id: 'i4', x: w * 0.1, y: h * 0.60, label: 'Bollinger', col: '#00ffcc' },
        { id: 'i5', x: w * 0.1, y: h * 0.75, label: 'Candles 5m', col: '#ffaa00' },
        { id: 'i6', x: w * 0.1, y: h * 0.90, label: 'Volume', col: '#ffaa00' },

        // Layer 1: Hidden NN1 (Indicadores)
        { id: 'h1_1', x: w * 0.3, y: h * 0.2, label: 'NN1 (16)', col: '#00e5ff' },
        { id: 'h1_2', x: w * 0.3, y: h * 0.4, label: 'NN1 (8)', col: '#00e5ff' },
        { id: 'h1_3', x: w * 0.3, y: h * 0.6, label: 'NN1 Weight', col: '#00e5ff' },
        { id: 'h1_4', x: w * 0.3, y: h * 0.8, label: 'NN1 Bias', col: '#00e5ff' },

        // Layer 2: Hidden NN2 (Velas)
        { id: 'h2_1', x: w * 0.5, y: h * 0.25, label: 'NN2 (16)', col: '#ffea00' },
        { id: 'h2_2', x: w * 0.5, y: h * 0.50, label: 'NN2 (8)', col: '#ffea00' },
        { id: 'h2_3', x: w * 0.5, y: h * 0.75, label: 'NN2 Weight', col: '#ffea00' },

        // Layer 3: OpenRouter Master AI Core Node
        { id: 'master', x: w * 0.72, y: h * 0.5, label: 'JARVIS OPENROUTER IA MASTER', col: '#ffea00', isMaster: true },

        // Layer 4: Signal Output
        { id: 'out_buy', x: w * 0.9, y: h * 0.25, label: 'COMPRA (BUY)', col: '#00ff44' },
        { id: 'out_hold', x: w * 0.9, y: h * 0.50, label: 'MANTER (HOLD)', col: '#ffaa00' },
        { id: 'out_sell', x: w * 0.9, y: h * 0.75, label: 'VENDA (SELL)', col: '#ff0044' }
    ];

    const connections = [];

    // Inputs -> Hidden NN1 & NN2
    nodes.filter(n => n.id.startsWith('i')).forEach(inNode => {
        nodes.filter(n => n.id.startsWith('h1_')).forEach(h1Node => {
            connections.push({ from: inNode, to: h1Node, color: 'rgba(0, 229, 255, 0.25)' });
        });
        nodes.filter(n => n.id.startsWith('h2_')).forEach(h2Node => {
            connections.push({ from: inNode, to: h2Node, color: 'rgba(255, 234, 0, 0.25)' });
        });
    });

    // Hidden -> OpenRouter Master
    const masterNode = nodes.find(n => n.id === 'master');
    nodes.filter(n => n.id.startsWith('h1_') || n.id.startsWith('h2_')).forEach(hNode => {
        connections.push({ from: hNode, to: masterNode, color: 'rgba(255, 234, 0, 0.5)', width: 2 });
    });

    // OpenRouter Master -> Signal Outputs
    nodes.filter(n => n.id.startsWith('out_')).forEach(outNode => {
        const isSelectedSignal = state && state.CurrentSignal && outNode.label.includes(state.CurrentSignal);
        connections.push({
            from: masterNode,
            to: outNode,
            color: isSelectedSignal ? 'rgba(0, 255, 68, 0.9)' : 'rgba(255, 255, 255, 0.15)',
            width: isSelectedSignal ? 3.5 : 1
        });
    });

    // Desenha as Feixes Sinápticos
    connections.forEach(c => {
        ctx.strokeStyle = c.color;
        ctx.lineWidth = c.width || 1;
        ctx.beginPath();
        ctx.moveTo(c.from.x, c.from.y);
        ctx.lineTo(c.to.x, c.to.y);
        ctx.stroke();

        // Partículas Sinápticas Flutuantes
        const progress = (t * 0.6 + (c.from.x * 0.01 + c.from.y * 0.01)) % 1.0;
        const px = c.from.x + (c.to.x - c.from.x) * progress;
        const py = c.from.y + (c.to.y - c.from.y) * progress;

        ctx.fillStyle = c.color.replace('0.25', '1.0').replace('0.15', '0.8').replace('0.5', '1.0');
        ctx.beginPath();
        ctx.arc(px, py, c.width ? 4 : 2.5, 0, Math.PI * 2);
        ctx.fill();
    });

    // Desenha os Neurônios (Nós)
    nodes.forEach(n => {
        const pulseRadius = n.isMaster ? 18 + Math.sin(t * 3) * 4 : 9 + Math.sin(t * 2 + n.x) * 1.5;

        // Efeito Glow Neon
        const gradient = ctx.createRadialGradient(n.x, n.y, 2, n.x, n.y, pulseRadius * 2.2);
        gradient.addColorStop(0, n.col);
        gradient.addColorStop(1, 'transparent');
        ctx.fillStyle = gradient;
        ctx.beginPath();
        ctx.arc(n.x, n.y, pulseRadius * 2.2, 0, Math.PI * 2);
        ctx.fill();

        // Corpo do Neurônio
        ctx.fillStyle = n.col;
        ctx.beginPath();
        ctx.arc(n.x, n.y, pulseRadius, 0, Math.PI * 2);
        ctx.fill();

        ctx.strokeStyle = '#ffffff';
        ctx.lineWidth = n.isMaster ? 2 : 1;
        ctx.stroke();

        // Rótulo do Neurônio
        ctx.fillStyle = '#e0e0e0';
        ctx.font = n.isMaster ? 'bold 11px "Share Tech Mono", monospace' : '9px "Share Tech Mono", monospace';
        ctx.textAlign = 'center';
        ctx.fillText(n.label, n.x, n.y + pulseRadius + 14);
    });

}

// Inicia conexão na carga
connect();

