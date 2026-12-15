using System;
using System.Collections.Generic;
using System.Linq;

namespace Tiisu.Core;

/// <summary>
/// 限定牌组测试模式（HonorLimited）的判和/计分。
/// 只统计字牌与七对相关项，不进入 ike.json 的普通役种表。
/// </summary>
public sealed partial class WinChecker
{
    private const string HonorIdSevenPairs = "seven_pairs";
    private const string HonorIdFourPairs = "four_pairs_seven";
    private const string HonorIdBigSeven = "big_seven";
    private const string HonorIdDragonPung = "honor_dragon_pung";
    private const string HonorIdBigDragons = "big_three_dragons";
    private const string HonorIdSmallDragons = "small_three_dragons";
    private const string HonorIdSelfWindPung = "honor_self_wind_pung";
    private const string HonorIdOpponentWindPung = "honor_opponent_wind_pung";
    private const string HonorIdSelfWindPair = "honor_self_wind_pair";
    private const string HonorIdOpponentWindPair = "honor_opponent_wind_pair";
    private const string HonorIdBigFourWinds = "big_four_winds";
    private const string HonorIdSmallFourWinds = "small_four_winds";

    private WinResult CheckHonorLimited(
        IReadOnlyList<Tile> hand,
        bool selfDraw,
        bool hasCalled,
        int ankanCount,
        int minkanCount,
        IReadOnlyList<Meld> melds,
        Tile? winTile,
        WinContext? context)
    {
        _ = selfDraw;
        _ = hasCalled;
        _ = ankanCount;
        _ = minkanCount;
        _ = winTile;

        var meldTiles = new List<Tile>();
        foreach (var meld in melds)
        {
            meldTiles.AddRange(meld.Tiles);
        }

        int kongCount = melds.Count(m => m.Tiles.Count == 4);
        var fullHand = new List<Tile>(hand.Count + meldTiles.Count);
        fullHand.AddRange(hand);
        fullHand.AddRange(meldTiles);
        if (fullHand.Count != 14 + kongCount)
        {
            return NotFormed();
        }

        // 七对必须先判：本模式没有普通形状役，七对是独立形态。
        if (melds.Count == 0 && IsSevenPairs(fullHand))
        {
            return CheckHonorLimitedSevenPairs(fullHand, context);
        }

        int need = 4 - melds.Count;
        if (need < 0 || hand.Count != need * 3 + 2)
        {
            return NotFormed();
        }

        var split = SplitStandard(hand);
        if (!split.Success)
        {
            return NotFormed();
        }

        var groups = new List<Group>(melds.Count + split.Groups.Count);
        foreach (var meld in melds)
        {
            groups.Add(meld.ToGroup());
        }

        groups.AddRange(split.Groups);

        int formed = groups.Count(g => g.Kind != GroupKind.Pair);
        if (formed != 4)
        {
            return NotFormed();
        }

        return CheckHonorLimitedStandard(groups, context);
    }

    private WinResult CheckHonorLimitedSevenPairs(IReadOnlyList<Tile> fullHand, WinContext? context)
    {
        // 大七星：全部字牌的七对。固定 14，不叠任何东西。
        if (IsSevenHonors(fullHand))
        {
            return HonorFixed(14, "大七星", HonorIdBigSeven, HandKind.SevenPairs);
        }

        int fourKinds = CountFourOfAKind(fullHand);
        if (fourKinds >= 2)
        {
            return NotFormed();
        }

        if (fourKinds == 1)
        {
            // 四子七对固定 8，不叠风牌对。
            return HonorFixed(8, "四子七对", HonorIdFourPairs, HandKind.SevenPairs);
        }

        var yaku = new List<YakuResult>
        {
            new() { Name = "七对子", Fu = 7, Id = HonorIdSevenPairs },
        };
        int total = 7;

        var counts = TileCounts.Create(fullHand);
        for (int num = 1; num <= 4; num++)
        {
            if (counts[TileCounts.Index(Suit.Honor, num)] != 2)
            {
                continue;
            }

            int fu = HonorWindValue(num, context, pair: true);
            if (fu <= 0)
            {
                continue;
            }

            total += fu;
            yaku.Add(new YakuResult
            {
                Name = HonorWindName(num, context, pair: true),
                Fu = fu,
                Id = IsSelfWind(num, context) ? HonorIdSelfWindPair : HonorIdOpponentWindPair,
            });
        }

        return HonorResult(total, yaku, HandKind.SevenPairs);
    }

    private WinResult CheckHonorLimitedStandard(IReadOnlyList<Group> groups, WinContext? context)
    {
        var pungs = groups.Where(g => g.Kind == GroupKind.Pung).ToList();
        var pair = groups.FirstOrDefault(g => g.Kind == GroupKind.Pair);

        var windPungs = pungs.Where(g => g.First.IsHonor && g.First.Num <= 4).ToList();
        var dragonPungs = pungs.Where(g => g.First.IsHonor && g.First.Num >= 5).ToList();

        bool bigFourWinds = windPungs.Count == 4;
        bool smallFourWinds = windPungs.Count == 3
            && pair is not null
            && pair.First.IsHonor
            && pair.First.Num <= 4;

        // 大/小四喜是固定总分，不再叠龙刻、风刻或其他项。
        if (bigFourWinds)
        {
            return HonorFixed(16, "大四喜", HonorIdBigFourWinds, HandKind.StandardHand);
        }

        if (smallFourWinds)
        {
            return HonorFixed(8, "小四喜", HonorIdSmallFourWinds, HandKind.StandardHand);
        }

        var yaku = new List<YakuResult>();
        int total = 0;

        // 龙刻：大/小三元只是三个/两个龙刻的合计，不另加高档。
        if (dragonPungs.Count >= 3)
        {
            total += 3;
            yaku.Add(new YakuResult { Name = "大三元", Fu = 3, Id = HonorIdBigDragons });
        }
        else if (dragonPungs.Count == 2
                 && pair is not null
                 && pair.First.IsHonor
                 && pair.First.Num >= 5)
        {
            total += 2;
            yaku.Add(new YakuResult { Name = "小三元", Fu = 2, Id = HonorIdSmallDragons });
        }
        else
        {
            foreach (var _ in dragonPungs)
            {
                total += 1;
                yaku.Add(new YakuResult { Name = "龙刻", Fu = 1, Id = HonorIdDragonPung });
            }
        }

        // 风刻：只算刻子，不算雀头；自风 2、对风 1；门风=场风时按 4。
        foreach (var pung in windPungs)
        {
            int num = pung.First.Num;
            int fu = HonorWindValue(num, context, pair: false);
            if (fu <= 0)
            {
                continue;
            }

            total += fu;
            yaku.Add(new YakuResult
            {
                Name = HonorWindName(num, context, pair: false),
                Fu = fu,
                Id = IsSelfWind(num, context) ? HonorIdSelfWindPung : HonorIdOpponentWindPung,
            });
        }

        return HonorResult(total, yaku, HandKind.StandardHand);
    }

    private static WinResult HonorResult(int total, List<YakuResult> yaku, HandKind kind)
    {
        return new WinResult
        {
            Success = true,
            TotalFu = total,
            ThresholdFu = 0,
            ActiveYaku = yaku,
            HandType = kind,
            SevenHonors = false,
        };
    }

    private static WinResult HonorFixed(int fu, string name, string id, HandKind kind) =>
        new()
        {
            Success = true,
            TotalFu = fu,
            ThresholdFu = 0,
            ActiveYaku = new[] { new YakuResult { Name = name, Fu = fu, Id = id } },
            HandType = kind,
            SevenHonors = false,
        };

    private static bool IsSelfWind(int num, WinContext? context)
    {
        int seat = WindNumber(context?.SeatWind);
        int round = WindNumber(context?.RoundWind);
        return num == seat || num == round;
    }

    private static int HonorWindValue(int num, WinContext? context, bool pair)
    {
        int seat = WindNumber(context?.SeatWind);
        int round = WindNumber(context?.RoundWind);
        if (num == seat && num == round)
        {
            // 门风 = 场风：标准型按 4；七对按 2（七对只按自风对算）。
            return pair ? 2 : 4;
        }

        if (num == seat || num == round)
        {
            return 2;
        }

        return pair ? 1 : 1;
    }

    private static string HonorWindName(int num, WinContext? context, bool pair)
    {
        bool self = IsSelfWind(num, context);
        return pair
            ? self ? "自风对" : "对风对"
            : self ? "自风刻" : "对风刻";
    }
}
