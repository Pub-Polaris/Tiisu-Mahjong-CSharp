using System;
using System.Collections.Generic;

namespace Tiisu.Engine;

/// <summary>可序列化的整局引擎快照；只用于本机继续上局。</summary>
public sealed class EngineSnapshot
{
    public List<int?> Wall { get; set; } = new();
    public List<int?> Rinshan { get; set; } = new();
    public List<int?> WangDui { get; set; } = new();
    public List<PlayerSnapshot> Players { get; set; } = new();
    public List<RoundDiscardSnapshot> RoundDiscards { get; set; } = new();
    public int TurnIndex { get; set; }
    /// <summary>开局纪元：每进入新局/恢复快照递增，用于拒绝跨局旧投影。</summary>
    public long RoundEpoch { get; set; }
    public int DealerIndex { get; set; }
    public int RoundWindIdx { get; set; }
    public int Honba { get; set; }
    public int HandNumber { get; set; }
    public int HandsPlayed { get; set; }
    public int DealerCount { get; set; }
    public int PotPoints { get; set; }
    public int ModeTarget { get; set; }
    public int InitialPoints { get; set; }
    public int[] Scores { get; set; } = Array.Empty<int>();
    public bool[] WestDiscarders { get; set; } = Array.Empty<bool>();
}

public sealed class PlayerSnapshot
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsHuman { get; set; }
    public bool IsDealer { get; set; }
    public int SeatWind { get; set; }
    public List<int> Hand { get; set; } = new();
    public List<int> Discards { get; set; } = new();
    public List<MeldSnapshot> Melds { get; set; } = new();
    public List<int> Kans { get; set; } = new();
    public int AnkanCount { get; set; }
    public int MinkanCount { get; set; }
    public bool FirstTurn { get; set; }
    public int? LastDraw { get; set; }
    public bool SeaMoon { get; set; }
    public bool HaiDei { get; set; }
    public bool RinshanDrawn { get; set; }
    public bool FirstTurnTenpai { get; set; }
    public bool IsCalled { get; set; }
    public ulong CalledWaitMask { get; set; }
    public bool SkipDraw { get; set; }
}

public sealed class MeldSnapshot
{
    public int Type { get; set; }
    public List<int> Tiles { get; set; } = new();
    public int ClaimedIndex { get; set; } = -1;
}

public sealed record RoundDiscardSnapshot(int PlayerIndex, int Tile);
