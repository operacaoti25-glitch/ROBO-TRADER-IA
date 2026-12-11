using System.Text.Json.Serialization;
using RoboTrader.Trading;

namespace RoboTrader.Models
{
    public enum CandlePatternType
    {
        None,
        Doji,
        DragonflyDoji,
        GravestoneDoji,
        SpinningTop,
        ShortDay,
        LongDay,
        Marubozu,
        Hammer,
        InvertedHammer,
        ShootingStar,
        HangingMan,
        BullishForceCandle,
        BearishForceCandle,
        LongLowerShadow,
        LongUpperShadow,
        BullishEngulfing,
        BearishEngulfing,
        BullishHarami,
        BearishHarami,
        BullishHaramiCross,
        BearishHaramiCross,
        DarkCloudCover,
        PiercingLine,
        BullishKicker,
        BearishKicker,
        TweezerTop,
        TweezerBottom,
        ThreeBlackCrows,
        ThreeWhiteSoldiers,
        ThreeInsideUp,
        ThreeOutsideDown,
        MorningStarDoji,
        EveningStarDoji,
        AbandonedBabyBullish,
        AbandonedBabyBearish,
        UpsideGapTwoCrows,
        BullishTasukiGap,
        BearishTasukiGap,
        RisingThreeMethods,
        FallingThreeMethods,
        BullishStrike,
        BearishStrike,
        StickSandwich,
        BullishIslandReversal,
        BearishIslandReversal
    }

    public enum PatternReliability
    {
        Alta,
        Media,
        Baixa
    }

    public class CandlestickPatternInfo
    {
        [JsonPropertyName("Type")]
        public CandlePatternType Type { get; set; } = CandlePatternType.None;

        [JsonPropertyName("Name")]
        public string Name { get; set; } = "PADRÃO NÃO IDENTIFICADO";

        [JsonPropertyName("Description")]
        public string Description { get; set; } = "Análise técnica padrão. Sem formação clássica proeminente.";

        [JsonPropertyName("Signal")]
        public TradeAction Signal { get; set; } = TradeAction.Hold;

        [JsonPropertyName("Reliability")]
        public PatternReliability Reliability { get; set; } = PatternReliability.Baixa;

        [JsonPropertyName("Score")]
        public int Score => Reliability switch
        {
            PatternReliability.Alta => 3,
            PatternReliability.Media => 2,
            PatternReliability.Baixa => 1,
            _ => 0
        };

        public static CandlestickPatternInfo Empty =>
            new CandlestickPatternInfo
            {
                Type = CandlePatternType.None,
                Name = "PADRÃO NÃO IDENTIFICADO",
                Description = "Análise técnica padrão. Sem formação clássica proeminente.",
                Signal = TradeAction.Hold,
                Reliability = PatternReliability.Baixa
            };
    }
}
