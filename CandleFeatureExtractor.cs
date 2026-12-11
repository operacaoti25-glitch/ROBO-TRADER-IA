using System;
using System.Collections.Generic;
using System.Linq;
using RoboTrader.Models;

namespace RoboTrader.Indicators
{
    public static class CandleFeatureExtractor
    {
        public const int FeatureCount = 10;

        private static string[] _featureLabels = new[]
        {
            "Corpo/Range",    // bodyRatio
            "SombraSup",      // upperWickRatio
            "SombraInf",      // lowerWickRatio
            "Alta/Baixa",     // isBullish (0/1)
            "Gap %",          // gapPct
            "CorpoAnt",       // prevBodyRatio
            "Tendencia3",     // trend3
            "Tendencia6",     // trend6
            "VolumeRel",      // volumeRatio
            "Range %"         // rangePct
        };

        public static string[] FeatureLabels => _featureLabels;

        public static double[] Extract(List<Candle> candles, int index)
        {
            if (index < 6 || index >= candles.Count)
                return null;

            var c = candles[index];
            decimal rangeDec = c.High - c.Low;
            if (rangeDec < 0.0001m) rangeDec = 0.0001m;
            double range = (double)rangeDec;

            double body = (double)Math.Abs(c.Close - c.Open);
            double bodyRatio = body / (double)range;

            double upperWick = (double)(c.High - Math.Max(c.Open, c.Close));
            double upperWickRatio = upperWick / (double)range;

            double lowerWick = (double)(Math.Min(c.Open, c.Close) - c.Low);
            double lowerWickRatio = lowerWick / (double)range;

            int isBullish = c.Close > c.Open ? 1 : 0;

            var prev = candles[index - 1];
            double gapPct = prev.Close != 0
                ? (double)(c.Open - prev.Close) / (double)prev.Close
                : 0.0;

            double prevRange = (double)(prev.High - prev.Low);
            double prevBody = (double)Math.Abs(prev.Close - prev.Open);
            double prevBodyRatio = prevRange > 0.0001 ? prevBody / prevRange : 0.5;

            int trend3 = 0;
            for (int i = index - 2; i <= index; i++)
            {
                if (i >= 1)
                    trend3 += candles[i].Close > candles[i - 1].Close ? 1 : -1;
            }

            int trend6 = 0;
            for (int i = index - 5; i <= index; i++)
            {
                if (i >= 1)
                    trend6 += candles[i].Close > candles[i - 1].Close ? 1 : -1;
            }

            double volSum = 0;
            int volCount = 0;
            for (int i = Math.Max(0, index - 6); i < index; i++)
            {
                volSum += (double)candles[i].Volume;
                volCount++;
            }
            double avgVol = volCount > 0 ? volSum / volCount : 1.0;
            double volumeRatio = avgVol > 0 ? (double)c.Volume / avgVol : 1.0;

            double rangePct = (double)range / (double)c.Close;

            return new double[]
            {
                bodyRatio,
                upperWickRatio,
                lowerWickRatio,
                isBullish,
                gapPct,
                prevBodyRatio,
                trend3,
                trend6,
                volumeRatio,
                rangePct
            };
        }

        public static double[][] ExtractAll(List<Candle> candles)
        {
            var results = new List<double[]>();
            for (int i = 0; i < candles.Count; i++)
            {
                var f = Extract(candles, i);
                if (f != null)
                    results.Add(f);
            }
            return results.ToArray();
        }
    }
}
