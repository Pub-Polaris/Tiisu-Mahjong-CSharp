using System;
using System.Linq;

namespace Tiisu.Engine;

public sealed partial class MahjongEngine
{
    /// <summary>捕获整局状态（牌山/手牌/牌河/副露/巡目），供本机继续上局。</summary>
    public EngineSnapshot CaptureSnapshot()
    {
        var snapshot = new EngineSnapshot
        {
            TurnIndex = TurnIndex,
            DealerIndex = DealerIndex,
            RoundWindIdx = RoundWindIdx,
            Honba = Honba,
            HandNumber = HandNumber,
        RoundEpoch = RoundEpoch,
            HandsPlayed = HandsPlayed,
            DealerCount = DealerCount,
            PotPoints = PotPoints,
            ModeTarget = ModeTarget,
            InitialPoints = InitialPoints,
            Scores = _scores.ToArray(),
            WestDiscarders = _westDiscarders.ToArray(),
            Wall = _wall.Select(t => t?.Index).ToList(),
            Rinshan = _rinshan.Select(t => t?.Index).ToList(),
            WangDui = _wangDui.Select(t => t?.Index).ToList(),
            RoundDiscards = _roundDiscards
                .Select(d => new RoundDiscardSnapshot(d.PlayerIndex, d.Tile.Index))
                .ToList(),
        };

        foreach (Player player in _players)
        {
            snapshot.Players.Add(new PlayerSnapshot
            {
                Index = player.Index,
                Name = player.Name,
                IsHuman = player.IsHuman,
                IsDealer = player.IsDealer,
                SeatWind = (int)player.SeatWind,
                Hand = player.Hand.Select(t => t.Index).ToList(),
                Discards = player.Discards.Select(t => t.Index).ToList(),
                Melds = player.Melds.Select(m => new MeldSnapshot
                {
                    Type = (int)m.Type,
                    Tiles = m.Tiles.Select(t => t.Index).ToList(),
                    ClaimedIndex = m.ClaimedIndex,
                }).ToList(),
                Kans = player.Kans.Select(t => t.Index).ToList(),
                AnkanCount = player.AnkanCount,
                MinkanCount = player.MinkanCount,
                FirstTurn = player.FirstTurn,
                LastDraw = player.LastDraw?.Index,
                SeaMoon = player.SeaMoon,
                HaiDei = player.HaiDei,
                RinshanDrawn = player.RinshanDrawn,
                FirstTurnTenpai = player.FirstTurnTenpai,
                IsCalled = player.IsCalled,
                CalledWaitMask = player.CalledWaitMask,
                SkipDraw = player.SkipDraw,
            });
        }

        return snapshot;
    }

    /// <summary>恢复整局状态；旧存档没有 Snapshot 时由宿主走原来的新局路径。</summary>
    public void RestoreSnapshot(EngineSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        RestoreProgress(
            snapshot.HandsPlayed,
            snapshot.HandNumber,
            snapshot.DealerIndex,
            snapshot.Honba,
            snapshot.RoundWindIdx,
            snapshot.DealerCount,
            snapshot.Scores);
        RestorePot(snapshot.PotPoints);
        TurnIndex = snapshot.TurnIndex;
        RoundEpoch = snapshot.RoundEpoch;
        ModeTarget = snapshot.ModeTarget;
        InitialPoints = snapshot.InitialPoints;
        for (int i = 0; i < _westDiscarders.Length; i++)
        {
            _westDiscarders[i] = i < snapshot.WestDiscarders.Length && snapshot.WestDiscarders[i];
        }

        _wall.Clear();
        _wall.AddRange(snapshot.Wall.Select(ToTile));
        _rinshan.Clear();
        _rinshan.AddRange(snapshot.Rinshan.Select(ToTile));
        _wangDui.Clear();
        _wangDui.AddRange(snapshot.WangDui.Select(ToTile));
        _roundDiscards.Clear();
        foreach (RoundDiscardSnapshot discard in snapshot.RoundDiscards)
        {
            _roundDiscards.Add(new RoundDiscard(discard.PlayerIndex, Tile.FromIndex(discard.Tile)));
        }

        foreach (PlayerSnapshot saved in snapshot.Players)
        {
            if (saved.Index < 0 || saved.Index >= _players.Length)
            {
                continue;
            }

            Player player = _players[saved.Index];
            player.Name = saved.Name;
            player.IsHuman = saved.IsHuman;
            player.IsDealer = saved.IsDealer;
            player.SeatWind = (SeatWind)saved.SeatWind;
            player.Hand.Clear();
            player.Hand.AddRange(saved.Hand.Select(Tile.FromIndex));
            player.Discards.Clear();
            player.Discards.AddRange(saved.Discards.Select(Tile.FromIndex));
            player.Melds.Clear();
            foreach (MeldSnapshot meld in saved.Melds)
            {
                player.Melds.Add(new Meld((MeldType)meld.Type, meld.Tiles.Select(Tile.FromIndex))
                {
                    ClaimedIndex = meld.ClaimedIndex,
                });
            }

            player.Kans.Clear();
            player.Kans.AddRange(saved.Kans.Select(Tile.FromIndex));
            player.AnkanCount = saved.AnkanCount;
            player.MinkanCount = saved.MinkanCount;
            player.FirstTurn = saved.FirstTurn;
            player.LastDraw = saved.LastDraw is int draw ? Tile.FromIndex(draw) : null;
            player.SeaMoon = saved.SeaMoon;
            player.HaiDei = saved.HaiDei;
            player.RinshanDrawn = saved.RinshanDrawn;
            player.FirstTurnTenpai = saved.FirstTurnTenpai;
            player.IsCalled = saved.IsCalled;
            player.CalledWaitMask = saved.CalledWaitMask;
            player.SkipDraw = saved.SkipDraw;
        }

        UpdateSeatWinds();
    }

    private static Tile? ToTile(int? index) => index is int value ? Tile.FromIndex(value) : null;
}
