using System;

namespace RoboTrader.Trading
{
    public static class SignalConfirmer
    {
        private static TradeAction _lastSignal = TradeAction.Hold;
        private static DateTime _signalStartTime = DateTime.MinValue;
        private static bool _isConfirmed = false;
        private static readonly TimeSpan ConfirmWindow = TimeSpan.FromSeconds(10);

        public static int ConfirmSeconds => (int)ConfirmWindow.TotalSeconds;

        /// <summary>
        /// Feed a new signal from the strategy. Returns the confirmed action:
        /// - If signal == Hold → always Hold
        /// - If signal == Buy/Sell and stays same for 10s → returns Buy/Sell
        /// - If signal changed before 10s → returns Hold (resets timer)
        /// </summary>
        public static TradeAction Update(TradeAction newSignal)
        {
            var now = DateTime.UtcNow;

            if (newSignal == TradeAction.Hold)
            {
                _lastSignal = TradeAction.Hold;
                _isConfirmed = false;
                return TradeAction.Hold;
            }

            if (newSignal != _lastSignal)
            {
                // Signal changed — reset timer, don't confirm
                _lastSignal = newSignal;
                _signalStartTime = now;
                _isConfirmed = false;
                return TradeAction.Hold;
            }

            // Same Buy/Sell signal as before
            if (now - _signalStartTime >= ConfirmWindow)
            {
                _isConfirmed = true;
                return newSignal;
            }

            // Still within confirmation window
            _isConfirmed = false;
            return TradeAction.Hold;
        }

        /// <summary>
        /// Whether the current signal has been confirmed.
        /// </summary>
        public static bool IsConfirmed => _isConfirmed;

        /// <summary>
        /// The signal being tracked (Buy/Sell) even if not yet confirmed.
        /// </summary>
        public static TradeAction CurrentSignal => _lastSignal;

        /// <summary>
        /// Seconds remaining (or 0 if confirmed/Hold).
        /// </summary>
        public static int SecondsRemaining
        {
            get
            {
                if (_lastSignal == TradeAction.Hold || _isConfirmed)
                    return 0;
                var elapsed = DateTime.UtcNow - _signalStartTime;
                var remaining = ConfirmWindow - elapsed;
                return remaining.TotalSeconds > 0 ? (int)Math.Ceiling(remaining.TotalSeconds) : 0;
            }
        }

        /// <summary>
        /// Reset the confirmer (e.g. on restart).
        /// </summary>
        public static void Reset()
        {
            _lastSignal = TradeAction.Hold;
            _signalStartTime = DateTime.MinValue;
            _isConfirmed = false;
        }
    }
}
