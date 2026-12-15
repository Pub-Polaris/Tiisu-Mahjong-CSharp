using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Tiisu.Engine;

namespace Tiisu.App.Runtime;

/// <summary>
/// 会话存档（<c>%APPDATA%\TiisuMahjong\state.json</c>）。
/// 字段名与 Web 侧 <c>engine.js saveSessionState()</c> 完全一致，旧 JS 存档可直接读、也能被旧代码读回。
/// 写入按 200ms 节流：调用方每步都可 <see cref="Save"/>，真正落盘由节流器合并。
///
/// <para><b>已整体停用：</b><see cref="Enabled"/> 默认 false，<see cref="Save"/> / <see cref="SaveNow"/> /
/// <see cref="Flush"/> 一律不落盘、<see cref="Load"/> 一律返回 null。保留类与字段定义只为了文件格式与旧数据对照，
/// 应用不再构造它，也不再读写 <c>state.json</c>。</para>
/// </summary>
public sealed class SaveStore : IDisposable
{
    public const int ThrottleMilliseconds = 200;

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _gate = new();
    private readonly System.Threading.Timer _timer;
    private SaveState? _pending;
    private DateTime _lastWriteUtc = DateTime.MinValue;
    private bool _disposed;
    private int _slot = 1;

    /// <summary>存档位 1..3；1 使用旧 state.json，2/3 在 saves/ 子目录。</summary>
    public int Slot
    {
        get => _slot;
        set => _slot = Math.Clamp(value, 1, 3);
    }

    /// <summary>最近一次 Load 是否因为版本不兼容而失败。</summary>
    public bool LastVersionMismatch { get; private set; }

    /// <summary>存档读写总开关。默认 false（功能停用）；置 true 才会真正读写磁盘。</summary>
    public bool Enabled { get; set; }

    public SaveStore(string? directory = null)
    {
        DirectoryPath = Path.GetFullPath(directory ?? AppData.Current);
        Directory.CreateDirectory(DirectoryPath);
        _timer = new System.Threading.Timer(_ => FlushPending(), null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
    }

    public string DirectoryPath { get; }

    public string StatePath => Slot == 1
        ? Path.Combine(DirectoryPath, "state.json")
        : Path.Combine(DirectoryPath, "saves", "slot" + Slot + ".json");

    /// <summary>读存档；功能停用 / 不存在 / 损坏返回 null（调用方按"无存档"处理）。</summary>
    public SaveState? Load()
    {
        LastVersionMismatch = false;
        if (!Enabled || !File.Exists(StatePath))
        {
            return null;
        }

        try
        {
            var state = JsonSerializer.Deserialize<SaveState>(File.ReadAllText(StatePath, Encoding.UTF8), ReadOptions);
            if (state is null || state.HandNumber <= 0)
            {
                // 空引擎落盘产生的假存档（handNumber=0）按无存档处理。
                return null;
            }

            if (!VersionCompatible(state.Version))
            {
                LastVersionMismatch = true;
                return null;
            }

            return state;
        }
        catch
        {
            return null;
        }
    }

    private static bool VersionCompatible(string? saved)
    {
        if (string.IsNullOrWhiteSpace(saved))
        {
            // 旧版本存档没有版本号：按旧格式尝试读取。
            return true;
        }

        static string Semantic(string value) => value.Split(' ')[0];
        return string.Equals(Semantic(saved), Semantic(BuildInfo.Version), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>节流写入：距上次落盘 ≥200ms 立即写，否则合并到 200ms 窗口末尾。停用时直接忽略。</summary>
    public void Save(SaveState state)
    {
        if (state is null || !Enabled)
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var now = DateTime.UtcNow;
            if ((now - _lastWriteUtc).TotalMilliseconds >= ThrottleMilliseconds)
            {
                WriteCore(state);
                return;
            }

            _pending = state;
            int delay = Math.Max(1, ThrottleMilliseconds - (int)(now - _lastWriteUtc).TotalMilliseconds);
            _timer.Change(delay, System.Threading.Timeout.Infinite);
        }
    }

    /// <summary>立刻落盘（终局 / 存档命令用，绕过节流）。停用时直接忽略。</summary>
    public void SaveNow(SaveState state)
    {
        if (state is null || !Enabled)
        {
            return;
        }

        lock (_gate)
        {
            _pending = null;
            WriteCore(state);
        }
    }

    /// <summary>把挂起的写入立即落盘。</summary>
    public void Flush()
    {
        if (!Enabled)
        {
            return;
        }

        lock (_gate)
        {
            if (_pending is { } pending)
            {
                _pending = null;
                WriteCore(pending);
            }
        }
    }

    private void FlushPending()
    {
        lock (_gate)
        {
            if (_disposed || _pending is not { } pending)
            {
                return;
            }

            _pending = null;
            WriteCore(pending);
        }
    }

    private void WriteCore(SaveState state)
    {
        Directory.CreateDirectory(DirectoryPath);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        File.WriteAllText(StatePath, JsonSerializer.Serialize(state, WriteOptions), new UTF8Encoding(false));
            _lastWriteUtc = DateTime.UtcNow;
        }
        catch (IOException)
        {
            // 磁盘抖动时保留 pending，下一次 Save 会重试。
            _pending = state;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_pending is { } pending)
            {
                _pending = null;
                WriteCore(pending);
            }

            _disposed = true;
            _timer.Dispose();
        }
    }
}

/// <summary>存档内容（字段与 Web 侧 <c>state.json</c> 同名）。</summary>
public sealed class SaveState
{
    [JsonPropertyName("session")]
    public string Session { get; set; } = string.Empty;

    [JsonPropertyName("savedAt")]
    public string SavedAt { get; set; } = string.Empty;

    /// <summary>写入存档时的语义版本（major.minor.patch）。</summary>
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("playerUUID")]
    public string PlayerUUID { get; set; } = string.Empty;

    [JsonPropertyName("modeTarget")]
    public int ModeTarget { get; set; } = 1;

    [JsonPropertyName("handsPlayed")]
    public int HandsPlayed { get; set; }

    [JsonPropertyName("handNumber")]
    public int HandNumber { get; set; }

    [JsonPropertyName("scores")]
    public int[] Scores { get; set; } = Array.Empty<int>();

    [JsonPropertyName("dealerIndex")]
    public int DealerIndex { get; set; }

    [JsonPropertyName("honba")]
    public int Honba { get; set; }

    [JsonPropertyName("roundWindIdx")]
    public int RoundWindIdx { get; set; }

    [JsonPropertyName("dealerCount")]
    public int DealerCount { get; set; }

    [JsonPropertyName("inProgress")]
    public bool InProgress { get; set; }

    /// <summary>四家是否已报听（叫胡）。</summary>
    [JsonPropertyName("isCalled")]
    public bool[] IsCalled { get; set; } = Array.Empty<bool>();

    /// <summary>四家本局禁和（错和罚）。</summary>
    [JsonPropertyName("callWinBanned")]
    public bool[] CallWinBanned { get; set; } = Array.Empty<bool>();

    /// <summary>四家下局禁和（重罚错和）。</summary>
    [JsonPropertyName("callWinBannedNextHand")]
    public bool[] CallWinBannedNextHand { get; set; } = Array.Empty<bool>();

    /// <summary>场供池（自摸余数累积）。</summary>
    [JsonPropertyName("potPoints")]
    public int PotPoints { get; set; }

    /// <summary>当前局面快照；旧存档没有此字段时仍可按旧流程续局。</summary>
    [JsonPropertyName("snapshot")]
    public EngineSnapshot? Snapshot { get; set; }

    /// <summary>保存时的 UI 阶段（idle / human_discard / round_end 等）。</summary>
    [JsonPropertyName("phase")]
    public string Phase { get; set; } = string.Empty;
}
