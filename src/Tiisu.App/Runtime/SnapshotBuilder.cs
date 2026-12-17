using System;
using Tiisu.Localization;
using System.Collections.Generic;
using System.Text;
using Tiisu.App.Table;
using Tiisu.Core;
using Tiisu.Engine;
using Tiisu.Engine.Ai;

namespace Tiisu.App.Runtime;

/// <summary>
/// 把 <see cref="MahjongEngine"/> 的当前状态投影成 UI 用的不可变 <see cref="TableViewModel"/>。
/// UI 线程只碰这个快照，绝不触碰引擎对象。
/// <para>牌 id 用牌面图集的「数字在前」记号（1m / 5z）；引擎内部的 <see cref="Tile.Id"/> 是 m1 / z5。</para>
/// </summary>
public static class SnapshotBuilder
{
    private static readonly string[] WindNames = { "东", "南", "西", "北" };
    private static readonly Settings DefaultSettings = new();

    /// <summary>暗杠在对局中翻开的牌位：第 2、4 张（0 基索引）。</summary>
    private static readonly int[] AnkanFaceUpIndices = { 1, 3 };

    public static TableViewModel Build(
        MahjongEngine engine,
        string phase,
        HumanAction actions,
        IReadOnlyList<string>? actionLabels,
        string? message,
        Settings? settings,
        IReadOnlyList<string>? aiLevels = null,
        TenpaiHintCache? tenpaiCache = null,
        IReadOnlyList<int>? reactionMs = null,
        IReadOnlyList<double>? pressures = null,
        IReadOnlyList<string>? archetypes = null,
        bool? hasAnkanHint = null,
        bool? hasKakanHint = null,
        WinResult? winHintResult = null)
    {
        ArgumentNullException.ThrowIfNull(engine);

        var seats = new SeatView[MahjongEngine.PlayerCount];
        for (int i = 0; i < MahjongEngine.PlayerCount; i++)
        {
            var player = engine.Players[i];
            bool self = player.IsHuman;
            bool reveal = engine.RevealHands || self;

            var hand = reveal ? new TileView[player.Hand.Count] : Array.Empty<TileView>();
            if (reveal)
            {
                for (int h = 0; h < hand.Length; h++)
                {
                    hand[h] = new TileView(TileNotation.AtlasId(player.Hand[h]));
                }
            }

            var melds = new MeldView[player.Melds.Count];
            bool afterWin = phase is "round_end" or "match_over" || engine.RevealHands;
            for (int m = 0; m < melds.Length; m++)
            {
                var meld = player.Melds[m];
                var tiles = new TileView[meld.Tiles.Count];
                for (int t = 0; t < tiles.Length; t++)
                {
                    tiles[t] = new TileView(TileNotation.AtlasId(meld.Tiles[t]));
                }

                bool ankan = meld.Type == MeldType.Ankan;
                melds[m] = new MeldView
                {
                    Type = meld.Type.Wire(),
                    Tiles = tiles,
                    ClaimedIndex = meld.ClaimedIndex,

                    // 暗杠：对局中只翻第 2、4 张（索引 1、3）；结算态全部翻开。
                    RevealedTiles = ankan && !afterWin ? AnkanFaceUpIndices : null,
                    RevealedAfterWin = ankan && afterWin,
                };
            }

            var discards = new TileView[player.Discards.Count];
            for (int d = 0; d < discards.Length; d++)
            {
                discards[d] = new TileView(TileNotation.AtlasId(player.Discards[d]));
            }

            TileView? lastDiscard = null;
            for (int k = engine.RoundDiscards.Count - 1; k >= 0; k--)
            {
                if (engine.RoundDiscards[k].PlayerIndex == i)
                {
                    lastDiscard = new TileView(TileNotation.AtlasId(engine.RoundDiscards[k].Tile));
                    break;
                }
            }

            int thinkMs = reactionMs is { } reactions && i < reactions.Count ? reactions[i] : 0;
            double pressure = pressures is { } values && i < values.Count ? values[i] : 0.0;
            seats[i] = new SeatView
            {
                Index = i,
                Name = player.Name,
                Wind = WindNames[(int)player.SeatWind % 4],
                Score = engine.Scores[i],
                PaceBand = thinkMs > 0 ? AiPacing.Band(thinkMs) : string.Empty,
                ThinkMs = thinkMs,
                Pressure = pressure,
                Archetype = archetypes is { } roles && i < roles.Count ? roles[i] : string.Empty,
                IsDealer = player.IsDealer,
                IsHuman = player.IsHuman,
                IsTurn = engine.TurnIndex == i && engine.State is not (EngineState.Idle or EngineState.Ended),
                IsCalled = player.IsCalled,
                Noten = i < engine.FlowTenpai.Count && !engine.FlowTenpai[i],
                HandCount = player.Hand.Count,
                Hand = hand,
                LegalHand = self && player.IsCalled ? LegalDiscards(engine, player) : Array.Empty<bool>(),
                DrawnTileId = self && player.LastDraw is Tile drawnTile ? TileNotation.AtlasId(drawnTile) : null,
                DrawnIndex = self ? DrawnIndexIn(player) : -1,
                Melds = melds,
                Discards = discards,
                LastDiscard = lastDiscard,
            };
        }

        bool revealHands = engine.RevealHands;
        var rinshan = new List<TileView>(engine.Rinshan.Count);
        foreach (var tile in engine.Rinshan)
        {
            if (tile is not Tile value)
            {
                continue;
            }

            bool show = revealHands || (settings?.ShowMa ?? false);
            rinshan.Add(new TileView(TileNotation.AtlasId(value), Hidden: !show));
        }

        bool hasAnkan = false;
        bool hasKakan = false;
        for (int i = 0; i < MahjongEngine.PlayerCount; i++)
        {
            var player = engine.Players[i];
            if (!player.IsHuman)
            {
                continue;
            }

            hasAnkan = hasAnkanHint ?? (AiPlayer.CanAnkan(player.Hand) is Tile ankan
                && (!player.IsCalled || engine.CallAllowsAnkan(player, ankan, out _)));
            if (!hasAnkan)
            {
                hasKakan = hasKakanHint ?? (AiPlayer.CanKakan(player.Hand, player.Melds) is Tile kakan
                    && (!player.IsCalled || engine.CallAllowsKakan(player, kakan, out _)));
            }

            break;
        }

        // 待听牌提示：真听牌就常显（不再限定 human_discard 阶段）。
        var tenpai = new List<string>();
        var tenpaiFu = new List<TenpaiFuRange>();
        int selfIndex = -1;
        for (int i = 0; i < MahjongEngine.PlayerCount; i++)
        {
            if (engine.Players[i].IsHuman)
            {
                selfIndex = i;
                break;
            }
        }

        bool selfCalled = false;
        bool selfBanned = false;
        int? selfWinFu = null;
        bool selfWinShape = false;
        int selfWinThreshold = engine.BaseFu;
        IReadOnlyList<string> selfWinYakuNames = Array.Empty<string>();
        string winHint = string.Empty;
        string tenpaiSummary = string.Empty;
        if (selfIndex >= 0)
        {
            var self = engine.Players[selfIndex];
            selfCalled = self.IsCalled;
            selfBanned = engine.IsWinBanned(self);
            var hints = tenpaiCache is null
                ? BuildTenpaiHints(engine, self)
                : tenpaiCache.Get(engine, self, settings ?? DefaultSettings);
            tenpai.AddRange(hints.Tiles);
            tenpaiFu.AddRange(hints.Fu);
            tenpaiSummary = hints.Summary;

            // 14 张形和牌时顺手把当前总赋/门槛赋投影给 UI；13 张形只显示起和线。
            if (phase == "human_discard" && self.TotalTiles() == 14 + self.KongCount())
            {
                var eval = winHintResult ?? engine.EvaluateWinFor(self, self.Hand, selfDraw: true, self.LastDraw);
                if (eval.Success || eval.Reason == "no_yaku")
                {
                    selfWinShape = true;
                    selfWinFu = eval.TotalFu;
                    selfWinThreshold = eval.ThresholdFu > 0 ? eval.ThresholdFu : engine.BaseFu;
                    selfWinYakuNames = eval.ActiveYaku.Select(y => y.Name).ToArray();
                }

                if (!eval.Success)
                {
                    if (engine.IsWinBanned(self))
                    {
                        winHint = L.T("app.runtime.hud.winBannedHint");
                    }
                }
            }
        }

        // 骰子说明（定庄 / 切牌），供对局中「骰子」查看器显示。
        string? diceDealerText = null;
        string? diceCutText = null;
        if (engine.DiceCut is { Count: 2 } cutDice)
        {
            string dealerWind = engine.DealerIndex >= 0 && engine.DealerIndex < seats.Length
                ? seats[engine.DealerIndex].Wind
                : "?";
            if (engine.DiceDealer is { Count: 2 } dealerDice)
            {
                int dsum = dealerDice[0] + dealerDice[1];
                string ddir = dsum == 7
                    ? L.T("app.runtime.dice.self")
                    : dsum < 7
                        ? L.T("app.runtime.dice.clockwise")
                        : L.T("app.runtime.dice.counterClockwise");
                diceDealerText = L.T("app.runtime.dice.dealerLine",
                    ("a", dealerDice[0]), ("b", dealerDice[1]), ("sum", dsum), ("dir", ddir), ("wind", dealerWind));
            }

            int sum = cutDice[0] + cutDice[1];
            string dir = sum == 7
                ? L.T("app.runtime.dice.dealerSide")
                : sum < 7
                    ? L.T("app.runtime.dice.clockwise")
                    : L.T("app.runtime.dice.counterClockwise");
            int wang = Math.Max(0, engine.CutSkipTiles - 4);
            diceCutText = L.T("app.runtime.dice.cutLine",
                                ("a", cutDice[0]), ("b", cutDice[1]), ("sum", sum), ("dir", dir), ("skip", engine.CutSkipTiles))
                          + L.T("app.runtime.dice.cutSub", ("wang", wang), ("wind", dealerWind));
        }

        return new TableViewModel
        {
            RoundLabel = L.T("app.runtime.hud.roundProgress", ("label", engine.RoundLabel()), ("target", engine.ModeTarget)),
            RoundEpoch = engine.RoundEpoch,
            WallCount = engine.Wall.Count,
            RinshanCount = engine.Rinshan.Count,
            Honba = engine.Honba,

            // 场赏 = 700 × 连庄数，和牌者取走；与连庄奖励同额、不重复加（字段名沿用 Kyotaku）。
            Kyotaku = 700 * engine.Honba,
            TurnIndex = engine.TurnIndex,
            ModeTarget = engine.ModeTarget,
            RevealHands = revealHands,
            MatchOver = engine.MatchOver,
            Rinshan = rinshan,
            Actions = actions,
            HasAnkan = hasAnkan,
            HasKakan = hasKakan,
            ActionLabels = actionLabels ?? Array.Empty<string>(),
            Message = message ?? string.Empty,
            Phase = phase,
            Seats = seats,
            TenpaiTiles = tenpai,
              TenpaiFu = tenpaiFu,
              TenpaiSummary = tenpaiSummary,
            IsCalled = selfCalled,
              WinHint = winHint,
            WinBanned = selfBanned,
            BaseFu = engine.BaseFu,
            WinFu = selfWinFu,
            WinThresholdFu = selfWinThreshold,
            WinShape = selfWinShape,
            WinYakuNames = selfWinYakuNames,
            DrawnTileId = selfIndex >= 0 ? engine.Players[selfIndex].LastDraw?.Id : null,
            DiceDealerText = diceDealerText,
            DiceCutText = diceCutText,
            AiLevels = aiLevels ?? Array.Empty<string>(),
              Ruleset = settings?.Ruleset ?? Ruleset.Qizi,
        };
    }

    /// <summary>报听锁手：逐张判断能不能打（与引擎锁手同一口径）。</summary>
    private static IReadOnlyList<bool> LegalDiscards(MahjongEngine engine, Player player)
    {
        var flags = new bool[player.Hand.Count];
        for (int i = 0; i < flags.Length; i++)
        {
            flags[i] = engine.CallAllowsDiscard(player, player.Hand[i], out _);
        }

        return flags;
    }

    /// <summary>刚摸到的牌在手牌里的下标（重复牌取最后一张；无摸牌返回 -1）。</summary>
    private static int DrawnIndexIn(Player player)
    {
        if (player.LastDraw is not Tile drawn)
        {
            return -1;
        }

        for (int i = player.Hand.Count - 1; i >= 0; i--)
        {
            if (player.Hand[i] == drawn)
            {
                return i;
            }
        }

        return -1;
    }


    /// <summary>听牌牌 id + 摘要：余张 / 打点范围。供快照与顶部提示共用。</summary>
    public static TenpaiHints BuildTenpaiHints(MahjongEngine engine, Player player)
    {
        try
        {
            var hand = engine.TenpaiHandOf(player);
            var entries = engine.ListTenpaiForHand(
                hand, player.Melds, player.AnkanCount, player.MinkanCount, player.SeatWind, player.FirstTurn,
                includeMinRonFu: true);
            var ids = new List<string>();
            var remain = new List<int>();
            var minFu = new List<TenpaiFuRange>();
            int minPoints = int.MaxValue;
            int maxPoints = int.MinValue;
            var visible = new int[36];
            foreach (var p in engine.Players)
            {
                foreach (var d in p.Discards)
                {
                    visible[d.Index]++;
                }

                foreach (var meld in p.Melds)
                {
                    foreach (var t in meld.Tiles)
                    {
                        visible[t.Index]++;
                    }
                }
            }

            foreach (var t in player.Hand)
            {
                visible[t.Index]++;
            }

            foreach (var entry in entries)
            {
                // 成形即可显示；Success=false 只代表赋/役未达起和线，真实赋数仍应展示。
                if (entry.TotalFu <= 0)
                {
                    continue;
                }

                ids.Add(TileNotation.AtlasId(entry.Tile));
                remain.Add(Math.Max(0, 4 - visible[entry.Tile.Index]));
                minFu.Add(engine.Ruleset == Ruleset.TuidaoHu
                    ? default
                    : entry.MinRonFu is int min && entry.MaxRonFu is int max
                        ? new TenpaiFuRange(min, max)
                        : new TenpaiFuRange(entry.TotalFu, entry.TotalFu));
                if (entry.Success && entry.Result is { } result)
                {
                    int sub = engine.CalcFinalPoints(EngineSettlement.From(result), entry.TotalFu);
                    int final = (player.IsDealer ? MahjongEngine.DealerBonus(sub) : sub) + engine.HonbaBonus();
                    minPoints = Math.Min(minPoints, final);
                    maxPoints = Math.Max(maxPoints, final);
                }
            }

            if (ids.Count == 0)
            {
                return TenpaiHints.Empty;
            }

            string listen = string.Join("/", ids);
            string left = string.Join("/", remain);
            string points = minPoints != int.MaxValue
                ? minPoints == maxPoints
                    ? L.T("app.runtime.tenpai.points", ("min", minPoints))
                    : L.T("app.runtime.tenpai.pointsRange", ("min", minPoints), ("max", maxPoints))
                : string.Empty;
            return new TenpaiHints(
                ids,
                L.T("app.runtime.tenpai.summary", ("wait", listen), ("left", left), ("points", points)),
                minFu);
        }
        catch
        {
            return TenpaiHints.Empty;
        }
    }


    /// <summary>
    /// 待牌提示：对「13 张形」手牌列可和牌（14 张形时按摸切口径去掉本次摸到的牌）。
    /// 供快照与报听提示共用。
    /// <para>
    /// 未报听时只显示「真能和的待牌」（赋达起和线）；报听后显示**牌形听牌张**
    /// （与锁手 / 报听可用性同一口径，含赋不足起和线的待牌），否则低赋手报听后提示会是空的。
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> TenpaiTileIds(MahjongEngine engine, Player player)
    {
        var list = new List<string>();
        try
        {
            var hand = engine.TenpaiHandOf(player);
            var entries = engine.ListTenpaiForHand(
                hand, player.Melds, player.AnkanCount, player.MinkanCount, player.SeatWind, player.FirstTurn);
            foreach (var entry in entries)
            {
                if (entry.TotalFu > 0)
                {
                    list.Add(TileNotation.AtlasId(entry.Tile));
                }
            }
        }
        catch
        {
            // 听牌提示失败不影响主流程
        }

        return list;
    }
}

/// <summary>
/// 牌面记号（与 Web 侧 <c>notation.js</c> 同口径）：单张 <c>1m</c>、手牌 <c>123m456p789s1122z</c>。
/// 日志与快照共用，保证 ASCII。
/// </summary>
/// <remarks>
/// 牌型文本规范 v1（详见 <c>docs/DSH/牌型文本规范_261121.md</c>）：
/// <para>
/// 数字串 + 花色（m/p/s/z）；花色作用于它前面、上一个花色之后的全部数字。
/// 数字串内部分组、空格、<c>/</c>、<c>|</c>、<c>-</c> 只影响阅读，不影响牌型。
/// 游戏内 Markdown 用反引号包裹牌型，例如 <c>`123z456z`</c>；<c>_</c> 表示额外 2px 空位。
/// </para>
/// <para>
/// 边界：<c>123333p</c> 只表示 1p + 2p + 3p×4，不推断为 <c>12p+3333p</c> 或 <c>123p+333p</c>；
/// 面子拆分必须由判和/听牌算法计算，解析阶段不得猜。
/// </para>
/// <para>
/// 副露 token：<c>c</c>=吃、<c>b</c>=碰（避免与筒子 <c>p</c> 混淆）、<c>a</c>=暗杠、<c>k</c>=明杠。
/// canonical 形式必须带花色，例如 <c>c123m</c>、<c>b777z</c>、<c>a222z</c>、<c>k333p</c>。
/// 缺花色的 <c>c123</c>/<c>k333</c> 只能作为有上下文的显示短形式，不能作为自足解析输入。
/// </para>
/// </remarks>
public static class TileNotation
{
    public static string SuitChar(Suit suit) => suit switch
    {
        Suit.Man => "m",
        Suit.Pin => "p",
        Suit.Sou => "s",
        _ => "z",
    };

    /// <summary>单张牌：数字在前（<c>1m</c> / <c>5z</c>），与牌面图集 id 一致。</summary>
    public static string TileToStr(Tile tile) =>
        tile.Num.ToString(System.Globalization.CultureInfo.InvariantCulture) + SuitChar(tile.Suit);

    /// <summary>牌面图集 id（同 <see cref="TileToStr"/>）。预生成 36 个常量串，避免每帧重复分配。</summary>
    private static readonly string[] AtlasIds = BuildAtlasIds();

    private static string[] BuildAtlasIds()
    {
        var ids = new string[36];
        for (int i = 0; i < ids.Length; i++)
        {
            ids[i] = TileToStr(Tile.FromIndex(i));
        }

        return ids;
    }

    public static string AtlasId(Tile tile) => AtlasIds[tile.Index];

    /// <summary>手牌 → <c>123m456p789s1122z</c>（按花色分组，组内升序）。</summary>
    public static string HandToStr(IReadOnlyList<Tile> hand)
    {
        if (hand is null || hand.Count == 0)
        {
            return string.Empty;
        }

        var sorted = new List<Tile>(hand);
        sorted.Sort();

        var builder = new StringBuilder(sorted.Count + 4);
        int i = 0;
        while (i < sorted.Count)
        {
            var suit = sorted[i].Suit;
            int j = i;
            while (j < sorted.Count && sorted[j].Suit == suit)
            {
                builder.Append(sorted[j].Num.ToString(System.Globalization.CultureInfo.InvariantCulture));
                j++;
            }

            builder.Append(SuitChar(suit));
            i = j;
        }

        return builder.ToString();
    }
}
