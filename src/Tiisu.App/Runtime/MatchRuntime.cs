using System;
using Tiisu.Localization;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using Tiisu.App.Table;
using Tiisu.Core;
using Tiisu.Engine;
using Tiisu.Engine.Ai;
using Tiisu.Engine.Deal;
using Tiisu.Engine.Random;
using Tiisu.Engine.SelfPlay;
using CoreMeld = Tiisu.Core.Meld;
using EngineMeld = Tiisu.Engine.Meld;

namespace Tiisu.App.Runtime;

/// <summary>对局阶段（UI 用；Web 侧 <c>state</c> 的 human_ron / human_meld 由这里补上）。</summary>
public enum MatchPhase
{
    Idle,
    HumanDiscard,
    HumanRon,
    HumanMeld,
    RoundEnded,
    MatchOver,
}

/// <summary>一局的结果（供 UI / 统计 / 日志使用）。</summary>
public sealed record RoundResult(
    int Round,
    string Kind,
    IReadOnlyList<int> Winners,
    string? Reason,
    int[] Scores,
    int Honba,
    int DealerIndex,
    bool MatchOver,
    IReadOnlyList<SettlementDetail>? Details = null,
    string? DrawReason = null,
    IReadOnlyList<int>? ScoresBefore = null,
    IReadOnlyList<string>? Penalties = null,
    bool Simplified = false)
{
    /// <summary>流局罚项的结构化转账明细（谁付给谁多少）；用于结算页拆账与审计。</summary>
    public IReadOnlyList<Tiisu.Engine.ScoreTransfer>? Transfers { get; init; }
    
    /// <summary>结算对应局的引擎纪元，供 UI 拒绝跨局旧结算。</summary>
    public long RoundEpoch { get; init; }

    /// <summary>罚项账本与实际分数变化不一致时的差异；正常为 null。</summary>
    public IReadOnlyList<string>? PenaltyAudit { get; init; }

    /// <summary>本局行牌中的分数变动（拔厄 / 报听错和 / 双和跳庄）。</summary>
    public IReadOnlyList<Tiisu.Engine.ScoreTransfer>? Adjustments { get; init; }
}

/// <summary>
/// 尚在行牌中的局末产物（只带 kind/winners/reason）；真正的 <see cref="RoundResult"/>
/// 到 FinishRound 才用引擎当前局数/分数构造，避免 P3-3 的 Round=0 占位对象被误读。
/// </summary>
internal sealed record RoundOutcome(string Kind, IReadOnlyList<int> Winners, string? Reason);

/// <summary>
/// 待决荣和。<see cref="Result"/> 为 null 表示「报听错和候选」：手牌成和形但赋不足起和线，
/// 点荣和会走错和判罚（<see cref="MisfireFu"/> 是那手的赋数）。
/// </summary>
internal sealed record PendingRon(Tile Tile, WinResult? Result, int Discarder, int MisfireFu = 0)
{
    public bool IsMisfire => Result is null;

}

internal sealed record PendingMeld(Tile Tile, int Discarder);

/// <summary>
/// 一局结束时的统计快照（A/B 评测 / 和牌巡目指标用；不进入 UI 事件流，纯附加数据）。
/// </summary>
/// <param name="HandNumber">局号（引擎 <c>HandNumber</c>）。</param>
/// <param name="Kind">结果种类：<c>tsumo</c> / <c>ron</c> / <c>tiisuin</c> / <c>flow</c> / <c>special_flow</c>。</param>
/// <param name="Winners">和牌者座位（流局为空）。</param>
/// <param name="Payers">放铳者座位（自摸 / 流局为空；多家荣和逐个列出）。</param>
/// <param name="TotalDiscards">局末四家牌河张数之和（荣和铳张计入放铳者牌河）。</param>
/// <param name="Wall">局末活牌山剩余张数。</param>
/// <param name="YakuNames">本局成立的役名（去重；不含「表外赋 / 赐马」这类加计项）。</param>
/// <param name="DiscardsBySeat">各家牌河张数。</param>
/// <param name="MeldsBySeat">局末各家副露组数（含杠）。</param>
/// <param name="ScoresAfter">局末四家点数。</param>
public sealed record RoundStat(
    int HandNumber,
    string Kind,
    IReadOnlyList<int> Winners,
    IReadOnlyList<int> Payers,
    int TotalDiscards,
    int Wall,
    IReadOnlyList<string> YakuNames,
    int[] DiscardsBySeat,
    int[] MeldsBySeat,
    int[] ScoresAfter)
{
    /// <summary>
    /// 巡目口径（与 A/B 输出里的 <c>turnDefinition</c> 字段一致）：
    /// <c>巡目 = ceil(总弃牌数 / 4)</c>，总弃牌数 = <see cref="TotalDiscards"/>；
    /// 0 张弃牌记第 1 巡。和牌局同时保留 <see cref="Wall"/> 供复核。
    /// </summary>
    public int Turn => (TotalDiscards + 3) / 4;

    /// <summary>本局和牌人数（流局 0，多家荣和 &gt; 1）。</summary>
    public int WinCount => Winners.Count;
}

/// <summary>
/// 对局驱动（<c>engine.js</c> 的回合编排 + <c>game.js</c> 的人类操作语义）。
///
/// 调用顺序照 <c>SelfPlayDriver.Run</c>：<b>摸牌 → 自摸 → 暗杠/加杠（含岭上补摸与杠后自摸）→ 出牌 →
/// 特殊流局 → 他家荣和 → 杠/碰/吃 → nextTurn</b>；局末交给引擎的连庄 / 下庄 / 终局。
/// 只在一处与自走不同：人类回合停下来等命令（AI 回合照常自动打）。
///
/// 线程：本类不是线程安全的，只允许 <see cref="GameSession"/> 的引擎线程调用。
/// 每次状态变化通过 <c>emit</c> 抛 <see cref="UiEvent"/>，由 GameSession 负责 Marshal 回 UI。
/// </summary>
public sealed class MatchRuntime
{
    /// <summary>
    /// A/B 评测：只覆盖焦点座位的配置（其余座位仍按 <see cref="Settings"/> 的档位 / 权重）。
    /// 同一进程里可以让焦点座位用 v2 权重、其余三家仍用默认 v4 —— 权重按座位 / 路径传入，
    /// 不存在全局 override；<see cref="AiAbOverride"/> 为 null 时生产行为完全不变。
    /// </summary>
    /// <param name="Seat">焦点座位 0..3（同组内由 DevTools 轮换）。</param>
    /// <param name="Level">焦点座位档位：Neural = 策略网；Shura + <see cref="MctsEnabled"/> = MCTS；Simple / Normal = 打分机。</param>
    /// <param name="PolicyWeightsPath">焦点座位策略网权重文件；null = 默认 v4。</param>
    /// <param name="PursuitEnabled">焦点座位是否开启 7Neuu 自动追役。</param>
    /// <param name="Style">焦点座位五项风格权重。</param>
    /// <param name="MctsEnabled">焦点座位为 Shura 时是否启用 MCTS。</param>
    public sealed record AiSeatAbOverride(
        int Seat,
        AiLevel Level,
        string? PolicyWeightsPath,
        bool PursuitEnabled,
        AiStyle Style,
        bool MctsEnabled,
        bool UsePersonaStyle = false,
        string? PersonaPolicyDir = null,
        string? PersonaResidualDir = null);

    private static readonly YakuData SharedYaku = YakuData.LoadDefault();
    private static readonly PointsConfig SharedPoints = PointsConfig.LoadDefault();
    private static readonly HashSet<string> OptionalYakuNames = SharedYaku.Yaku
        .Where(y => y.Optional)
        .Select(y => y.Name)
        .ToHashSet(StringComparer.Ordinal);

    private readonly Settings _settings;
    private readonly IRandomSource _random;
    private readonly Action<UiEvent> _emit;
    private readonly SaveStore? _saveStore;
    private readonly StatsStore? _stats;
    private bool _discardOnly;
    private readonly RoundLogWriter? _roundLog;
    private readonly List<GameEvent> _events = new();
    private readonly List<ChiOption> _pendingChiList = new();

    /// <summary>每局统计快照（A/B 评测读取；随场次重置，不影响事件流）。</summary>
    private readonly List<RoundStat> _roundStats = new();

    /// <summary>四家 AI 档位（人类座位不参与，由 <see cref="AssignAiLineup"/> 每场重算）。</summary>
    private AiLevel[] _aiLevels = { AiLevel.Normal, AiLevel.Normal, AiLevel.Normal, AiLevel.Normal };

    /// <summary>四家角色；人类座位为 Default 占位。</summary>
    private AiPersona[] _aiPersonas = { AiPersonaCatalog.Default, AiPersonaCatalog.Default, AiPersonaCatalog.Default, AiPersonaCatalog.Default };

    /// <summary>独立于 MatchSeed 的角色抽取种子；每场重抽，避免同一会话永远同三角色。</summary>
    private uint _personaSeed;

    /// <summary>角色洗牌袋；保证连续几场不会一直重复同一组角色。</summary>
    private readonly List<AiPersona> _personaBag = new();
    private int _personaBagGeneration;

    /// <summary>角色原型本地化缓存；快照每帧读取，避免重复分配。</summary>
    private string[] _personaArchetypes = Array.Empty<string>();

    /// <summary>当前桌上压力（只由公开动作/反应驱动）。</summary>
    private readonly TablePressure _tablePressure = new();

    /// <summary>每座位最近一次公开反应时长。</summary>
    private readonly int[] _lastReactionMs = new int[MahjongEngine.PlayerCount];

    /// <summary>人类回合开始时间戳；用于把人类思考速度也变成公开节奏。</summary>
    private long _humanTurnStartedAt;

    /// <summary>AI 节奏等待用；玩家命令入队时 Set，让等待提前结束（审计 P3-12）。</summary>
    private readonly ManualResetEventSlim _stepSignal = new(false);

    private readonly int[] _aiDiscardDecisionsBySeat = new int[MahjongEngine.PlayerCount];
    private int _aiDiscardDecisions;
    private double _aiDecisionTotalMilliseconds;
    private readonly int[] _aiCallDeclarationsBySeat = new int[MahjongEngine.PlayerCount];
    private int _aiCallDeclarations;

    private MahjongEngine _engine;
    private WinChecker _checker;
    private int _modeTarget = 1;
    private bool _firstDeal = true;

    /// <summary>当前生效的规则集（推倒胡是唯一非默认值）。</summary>
    private Ruleset CurrentRuleset =>
        _settings.Ruleset == Ruleset.TuidaoHu ? Ruleset.TuidaoHu : Ruleset.Qizi;

    /// <summary>判役器唯一构造点，避免两处写法漂移（审计 P3-4）。</summary>
    private WinChecker CreateChecker() => new(SharedYaku, _settings.OptionalYaku, CurrentRuleset);
    private readonly RoundConfirmationGate _roundGate = new();
    private readonly TenpaiHintCache _tenpaiCache = new();

    private MatchPhase _phase = MatchPhase.Idle;
    private long _snapshotRevision;
    private RoundOutcome? _lastOutcome;

    /// <summary>结算自检发现的问题数（虚拟对局回归用；正常应为 0）。</summary>
    public int AuditIssueCount { get; private set; }

    /// <summary>最近若干条结算自检问题（含 seed / 局数 / 差异）。</summary>
    public IReadOnlyList<string> AuditIssues => _auditIssues;

    private readonly List<string> _auditIssues = new();

    /// <summary>和牌结算前的分数快照（排除本局行牌中的拔厄等分数变动）。</summary>
    private int[]? _scoresBeforeWin;

    /// <summary>
    /// 局末判定的占位结果：前半段只需要 kind/winners/reason，结算字段在 FinishRound 用 <c>with</c> 补齐。
    /// 原先的 RoundOutcome 与 RoundResult 字段重叠，已合并（审计 P3-3）。
    /// </summary>
    private static RoundOutcome MakeOutcome(string kind, IReadOnlyList<int> winners, string? reason) =>
        new(kind, winners, reason);
    private PendingRon? _pendingRon;
    private PendingMeld? _pendingMeld;
    private string? _message;
    private TableViewModel _snapshot;
    private bool _matchStatsRecorded;
    private int _rounds;
    private int _tsumoWins;
    private int _ronWins;
    private int _drawRounds;
    private int _specialFlows;
    private IReadOnlyList<SettlementDetail> _lastDetails = Array.Empty<SettlementDetail>();
    private int[] _scoresAtRoundStart = Array.Empty<int>();

    public MatchRuntime(
        Settings settings,
        IRandomSource? random,
        Action<UiEvent> emit,
        SaveStore? saveStore = null,
        StatsStore? stats = null,
        RoundLogWriter? roundLog = null,
        uint? matchSeed = null)
    {
        _settings = (settings ?? new Settings()).Clone();
        RotatePersonaPerMatch = _settings.AiPersonaRotate;
        _random = random ?? new SharedRandomSource();
        _discardOnly = !NeuralPolicyAi.HasUsableWeights();
        _emit = emit ?? (_ => { });
        _saveStore = saveStore;
        _stats = stats;
        _roundLog = roundLog;

        // 本场种子：显式给了就用；否则从注入的随机源抽一次（同 seed 的 random 仍可复现）。
        MatchSeed = matchSeed ?? (uint)(_random.NextDouble() * uint.MaxValue);
        _personaSeed = MatchSeed ^ 0x9E3779B9u;

        if (_roundLog is not null)
        {
            _roundLog.Enabled = _settings.RecordTiles;
        }

        _session = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var ruleset = CurrentRuleset;
        _checker = CreateChecker();
        _engine = new MahjongEngine(SharedPoints, _checker, SharedYaku, _random, ruleset);
        _engine.SetMode(_modeTarget);
        _engine.Players[0].IsHuman = !AllSeatsAi;
        _engine.Players[0].IsDealer = true;
        _engine.UpdateSeatWinds();
        _scoresAtRoundStart = _engine.Scores.ToArray();
        _snapshot = SnapshotBuilder.Build(_engine, PhaseWire, HumanAction.None, null, null, _settings,
            AiLevelWires(), reactionMs: _lastReactionMs, pressures: _tablePressure.Values,
            archetypes: PersonaArchetypes());
    }

    private string _session;

    // ── 对外只读状态 ─────────────────────────────────────────────

    public MahjongEngine Engine => _engine;

    /// <summary>无 7Neuu 权重时对局不计分、AI 只弃牌。</summary>
    public bool IsCounted => !_discardOnly;

    public MatchPhase Phase => _phase;

    public TableViewModel Snapshot => _snapshot;

    private WinResult? _projectedWinResult;
    private bool _projectedHasAnkan;
    private bool _projectedHasKakan;

    /// <summary>最近一局结算明细；局末统计/回放用。流局为空。</summary>
    public IReadOnlyList<SettlementDetail> LastSettlementDetails => _lastDetails;

    /// <summary>最近一局结果种类（tsumo / ron / tiisuin / flow 等）。</summary>
    public string? LastWinKind => _lastOutcome?.Kind;

    public string Session => _session;

    public int ModeTarget => _modeTarget;

    /// <summary>AutoPilot：人类回合自动出牌（摸什么打什么 / 能和则和、不副露）。smoke 用。</summary>
    public bool AutoPilot { get; set; }

    /// <summary>每个 AI 回合后的停顿（毫秒），让 Skia UI 看得到逐拍推进；0 = 全速。</summary>
    public int AiStepDelayMilliseconds { get; set; }

    public int Rounds => _rounds;

    public int TsumoWins => _tsumoWins;

    public int RonWins => _ronWins;

    public int DrawRounds => _drawRounds;

    public int SpecialFlowRounds => _specialFlows;

    public IReadOnlyList<int> FinalScores => _engine.Scores;

    public IReadOnlyList<GameEvent> Events => _events;

    /// <summary>事件流 SHA256（小写十六进制）；同 seed + 同命令序列必然一致。</summary>
    public string EventHash => SelfPlayResult.ComputeHash(_events);

    /// <summary>本场对局种子（AI 档位分配等派生用；同 seed 同分配）。</summary>
    public uint MatchSeed { get; }

    /// <summary>四家 AI 档位（人类座位为占位，不参与对局决策）。</summary>
    public IReadOnlyList<AiLevel> AiLevels => _aiLevels;

    /// <summary>本场走新 AI 的弃牌决策次数。</summary>
    public int AiDiscardDecisions => _aiDiscardDecisions;

    /// <summary>按座位统计的新 AI 弃牌决策次数（人类座位恒为 0）。</summary>
    public IReadOnlyList<int> AiDiscardDecisionsBySeat => _aiDiscardDecisionsBySeat;

    /// <summary>每次新 AI 弃牌决策的平均耗时（毫秒）；没有决策时为 0。</summary>
    public double AiDecisionAverageMilliseconds =>
        _aiDiscardDecisions == 0 ? 0.0 : _aiDecisionTotalMilliseconds / _aiDiscardDecisions;

    /// <summary>本场 AI 报听（叫胡）宣言次数。</summary>
    public int AiCallDeclarations => _aiCallDeclarations;

    /// <summary>按座位统计的 AI 报听宣言次数（人类座位通常为 0）。</summary>
    public IReadOnlyList<int> AiCallDeclarationsBySeat => _aiCallDeclarationsBySeat;

    /// <summary>smoke 用：取消人类座位，四家全部走 AI（须在对局开始前设置）。</summary>
    public bool AllSeatsAi { get; set; }

    /// <summary>A/B 评测：这些座位用 <see cref="NeuralPolicyAi"/> 决策（空 = 全走 TieredAi）。</summary>
    public HashSet<int> NeuralSeats { get; } = new();

    /// <summary>
    /// A/B 评测：焦点座位覆盖（档位 / 策略权重路径 / 追役开关 / MCTS）。
    /// null = 生产行为完全不变；设置后只改该座位，其余三家仍按 settings（7Neuu v4）。
    /// 须在对局开始前设置（<see cref="StartMatch"/> / <see cref="Resume"/> 里重算 AI 档位）。
    /// </summary>
    public AiSeatAbOverride? AiAbOverride { get; set; }

    /// <summary>A/B 诊断：四家都应用角色特质（生产默认仍由 AiPersonaStyle 控制）。</summary>
    public bool AllSeatsPersonaStyle { get; set; }

    /// <summary>每场重抽角色；A/B 关闭以保持组间可复现。</summary>
    public bool RotatePersonaPerMatch { get; set; } = true;

    /// <summary>A/B 统计：神经座实际决策次数 / 与 TieredAi 不同的次数。</summary>
    public int NeuralDecisions { get; private set; }

    public int NeuralDifferent { get; private set; }

    /// <summary>追役已从主线移除；保留只读指标兼容旧 A/B 报告。</summary>
    public int AiPursuitEntries => 0;

    /// <summary>追役已从主线移除。</summary>
    public int AiPursuitExits => 0;

    /// <summary>追役已从主线移除。</summary>
    public int AiPursuitDecisions => 0;

    /// <summary>
    /// 本场每局统计（按局顺序；每局结束追加一条，开新场 / 重置时清空）。
    /// 供 A/B 评测读取和牌巡目 / 副露率 / 役种覆盖等指标，不改变 UI 事件。
    /// </summary>
    public IReadOnlyList<RoundStat> RoundStats => _roundStats;

    /// <summary>本局开始时的点数基线（续局后按快照恢复，用于结算分数变化）。</summary>
    public IReadOnlyList<int> ScoresAtRoundStart => _scoresAtRoundStart;

    // ── 命令入口 ─────────────────────────────────────────────────

    public void Execute(GameCommand command)
    {
        if (command is null)
        {
            return;
        }

        // 玩家命令到达时唤醒 AI 节奏等待，避免 120ms 的停顿叠加在人感上（审计 P3-12）。
        _stepSignal.Set();

        try
        {
            using var perfExecute = PerfProbe.Measure("command.handle");
            if (command.SnapshotRevision != 0
                && command.SnapshotRevision != _snapshot.Revision
                && command.Kind is not (GameCommandKind.StartMatch or GameCommandKind.ResetAll
                    or GameCommandKind.ApplySettings or GameCommandKind.Resume))
            {
                Notify(L.T("app.runtime.msg.snapshotStale"), true);
                EmitState();
                return;
            }

            switch (command.Kind)
            {
                case GameCommandKind.StartMatch:
                    StartMatch(command.Mode);
                    break;
                case GameCommandKind.Resume:
                    Resume(command.Save);
                    break;
                case GameCommandKind.Discard:
                    HumanDiscard(command.Index);
                    break;
                case GameCommandKind.Chi:
                    HumanMeld(MeldType.Chi, command.Option);
                    break;
                case GameCommandKind.Pon:
                    HumanMeld(MeldType.Pon, 0);
                    break;
                case GameCommandKind.KanMinkan:
                    HumanMeld(MeldType.Minkan, 0);
                    break;
                case GameCommandKind.KanAn:
                    HumanKanSelf(MeldType.Ankan);
                    break;
                case GameCommandKind.KanKakan:
                    HumanKanSelf(MeldType.Kakan);
                    break;
                case GameCommandKind.Tsumo:
                    HumanTsumo();
                    break;
                case GameCommandKind.Ron:
                    HumanRon();
                    break;
                case GameCommandKind.DeclareCall:
                    HumanDeclareCall(command.Index);
                    break;
                case GameCommandKind.Pass:
                    Pass();
                    break;
                case GameCommandKind.Flow:
                    HumanFlow(command.Text);
                    break;
                case GameCommandKind.NextRound:
                    NextRound();
                    break;
                case GameCommandKind.ResetAll:
                    ResetAll();
                    break;
                case GameCommandKind.ApplySettings:
                    ApplySettings(command.Settings);
                    break;
                default:
                    Notify(L.T("app.runtime.msg.unknownCommand", ("kind", command.Kind)), true);
                    break;
            }
        }
        catch (Exception ex)
        {
            Emit(new ErrorEvent(ex.Message));
            EmitState();
        }
    }

    /// <summary><c>startMode(target)</c>：setMode → handNumber++ → startNewRound。</summary>
    private void RefreshModelState() => _discardOnly = !NeuralPolicyAi.HasUsableWeights();

    public void StartMatch(int mode)
    {
        RefreshModelState();
        _modeTarget = Math.Max(1, mode);
        _engine.SetMode(_modeTarget);
        _firstDeal = true;
        ResetCounters();
        _roundLog?.Clear();
        _message = null;
        _engine.HandNumber++;
        if (RotatePersonaPerMatch)
        {
            _personaSeed = (uint)(_random.NextDouble() * uint.MaxValue);
        }

        ApplySeatModes();
        AssignAiLineup();
        StartNewRoundInternal();
        RunLoop();
        _saveStore?.SaveNow(CaptureSave(inProgress: true));
    }

    /// <summary>人类座位开关（smoke 的 <c>--smoke-ai-call</c> 需要四家全 AI）。</summary>
    private void ApplySeatModes()
    {
        _engine.Players[0].IsHuman = !AllSeatsAi;
    }

    /// <summary>会话恢复：应用存档头 → handNumber++ → 开新局（与 Web 侧 <c>maybeResume</c> 同序）。</summary>
    public void Resume(SaveState? save)
    {
        RefreshModelState();
        if (save is null || !save.InProgress)
        {
            Notify(L.T("app.runtime.msg.noSave"), false);
            return;
        }

        _modeTarget = Math.Max(1, save.ModeTarget);
        _engine.SetMode(_modeTarget);

        if (save.Snapshot is { } snapshot
            && Enum.TryParse(save.Phase, out MatchPhase savedPhase)
            && savedPhase is MatchPhase.Idle or MatchPhase.HumanDiscard or MatchPhase.HumanMeld
                or MatchPhase.HumanRon or MatchPhase.RoundEnded or MatchPhase.MatchOver)
        {
            _engine.RestoreSnapshot(snapshot);
            // 快照是局中状态；用恢复时的点数作为本局结算前的基线，
            // 否则会拿开赛初始点数去减，出现“一家和牌、家家加分”。
            _scoresAtRoundStart = _engine.Scores.ToArray();
            _firstDeal = false;
            ResetCounters();
            _roundLog?.Clear();
            _phase = savedPhase;
            _message = L.T("app.runtime.msg.resumed", ("label", _engine.RoundLabel()));
            if (savedPhase == MatchPhase.HumanDiscard)
            {
                BeginHumanTurn();
                EmitState();
                return;
            }

            if (savedPhase is MatchPhase.HumanMeld or MatchPhase.HumanRon
                && TryRestorePendingWindow(savedPhase))
            {
                return;
            }

            EmitState();
            if (savedPhase is MatchPhase.Idle)
            {
                RunLoop();
            }

            return;
        }

        // 强类型恢复，不再反射写引擎私有字段（复核 P3-13）。
        _engine.RestoreProgress(
            save.HandsPlayed,
            save.HandNumber,
            save.DealerIndex,
            save.Honba,
            save.RoundWindIdx,
            save.DealerCount,
            save.Scores);
        _engine.RestoreCallState(save.IsCalled, save.CallWinBanned, save.CallWinBannedNextHand);
        _engine.RestorePot(save.PotPoints);

        _firstDeal = false;
        ResetCounters();
        _roundLog?.Clear();

        if (_engine.HandNumber < 1)
        {
            _engine.HandNumber = 1;
        }
        else
        {
            _engine.HandNumber++;
        }

        AssignAiLineup();
        StartNewRoundInternal();
        Emit(new MessageEvent(L.T("app.runtime.msg.resumed", ("label", _engine.RoundLabel())), false));
        RunLoop();    }

    /// <summary>恢复存档时重建人类副露/荣和窗口；失败返回 false。</summary>
    private bool TryRestorePendingWindow(MatchPhase phase)
    {
        int human = HumanIndex;
        if (human < 0 || _engine.RoundDiscards.Count == 0)
        {
            return false;
        }

        RoundDiscard last = _engine.RoundDiscards[^1];
        if (phase == MatchPhase.HumanMeld)
        {
            var observation = SelfPlayDriver.BuildObservation(_engine, -1, last.PlayerIndex, last.Tile);
            var options = AiPlayer.GetMeldOptions(observation);
            bool canKan = options.Kan.Contains(human);
            bool canPon = options.Pon.Contains(human);
            bool canChi = options.Chi == human;
            if (!canKan && !canPon && !canChi)
            {
                return false;
            }

            _pendingChiList.Clear();
            if (canChi)
            {
                _pendingChiList.AddRange(AiPlayer.ChiOptions(_engine.Players[human].Hand, last.Tile));
            }

            _pendingMeld = new PendingMeld(last.Tile, last.PlayerIndex);
            _phase = MatchPhase.HumanMeld;
            _message = L.T("app.runtime.msg.meldChance", ("tile", Display(last.Tile)));
            BeginHumanTurn();
            EmitState();
            return true;
        }

        WinResult? result = TryRon(human, last.Tile);
        if (result is null)
        {
            return false;
        }

        _pendingRon = new PendingRon(last.Tile, result, last.PlayerIndex);
        _phase = MatchPhase.HumanRon;
        _message = L.T("app.runtime.msg.ronChance",
            ("tile", Display(last.Tile)), ("fu", result.TotalFu ?? 0));
        BeginHumanTurn();
        EmitState();
        return true;
    }

    /// <summary>清掉本局尚未结束的荣和/副露窗口；只属于当前这一手。</summary>
    private void ClearPendingInteractions()
    {
        _pendingRon = null;
        _pendingMeld = null;
        _pendingChiList.Clear();
    }

    /// <summary>清掉上一局的结算结果投影；新局/重置前必须调用，局末展示期间例外。</summary>
    private void ClearRoundResults()
    {
        _lastOutcome = null;
        _lastDetails = Array.Empty<SettlementDetail>();
        _scoresBeforeWin = null;
    }

    /// <summary>清掉本局公开节奏/压力状态，避免把上一场的手感带进下一场。</summary>
    private void ClearPerceptionState()
    {
        _tablePressure.Reset();
        Array.Clear(_lastReactionMs);
        _humanTurnStartedAt = 0;
    }

    /// <summary>完整重置（回到未开局）。</summary>
    public void ResetAll()
    {
        _phase = MatchPhase.Idle;
        _firstDeal = true;
        _message = L.T("app.runtime.msg.reset");
        // 规则集可能在设置里切过：重置时按当前设置重建判役器与引擎，否则会退回默认七子。
        var ruleset = CurrentRuleset;
        _checker = CreateChecker();
        _engine = new MahjongEngine(SharedPoints, _checker, SharedYaku, _random, ruleset);
        _engine.SetMode(_modeTarget);
        _engine.Players[0].IsHuman = !AllSeatsAi;
        _engine.Players[0].IsDealer = true;
        _engine.UpdateSeatWinds();
        _scoresAtRoundStart = _engine.Scores.ToArray();
        ResetCounters();
        _roundLog?.Clear();
        EmitState();
        Emit(new MessageEvent(L.T("app.runtime.msg.reset"), false));
    }

    /// <summary>hot-apply 设置（可选役 / recordTiles / 长考秒数）。</summary>
    public void ApplySettings(Settings? settings)
    {
        if (settings is null)
        {
            return;
        }

        _settings.CopyFrom(settings);
        RotatePersonaPerMatch = _settings.AiPersonaRotate;
        if (_roundLog is not null)
        {
            _roundLog.Enabled = _settings.RecordTiles;
        }

        ApplyOptionalYaku();
        EmitState();
    }

    /// <summary><c>advanceRound</c> + 开下一局（局末按钮）。</summary>
    public void NextRound()
    {
        if (_engine.MatchOver || _phase == MatchPhase.MatchOver)
        {
            Notify(L.T("app.runtime.msg.matchOver"), false);
            return;
        }

        if (!_engine.GameOver)
        {
            Notify(L.T("app.runtime.msg.roundNotOver"), false);
            return;
        }

        // 局末确认闸门：AI 在 FinishRound 已自动确认；人类按键才确认。
        // 未全部确认前不推进、不摸下一局的牌。
        if (AutoPilot || AllSeatsAi)
        {
            _roundGate.ConfirmAll();
        }
        else if (HumanIndex >= 0)
        {
            _roundGate.Confirm(HumanIndex);
        }

        if (!_roundGate.AllConfirmed)
        {
            _phase = MatchPhase.RoundEnded;
            _message = L.T("app.runtime.msg.waitingOthers");
            EmitState();
            return;
        }

        _roundGate.Reset();
        ClearPendingInteractions();
        _lastOutcome = null;
        _message = null;
        _phase = MatchPhase.Idle;

        if (_engine.AdvanceRound())
        {
            _engine.HandNumber++;
            // JS saveSessionState 的时机：handsPlayed 已 +1、handNumber 仍是刚结束的那局。
            _saveStore?.SaveNow(CaptureSave(inProgress: true));
            StartNewRoundInternal();
            RunLoop();
            return;
        }

        _phase = MatchPhase.MatchOver;
        RecordMatchStatsOnce();
        _saveStore?.SaveNow(CaptureSave(inProgress: false));
        Emit(new MatchOverEvent("match-over"));
        EmitState();
    }

    /// <summary>构造当前可写入磁盘的存档（字段与 Web 侧同名）。</summary>
    public SaveState CaptureSave(bool inProgress) => new()
    {
        Session = _session,
        SavedAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
        Version = BuildInfo.Version.Split(' ')[0],
        PlayerUUID = string.Empty,
        ModeTarget = _modeTarget,
        HandsPlayed = _engine.HandsPlayed,
        HandNumber = _engine.HandNumber,
        Scores = _engine.Scores.ToArray(),
        DealerIndex = _engine.DealerIndex,
        Honba = _engine.Honba,
        RoundWindIdx = _engine.RoundWindIdx,
        DealerCount = _engine.DealerCount,
        InProgress = inProgress && !_engine.MatchOver,
        IsCalled = _engine.Players.Select(p => p.IsCalled).ToArray(),
        CallWinBanned = _engine.CallWinBanned.ToArray(),
        CallWinBannedNextHand = _engine.CallWinBannedNextHand.ToArray(),
        PotPoints = _engine.PotPoints,
        Snapshot = _engine.CaptureSnapshot(),
        Phase = _phase.ToString(),
    };

    // ── 主循环 ───────────────────────────────────────────────────

    /// <summary>一直推进到「需要人类决策」或「本局结束」。</summary>
    private void RunLoop()
    {
        int guard = 0;
        while (true)
        {
            if (++guard > 200_000)
            {
                throw new InvalidOperationException(L.T("app.runtime.err.deadloop"));
            }

            if (_phase is MatchPhase.RoundEnded or MatchPhase.MatchOver)
            {
                return;
            }

            if (_engine.GameOver)
            {
                FinishRound();
                return;
            }

            if (_pendingRon is not null)
            {
                _phase = MatchPhase.HumanRon;
                BeginHumanTurn();
                if (AutoPilot)
                {
                    AutoPilotStep();
                    continue;
                }

                EmitState();
                return;
            }

            if (_pendingMeld is not null)
            {
                _phase = MatchPhase.HumanMeld;
                BeginHumanTurn();
                if (AutoPilot)
                {
                    AutoPilotStep();
                    continue;
                }

                EmitState();
                return;
            }

            int turn = _engine.TurnIndex;
            var player = _engine.Players[turn];

            if (player.IsHuman)
            {
                if (!PrepareHumanTurn(player))
                {
                    return;
                }

                _phase = MatchPhase.HumanDiscard;
                BeginHumanTurn();
                SetHumanWinHint(player);
                if (AutoPilot)
                {
                    AutoPilotStep();
                    continue;
                }

                EmitState();
                return;
            }

        using (PerfProbe.Measure("ai.turn"))
        {
            int actingSeat = _engine.TurnIndex;
            int shantenBefore = actingSeat is >= 0 and < 4
                ? Shanten.Calculate(_engine.Players[actingSeat].Hand, _engine.Players[actingSeat].Melds).Shanten
                : 9;
            AiTurn();
            if (actingSeat is >= 0 and < 4)
            {
                AiPersona persona = PersonaFor(actingSeat);
                int reactionMs = AiPacing.ComputeReactionMs(
                    persona,
                    _tablePressure[actingSeat],
                    _engine.Wall.Count,
                    shantenBefore,
                    MatchSeed,
                    actingSeat,
                    _engine.HandNumber,
                    _settings.AiReactionScale);
                _lastReactionMs[actingSeat] = reactionMs;
                _tablePressure.ObserveReaction(actingSeat, reactionMs, persona.Attack);
                _tablePressure.Decay(actingSeat);
                if (_settings.AiPersonaMode)
                {
                    RecordEvent(GameEventTypes.Reaction, actingSeat, null,
                        "thinkMs=" + reactionMs.ToString(CultureInfo.InvariantCulture)
                        + ";pace=" + AiPacing.Band(reactionMs));
                }
            }
        }
        if (AiStepDelayMilliseconds > 0 && _phase == MatchPhase.Idle && !_engine.GameOver)
        {
            // 反应时长只作为公开节奏/压力信号，不再拉长实际等待。
            int waitMs = AiStepDelayMilliseconds;
            _stepSignal.Wait(waitMs);
            _stepSignal.Reset();
        }
        }
    }

    /// <summary>人类回合的准备：该摸就摸（JS <c>nextTurn</c> 里的 <c>humanDraw</c>）。</summary>
    private bool PrepareHumanTurn(Player player)
    {
        if (player.SkipDraw)
        {
            player.SkipDraw = false;
            return true;
        }

        if (player.IsDealer && player.Hand.Count == 14 && player.LastDraw is null)
        {
            player.FirstTurn = false;
            return true;
        }

        if (player.TotalTiles() == 13 + player.KongCount())
        {
            var drawn = _engine.DrawFromWall(player);
            if (drawn is null)
            {
                _lastOutcome = MakeOutcome("flow", Array.Empty<int>(), "exhaustive");
                _engine.Flow();
                return false;
            }

            RecordEvent(GameEventTypes.Draw, player.Index, drawn.Value, "wall=" + _engine.Wall.Count);
            RecordStep(player.Index, "draw", drawn.Value);
            EmitState();
        }

        return true;
    }

    /// <summary>AI 的一个完整回合（<c>engine.js aiTurn</c>）。</summary>
    private void AiTurn()
    {
        int pi = _engine.TurnIndex;
        var player = _engine.Players[pi];

        bool isDealerFirst = player.IsDealer
                             && player.Hand.Count == 14
                             && player.LastDraw is null
                             && !player.SkipDraw;

        if (player.SkipDraw)
        {
            player.SkipDraw = false;
        }
        else if (!isDealerFirst)
        {
            var drawn = _engine.DrawFromWall(player);
            if (drawn is null)
            {
                _lastOutcome = MakeOutcome("flow", Array.Empty<int>(), "exhaustive");
                _engine.Flow();
                return;
            }

            RecordEvent(GameEventTypes.Draw, pi, drawn.Value, "wall=" + _engine.Wall.Count);
            RecordStep(pi, "draw", drawn.Value);
            EmitState();
        }
        else
        {
            player.FirstTurn = false;
        }

        if (_discardOnly)
        {
            // 无权重模式：不副露、不报听、不和牌，只按手牌末张弃牌。
            int index = player.Hand.Count - 1;
            var autoDiscard = index >= 0 ? _engine.Discard(player, player.Hand[index]) : null;
            if (autoDiscard is null)
            {
                _lastOutcome = MakeOutcome("flow", Array.Empty<int>(), "exhaustive");
                _engine.Flow();
                return;
            }

            _phase = MatchPhase.Idle;
            RecordEvent(GameEventTypes.Discard, pi, autoDiscard.Value, null);
            RecordStep(pi, "discard", autoDiscard.Value);
            EmitState();
            AfterDiscard(autoDiscard.Value, pi);
            return;
        }

        var observation = SelfPlayDriver.BuildObservation(_engine, pi);
        bool canSelfDraw = player.LastDraw is not null || isDealerFirst;
        var tsumo = AiPlayer.CheckTsumo(observation, _checker);
        if (tsumo.Success && !_engine.IsWinBanned(player) && canSelfDraw)
        {
            DeclareTsumo(pi, tsumo);
            return;
        }

        var kan = AiPlayer.DecideKan(observation);
        if (kan is not null && player.IsCalled)
        {
            bool allowed = kan.Type switch
            {
                MeldType.Ankan => _engine.CallAllowsAnkan(player, kan.Tile, out _),
                MeldType.Kakan => _engine.CallAllowsKakan(player, kan.Tile, out _),
                _ => false,
            };
            if (!allowed)
            {
                // 报听后只允许「听牌形不变」的暗杠、加杠。
                kan = null;
            }
        }

        if (kan is not null)
        {
            if (DoKanWithRobCheck(player, kan.Tile, kan.Type))
            {
                var afterKan = SelfPlayDriver.BuildObservation(_engine, pi);
                var tsumo2 = AiPlayer.CheckTsumo(afterKan, _checker);
                if (tsumo2.Success && !_engine.IsWinBanned(player) && CanSelfDrawAtStartOfTurn(pi))
                {
                    DeclareTsumo(pi, tsumo2);
                    return;
                }
            }
            else
            {
                return;
            }
        }

        var ctx = BuildAiDecisionContext(player);
        var aiDecision = DecideAiDiscard(player, ctx);
        int discardIndex = aiDecision.Index;

        bool declareCall = false;
        bool couldDeclare = !player.IsCalled && _engine.CanDeclareCall(player);
        if (player.IsCalled)
        {
            // 报听后锁手：只能打「听牌张集合不变」的牌；优先按 AI 原选择，不行就摸切。
            discardIndex = EnsureCalledDiscard(player, discardIndex);
        }
        else
        {
            var call = AiCallPolicy.Evaluate(ctx, _aiLevels[pi], AiTuning.Default,
                PreferenceOrder(aiDecision), DecisionStyleFor(pi));
            if (call.Declare && call.DiscardIndex >= 0)
            {
                discardIndex = call.DiscardIndex;
                declareCall = true;
            }
        }

        if (discardIndex < 0 || discardIndex >= player.Hand.Count)
        {
            _lastOutcome = MakeOutcome("flow", Array.Empty<int>(), "exhaustive");
            _engine.Flow();
            return;
        }

        var discarded = _engine.Discard(player, player.Hand[discardIndex]);
        if (discarded is null)
        {
            _lastOutcome = MakeOutcome("flow", Array.Empty<int>(), "exhaustive");
            _engine.Flow();
            return;
        }

        _phase = MatchPhase.Idle;
        RecordEvent(GameEventTypes.Discard, pi, discarded.Value, null);
        RecordStep(pi, "discard", discarded.Value);

        if (declareCall && _engine.DeclareCallWithHand(player, player.Hand))
        {
            RecordCall(pi, "discard");
            _aiCallDeclarations++;
            _aiCallDeclarationsBySeat[pi]++;
            RecordAiReaction(pi, "call");
            _tablePressure.ObserveCall(pi);
            _message = WaitText(player);
        }
        else if (couldDeclare)
        {
            RecordEvent(GameEventTypes.Pass, pi, null, "call");
        }

        EmitState();
        AfterDiscard(discarded.Value, pi);
    }

    /// <summary>AI 报听候选的优先顺序：先按 AI 最终选择，再按评分排名。</summary>
    private static IReadOnlyList<int> PreferenceOrder(AiDecision decision)
    {
        var order = new List<int>(decision.Ranking.Count + 1);
        if (decision.Index >= 0)
        {
            order.Add(decision.Index);
        }

        foreach (var candidate in decision.Ranking)
        {
            if (candidate.Index != decision.Index)
            {
                order.Add(candidate.Index);
            }
        }

        return order;
    }

    /// <summary>报听锁手兜底：AI 的原选择若会改听牌形，退到摸切，再退到任意合法牌。</summary>
    private int EnsureCalledDiscard(Player player, int preferred)
    {
        if (preferred >= 0
            && preferred < player.Hand.Count
            && _engine.CallAllowsDiscard(player, player.Hand[preferred], out _))
        {
            return preferred;
        }

        if (player.LastDraw is Tile drawn)
        {
            int index = player.Hand.IndexOf(drawn);
            if (index >= 0 && _engine.CallAllowsDiscard(player, player.Hand[index], out _))
            {
                return index;
            }
        }

        for (int i = 0; i < player.Hand.Count; i++)
        {
            if (_engine.CallAllowsDiscard(player, player.Hand[i], out _))
            {
                return i;
            }
        }

        return preferred;
    }

    /// <summary>
    /// 按本场种子与设置分配四家 AI 档位；人类座位只占位。
    /// 权重 / 锁座来自 <see cref="Settings"/>，种子来自 <see cref="MatchSeed"/>（同 seed 同结果）。
    /// </summary>
    private void AssignAiLineup()
    {
        var humans = new bool[MahjongEngine.PlayerCount];
        for (int i = 0; i < humans.Length; i++)
        {
            humans[i] = _engine.Players[i].IsHuman;
        }

        int aiSeatCount = 4 - humans.Count(x => x);
        var lineup = AiLineup.FromWeights(
            _settings.AiWeights,
            _personaSeed,
            _settings.AiSeatLocks,
            humans,
            DrawPersonaRoster(Math.Max(1, aiSeatCount)));
        _aiLevels = lineup.Levels.ToArray();
        _aiPersonas = lineup.Personas.ToArray();
        var manualIds = new HashSet<string>(StringComparer.Ordinal);
        for (int seat = 0; seat < 4; seat++)
        {
            string requested = _settings.AiSeatPersonas is { Length: > 0 } ids && seat < ids.Length
                ? ids[seat]
                : string.Empty;
            if (!humans[seat] && !string.IsNullOrWhiteSpace(requested))
            {
                manualIds.Add(AiPersonaCatalog.Get(requested).Id);
            }
        }

        var usedPersonaIds = new HashSet<string>(StringComparer.Ordinal);
        for (int seat = 0; seat < 4; seat++)
        {
            if (humans[seat])
            {
                continue;
            }

            string overrideId = _settings.AiSeatPersonas is { Length: > 0 } ids2 && seat < ids2.Length
                ? ids2[seat]
                : string.Empty;
            if (!string.IsNullOrWhiteSpace(overrideId))
            {
                _aiPersonas[seat] = AiPersonaCatalog.Get(overrideId);
            }
            else if (manualIds.Contains(_aiPersonas[seat].Id))
            {
                // 自动分配不能抢占别家的手动指定角色。
                AiPersona replacement = AiPersonaCatalog.All.FirstOrDefault(p =>
                    !manualIds.Contains(p.Id) && !usedPersonaIds.Contains(p.Id)) ?? AiPersonaCatalog.Default;
                _aiPersonas[seat] = replacement;
            }

            if (!usedPersonaIds.Add(_aiPersonas[seat].Id))
            {
                AiPersona replacement = AiPersonaCatalog.All
                    .FirstOrDefault(p => !usedPersonaIds.Contains(p.Id)) ?? AiPersonaCatalog.Default;
                _aiPersonas[seat] = replacement;
                usedPersonaIds.Add(replacement.Id);
            }
        }

        for (int seat = 0; seat < 4; seat++)
        {
            if (!humans[seat] && _settings.AiPersonaMode)
            {
                _engine.Players[seat].Name = L.T(_aiPersonas[seat].NameKey);
            }
        }

        // A/B 评测：只覆盖焦点座位的档位（其余三家保持 settings 里锁定的 7Neuu / v4）。
        if (AiAbOverride is { } ab && ab.Seat is >= 0 and <= 3)
        {
            _aiLevels[ab.Seat] = ab.Level;
        }

        _personaArchetypes = _settings.AiPersonaMode
            ? _aiPersonas.Select(persona => L.T(persona.ArchetypeKey)).ToArray()
            : Array.Empty<string>();
    }

    /// <summary>每场角色：固定模式按 seed 直接抽；轮换模式用洗牌袋，避免连续重复。</summary>
    private IReadOnlyList<AiPersona> DrawPersonaRoster(int count)
    {
        if (!RotatePersonaPerMatch)
        {
            return AiPersonaCatalog.Pick(_personaSeed, count);
        }

        while (_personaBag.Count < count)
        {
            uint seed = _personaSeed ^ (uint)(_personaBagGeneration++ * 0x9E3779B9u);
            _personaBag.AddRange(AiPersonaCatalog.Pick(seed, AiPersonaCatalog.All.Count));
        }

        var picked = _personaBag.Take(count).ToArray();
        _personaBag.RemoveRange(0, count);
        return picked;
    }

    /// <summary>该座位的 A/B 焦点覆盖；不是焦点座位返回 null。</summary>
    private AiSeatAbOverride? AbOverrideFor(int seat) =>
        AiAbOverride is { } ab && ab.Seat == seat ? ab : null;

    /// <summary>该座位是否开启自动追役（settings 全局开关，或 A/B 焦点座位单独开）。</summary>
    private bool PursuitEnabledFor(int seat) => false;

    /// <summary>该座位生效的五项风格权重（角色化时叠加公开压力；A/B 焦点座位可单独设）。</summary>
    private AiStyle StyleFor(int seat)
    {
        AiSeatAbOverride? ab = AbOverrideFor(seat);
        if (ab is { UsePersonaStyle: true })
        {
            return PersonaStyleFor(seat);
        }

        if (AllSeatsPersonaStyle)
        {
            return PersonaStyleFor(seat);
        }

        if (ab?.Style is { } abStyle)
        {
            return abStyle;
        }

        if (!_settings.AiPersonaMode || !_settings.AiPersonaStyle)
        {
            return _settings.AiStyle;
        }

        return PersonaStyleFor(seat);
    }

    private AiStyle PersonaStyleFor(int seat)
    {
        AiPersona persona = PersonaFor(seat);
        double pressure = _tablePressure[seat];
        double attack = persona.Attack + pressure * persona.PressureGain * 0.25;
        double defense = persona.Defense + pressure * persona.PressureGain * 0.25;
        return (persona.ToStyle() with
        {
            Attack = attack,
            Defense = defense,
        }).Clamped();
    }

    /// <summary>新决策点（弃牌/报听/副露）是否使用角色特质；未开启时保持旧 7Neuu/AiStyle 语义。</summary>
    private AiStyle DecisionStyleFor(int seat) => AiStyle.Default;

    /// <summary>该座位角色；人类座位返回 Default。</summary>
    private AiPersona PersonaFor(int seat) =>
        seat is >= 0 and < 4 ? _aiPersonas[seat] : AiPersonaCatalog.Default;

    /// <summary>该座位策略网权重路径（null = 生产默认 v4）；A/B 焦点座位可指向 v2。</summary>
    private string? PolicyWeightsFor(int seat)
    {
        AiSeatAbOverride? ab = AbOverrideFor(seat);
        if (!string.IsNullOrWhiteSpace(ab?.PersonaPolicyDir))
        {
            string path = Path.Combine(ab.PersonaPolicyDir!, "persona_policy_" + PersonaFor(seat).Id + ".json");
            if (File.Exists(path))
            {
                return path;
            }
        }

        return ab?.PolicyWeightsPath;
    }

    private string? PersonaResidualPathFor(int seat)
    {
        AiSeatAbOverride? ab = AbOverrideFor(seat);
        if (!string.IsNullOrWhiteSpace(ab?.PersonaResidualDir))
        {
            string path = Path.Combine(ab.PersonaResidualDir!, "persona_residual_" + PersonaFor(seat).Id + ".json");
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    /// <summary>走新 AI（<see cref="TieredAi"/>）做一次弃牌决策，并累计耗时 / 次数。</summary>
    private AiDecision DecideAiDiscard(Player player, AiDecisionContext ctx)
    {
        long started = Stopwatch.GetTimestamp();
        try
        {
            // A/B 评测用：指定座位改走小策略网，其余仍走 TieredAi。
            int seatIndex = player.Index;
            if (seatIndex < 0)
            {
                for (int i = 0; i < _engine.Players.Count; i++)
                {
                    if (ReferenceEquals(_engine.Players[i], player))
                    {
                        seatIndex = i;
                        break;
                    }
                }
            }

            if (NeuralSeats.Contains(seatIndex) || _aiLevels[player.Index] == AiLevel.Neural)
            {
                // 7Neuu 自动追役原型：只有该座位档位是 Neural 且开启追役时才跑判定；
                // A/B 焦点座位可用单独的权重路径（v2）与风格，其余座位仍走默认 v4。
                int decisiveSeat = player.Index;
                string? weightsPath = PolicyWeightsFor(decisiveSeat);
                AiStyle style = StyleFor(decisiveSeat);
                AiStyle decisionStyle = DecisionStyleFor(decisiveSeat);
                int idx = PersonaResidualPathFor(decisiveSeat) is { } residualPath
                            ? PersonaResidualAi.ChooseDiscard(ctx, residualPath, weightsPath)
                            : NeuralPolicyAi.ChooseDiscard(
                                ctx, decisionStyle, weightsPath, adaptiveDefense: true);
                if (idx >= 0)
                {
                    var fallback = TieredAi.Decide(ctx, _aiLevels[player.Index], _random);
                    NeuralDecisions++;
                    if (fallback.Index != idx)
                    {
                        NeuralDifferent++;
                    }

                    return fallback with { Index = idx };
                }
            }

            return TieredAi.Decide(ctx, _aiLevels[player.Index], _random);
        }
        finally
        {
            _aiDiscardDecisions++;
            _aiDiscardDecisionsBySeat[player.Index]++;
            _aiDecisionTotalMilliseconds +=
                (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        }
    }

    /// <summary>
    /// 追役原型：该座位此刻是否允许报听。未开启 / 非 7Neuu / 不在追役状态时恒为 true
    /// （= 旧行为）；门清目标接近成型才允许锁手报听。
    /// </summary>
    private bool PursuitAllowsCall(int seat) => true;

    /// <summary>
    /// 追役原型：该座位此刻是否允许这副露。字一色永远允许（唯一例外）；
    /// 门清目标一律拒绝；混一色 / 清一色按副露 / 追役权重折算，目标花色以外的副露拒绝。
    /// </summary>
    private bool PursuitAllowsMeld(int seat, IReadOnlyList<Tile>? meldTiles) => true;

    /// <summary>一副露涉及的牌（吃取三张组合，碰 / 杠按三张同牌近似）。</summary>
    private static IReadOnlyList<Tile> MeldTiles(AiMeldDecision decision, Tile discarded)
    {
        if (decision.ChiTrio is { Count: > 0 } trio)
        {
            return trio;
        }

        return new[] { discarded, discarded, discarded };
    }

    /// <summary>用「该玩家可见」的信息构造新 AI 的弃牌输入（不含别家手牌 / 牌山）。</summary>
    private AiDecisionContext BuildAiDecisionContext(Player player)
    {
        var allDiscards = new List<IReadOnlyList<Tile>>(MahjongEngine.PlayerCount);
        var allMelds = new List<IReadOnlyList<EngineMeld>>(MahjongEngine.PlayerCount);
        var opponentMelds = new List<EngineMeld>();
        for (int seat = 0; seat < MahjongEngine.PlayerCount; seat++)
        {
            var other = _engine.Players[seat];
            allDiscards.Add(other.Discards);
            allMelds.Add(other.Melds);
            if (seat != player.Index)
            {
                opponentMelds.AddRange(other.Melds);
            }
        }

        return new AiDecisionContext(
            player.Hand,
            player.Melds,
            player.Discards,
            allDiscards,
            opponentMelds,
            _engine.Honba,
            _engine.Wall.Count,
            _engine.Scores.ToArray(),
            player.SeatWind,
            _engine.RoundWind,
            player.AnkanCount,
            player.MinkanCount)
        {
            PlayerIndex = player.Index,
            AllMelds = allMelds,
            // A/B 焦点座位可在 Shura 档单独启用 MCTS；其余座位沿用 settings。
            MctsEnabled = _settings.AiMctsEnabled
                || AbOverrideFor(player.Index)?.MctsEnabled == true,
            FirstTurn = player.FirstTurn,
            Style = DecisionStyleFor(player.Index),
            Checker = _checker,
        };
    }

    /// <summary>快照调试字段用的档位名（与枚举同名，ASCII）。</summary>
    private IReadOnlyList<string> AiLevelWires() =>
        _aiLevels.Select(level => level.ToString()).ToArray();

    /// <summary>快照展示用角色原型（本地化，已在分配角色时缓存）。</summary>
    private IReadOnlyList<string> PersonaArchetypes() => _personaArchetypes;

    /// <summary>出牌后的反应链：特殊流局 → 人类荣和 → 他家荣和 → 杠/碰/吃（<c>afterDiscard</c>）。</summary>
    private void AfterDiscard(Tile discarded, int discPlayer)
    {
        if (_engine.CheckSpecialFlow())
        {
            _lastOutcome = MakeOutcome("special_flow", Array.Empty<int>(), "four_wind_repeat");
            return;
        }

        int human = HumanIndex;
        if (human >= 0 && human != discPlayer && !_engine.IsWinBanned(_engine.Players[human]))
        {
            var result = TryRon(human, discarded);
            if (result is not null)
            {
                _pendingRon = new PendingRon(discarded, result, discPlayer);
                _pendingChiList.Clear();
                _phase = MatchPhase.HumanRon;
                BeginHumanTurn();
                _message = L.T("app.runtime.msg.ronChance", ("tile", Display(discarded)), ("fu", result.TotalFu ?? 0));
                return;
            }

            // 报听错和：手牌成和形但赋不足起和线，照样给荣和窗口（点了就走错和罚）。
            int misfireFu = RonMisfireFu(human, discarded);
            if (misfireFu > 0)
            {
                _pendingRon = new PendingRon(discarded, null, discPlayer, misfireFu);
                _pendingChiList.Clear();
                _phase = MatchPhase.HumanRon;
                BeginHumanTurn();
                _message = L.T("app.runtime.msg.misfireRisk", ("fu", misfireFu), ("base", _engine.BaseFu));
                return;
            }
        }

        var candidates = CheckRonForAi(discarded, discPlayer);
        if (candidates.Count > 0)
        {
            DeclareMultiRon(candidates, discPlayer, discarded);
            return;
        }

        CheckMelds(discarded, discPlayer);
    }

    private void CheckMelds(Tile discarded, int discPlayer)
    {
        int human = HumanIndex;
        if (human >= 0 && human != discPlayer && !_engine.Players[human].IsCalled)
        {
            var observation = SelfPlayDriver.BuildObservation(_engine, -1, discPlayer, discarded);
            var options = AiPlayer.GetMeldOptions(observation);
            bool canKan = options.Kan.Contains(human);
            bool canPon = options.Pon.Contains(human);
            bool canChi = options.Chi == human;
            if (canKan || canPon || canChi)
            {
                _pendingChiList.Clear();
                if (canChi)
                {
                    _pendingChiList.AddRange(AiPlayer.ChiOptions(_engine.Players[human].Hand, discarded));
                }

                _pendingMeld = new PendingMeld(discarded, discPlayer);
                _phase = MatchPhase.HumanMeld;
                BeginHumanTurn();
                _message = L.T("app.runtime.msg.meldChance", ("tile", Display(discarded)));
                return;
            }
        }

        if (_discardOnly)
        {
            NextTurnInternal();
            return;
        }

        var meldObservation = SelfPlayDriver.BuildObservation(_engine, -1, discPlayer, discarded);
        var meldOptions = AiPlayer.GetMeldOptions(meldObservation);
        var decision = AiPlayer.DecideMeld(meldObservation, _random.NextDouble(), MeldStyleFor);
        if (!decision.Applied)
        {
            RecordMeldPasses(meldOptions, discPlayer, -1);
            NextTurnInternal();
            return;
        }

        // 报听后禁吃碰（含明杠）：AI 决策层直接避开，不依赖规则层抛异常。
        // 追役原型：7Neuu 在追役状态（门清目标 / 高追役权重）下同样拒绝副露。
        if (_engine.Players[decision.Target].IsCalled
            || !PersonaAllowsMeld(decision.Target, decision)
            || MeldWorsensHand(decision.Target, decision, discarded))
        {
            RecordMeldPasses(meldOptions, discPlayer, -1);
            NextTurnInternal();
            return;
        }

        RecordMeldPasses(meldOptions, discPlayer, decision.Target);
        RecordAiReaction(decision.Target, "meld");
        ApplyMeldCore(decision.Target, decision.Type, discarded, discPlayer, decision.ChiTrio);
    }

    /// <summary>角色副露倾向的极端值裁决；中性/普通角色不改变既有决策。</summary>
    private AiStyle MeldStyleFor(int seat) => DecisionStyleFor(seat);

    /// <summary>只拦“越碰越慢”的副露；不改变正常同向听 / 加速碰。</summary>
    private bool MeldWorsensHand(int seat, AiMeldDecision decision, Tile discarded)
    {
        var player = _engine.Players[seat];
        int before = Shanten.Calculate(player.Hand, player.Melds).Shanten;
        var hand = new List<Tile>(player.Hand);
        if (decision.Type is MeldType.Chi && decision.ChiTrio is { Count: > 0 } trio)
        {
            bool skippedDiscard = false;
            foreach (Tile tile in trio)
            {
                if (!skippedDiscard && tile == discarded)
                {
                    skippedDiscard = true;
                    continue;
                }

                hand.Remove(tile);
            }
        }
        else
        {
            int remove = decision.Type is MeldType.Minkan ? 3 : 2;
            for (int i = 0; i < remove; i++)
            {
                hand.Remove(discarded);
            }
        }

        var melds = new List<EngineMeld>(player.Melds)
        {
            new(decision.Type, decision.Type is MeldType.Minkan
                ? new[] { discarded, discarded, discarded, discarded }
                : MeldTiles(decision, discarded)),
        };
        return Shanten.Calculate(hand, melds).Shanten > before;
    }

    private bool PersonaAllowsMeld(int seat, AiMeldDecision decision)
    {
        if (!_settings.AiPersonaMode || (!_settings.AiPersonaStyle && !AllSeatsPersonaStyle) || !decision.Applied)
        {
            return true;
        }

        if (decision.Type is MeldType.Minkan or MeldType.Ankan or MeldType.Kakan)
        {
            return true;
        }

        double meld = PersonaFor(seat).Meld;
        if (meld >= 1.55)
        {
            return true;
        }

        return meld > 0.55;
    }

    /// <summary>AI 有副露窗口但没动：写入公开 pass 事件（人类窗口由 UI 的过按钮记录）。</summary>
    private void RecordMeldPasses(AiMeldOptions options, int discPlayer, int chosenSeat)
    {
        int human = HumanIndex;
        for (int seat = 0; seat < MahjongEngine.PlayerCount; seat++)
        {
            if (seat == discPlayer || seat == chosenSeat || seat == human)
            {
                continue;
            }

            bool can = options.Kan.Contains(seat) || options.Pon.Contains(seat) || options.Chi == seat;
            if (can)
            {
                RecordEvent(GameEventTypes.Pass, seat, null, "meld");
            }
        }
    }

    private void NextTurnInternal()
    {
        _engine.NextTurn();
        if (_engine.GameOver && _lastOutcome is null)
        {
            _lastOutcome = MakeOutcome("flow", Array.Empty<int>(), "exhaustive");
        }
    }

    // ── 人类操作（core：只做动作；public：动作 + 续跑）──────────

    private void BeginHumanTurn()
    {
        _humanTurnStartedAt = Stopwatch.GetTimestamp();
    }

    /// <summary>AI 的副露/荣和/报听反应也进入公开节奏；不改变决策。</summary>
    private void RecordAiReaction(int seat, string detail)
    {
        if (!_settings.AiPersonaMode || seat is < 0 or > 3)
        {
            return;
        }

        AiPersona persona = PersonaFor(seat);
        int shanten = Shanten.Calculate(_engine.Players[seat].Hand, _engine.Players[seat].Melds).Shanten;
        int ms = AiPacing.ComputeReactionMs(
            persona,
            _tablePressure[seat],
            _engine.Wall.Count,
            shanten,
            MatchSeed,
            seat,
            _engine.HandNumber,
            _settings.AiReactionScale);
        _lastReactionMs[seat] = ms;
        _tablePressure.ObserveReaction(seat, ms, persona.Attack);
        RecordEvent(GameEventTypes.Reaction, seat, null,
            "thinkMs=" + ms.ToString(CultureInfo.InvariantCulture)
            + ";pace=" + AiPacing.Band(ms)
            + ";detail=" + detail);
    }

    /// <summary>人类思考速度也成为公开节奏：记录 reaction、更新压力、清空计时起点。</summary>
    private void RecordHumanReaction()
    {
        int human = HumanIndex;
        if (human < 0 || _humanTurnStartedAt == 0)
        {
            return;
        }

        double elapsed = (Stopwatch.GetTimestamp() - _humanTurnStartedAt) * 1000.0 / Stopwatch.Frequency;
        _humanTurnStartedAt = 0;
        int ms = Math.Clamp((int)Math.Round(elapsed), AiPacing.MinReactionMs, AiPacing.MaxReactionMs);
        _lastReactionMs[human] = ms;
        _tablePressure.ObserveReaction(human, ms, 1.0);
        if (_settings.AiPersonaMode)
        {
            RecordEvent(GameEventTypes.Reaction, human, null,
                "thinkMs=" + ms.ToString(CultureInfo.InvariantCulture)
                + ";pace=" + AiPacing.Band(ms));
        }
    }

    public void HumanDiscard(int index)
    {
        if (!RequireHumanDiscard())
        {
            return;
        }

        if (DiscardCore(index))
        {
            RecordHumanReaction();
            RunLoop();
        }
    }

    public void HumanMeld(MeldType type, int chiOption)
    {
        if (_phase != MatchPhase.HumanMeld || _pendingMeld is null)
        {
            Notify(L.T("app.runtime.msg.noMeldChance"), false);
            return;
        }

        if (MeldCore(type, chiOption))
        {
            RecordHumanReaction();
        }

        RunLoop();
    }

    public void HumanKanSelf(MeldType type)
    {
        if (!RequireHumanDiscard())
        {
            return;
        }

        if (!CanSelfDrawAtStartOfTurn(HumanIndex))
        {
            Notify(L.T("app.runtime.msg.mustDiscardAfterMeld"), false);
            EmitState();
            return;
        }

        if (KanSelfCore(type))
        {
            RecordHumanReaction();
        }

        RunLoop();
    }

    public void HumanTsumo()
    {
        if (!RequireHumanDiscard())
        {
            return;
        }

        // 碰/吃/明杠之后没有摸牌动作：必须先打出一张，不能直接和牌。
        if (!CanSelfDrawAtStartOfTurn(HumanIndex))
        {
            Notify(L.T("app.runtime.msg.mustDiscardAfterMeld"), false);
            EmitState();
            return;
        }

        if (TsumoCore())
        {
            RecordHumanReaction();
        }

        RunLoop();
    }

    public void HumanRon()
    {
        if (_phase != MatchPhase.HumanRon || _pendingRon is null)
        {
            Notify(L.T("app.runtime.msg.noRonChance"), false);
            return;
        }

        if (RonCore())
        {
            RecordHumanReaction();
        }

        RunLoop();
    }

    /// <summary>
    /// 报听（叫胡）。出牌阶段：<paramref name="index"/> 是要打出的那张手牌，打出后立即宣言；
    /// 副露 / 荣和窗口：传 -1，按当前 13 张形判定。无二次确认、不可主动取消。
    /// </summary>
    public void HumanDeclareCall(int index)
    {
        int human = HumanIndex;
        if (human < 0)
        {
            return;
        }

        var player = _engine.Players[human];
        if (player.IsCalled)
        {
            Notify(L.T("app.runtime.msg.alreadyCalled"), false);
            return;
        }

        // 副露窗口（吃碰杠）/ 荣和窗口：手牌已是 13 张形（荣和窗口临时留着待牌，按去掉待牌算）。
        if (_phase is MatchPhase.HumanMeld or MatchPhase.HumanRon)
        {
            var hand = _phase == MatchPhase.HumanRon && _pendingRon is PendingRon pending && !pending.IsMisfire
                ? WithoutTile(player.Hand, pending.Tile)
                : new List<Tile>(player.Hand);

            if (!_engine.DeclareCallWithHand(player, hand))
            {
                Notify(L.T("app.runtime.msg.handNotTenpai"), false);
                EmitState();
                return;
            }

            RecordCall(human, "window");
            _message = WaitText(player);
            EmitState();
            return;
        }

        if (_phase != MatchPhase.HumanDiscard || _engine.TurnIndex != human)
        {
            Notify(L.T("app.runtime.msg.cannotCallNow"), false);
            return;
        }

        if (index < 0 || index >= player.Hand.Count)
        {
            Notify(L.T("app.runtime.msg.pickTileToCall"), false);
            return;
        }

        var tile = player.Hand[index];

        // 14 张（自家摸牌后）报听：这一步同时弃牌 + 锁手（牌形口径，不要求赋达起和线）。
        // 失败时不弃牌：按钮可用性与这里用同一套判定（MahjongEngine.CanDeclareCall）。
        if (!_engine.DeclareCallAfterDiscard(player, tile))
        {
            Notify(L.T("app.runtime.msg.breaksTenpai"), false);
            EmitState();
            return;
        }

        _phase = MatchPhase.Idle;
        RecordEvent(GameEventTypes.Discard, human, tile, null);
        RecordStep(human, "discard", tile);

        RecordCall(human, "discard");
        _message = WaitText(player);
        EmitState();
        AfterDiscard(tile, human);

        // 出牌阶段的报听已经完成弃牌，必须自己把主循环续上：
        // AfterDiscard 只把回合交给下一家（或开副露 / 荣和窗口），不会替 AI 行动；
        // 漏掉这一句会让牌局停在 Idle —— 不能出牌、AI 也不行动。
        RunLoop();
    }

    /// <summary>报听事件：日志 / 回放事件名统一 <c>call</c>。</summary>
    private void RecordCall(int playerIndex, string via)
    {
        RecordEvent(GameEventTypes.Call, playerIndex, null, "call:" + via);
        RecordStep(playerIndex, "call", null, "via=" + via);
    }

    /// <summary>手牌去掉一张指定牌（不改原列表）。</summary>
    private static List<Tile> WithoutTile(IReadOnlyList<Tile> hand, Tile tile)
    {
        var copy = new List<Tile>(hand);
        int index = copy.IndexOf(tile);
        if (index >= 0)
        {
            copy.RemoveAt(index);
        }

        return copy;
    }

    public void Pass()
    {
        RecordHumanReaction();
        switch (_phase)
        {
            case MatchPhase.HumanRon:
                PassRonCore();
                RunLoop();
                break;
            case MatchPhase.HumanMeld:
                PassMeldCore();
                RunLoop();
                break;
            default:
                Notify(L.T("app.runtime.msg.noPendingAction"), false);
                break;
        }
    }

    public void HumanFlow(string? reason)
    {
        if (!RequireHumanDiscard())
        {
            return;
        }

        if (!FlowCore(reason))
        {
            return;
        }

        RunLoop();
    }

    private bool RequireHumanDiscard()
    {
        int human = HumanIndex;
        if (_phase != MatchPhase.HumanDiscard || human < 0 || _engine.TurnIndex != human)
        {
            Notify(L.T("app.runtime.msg.notYourDiscard"), false);
            return false;
        }

        return true;
    }

    private bool DiscardCore(int index)
    {
        int human = HumanIndex;
        if (human < 0)
        {
            return false;
        }

        var player = _engine.Players[human];
        if (index < 0 || index >= player.Hand.Count)
        {
            Notify(L.T("app.runtime.msg.discardIndexOutOfRange"), false);
            return false;
        }

        // 报听锁手：打这张会改听牌张 → 拒绝并提示（引擎里还有一层兜底）。
        if (!_engine.CallAllowsDiscard(player, player.Hand[index], out string? callReason))
        {
            Notify(callReason ?? L.T("app.runtime.msg.callLocksWait"), false);
            return false;
        }

        var discarded = _engine.Discard(player, player.Hand[index]);
        if (discarded is null)
        {
            Notify(L.T("app.runtime.msg.tileNotInHand"), false);
            return false;
        }

        _phase = MatchPhase.Idle;
        _message = null;
        RecordEvent(GameEventTypes.Discard, human, discarded.Value, null);
        RecordStep(human, "discard", discarded.Value);
        EmitState();
        AfterDiscard(discarded.Value, human);
        return true;
    }

    private bool TsumoCore()
    {
        int human = HumanIndex;
        if (human < 0)
        {
            return false;
        }

        var player = _engine.Players[human];
        if (player.TotalTiles() != 14 + player.KongCount())
        {
            Notify(L.T("app.runtime.msg.handNot14"), false);
            return false;
        }

        var observation = SelfPlayDriver.BuildObservation(_engine, human);
        var result = AiPlayer.CheckTsumo(observation, _checker);
        if (!result.Success)
        {
            // 报听错和：手牌成和形但赋不足起和线，玩家仍主动宣布和牌 → 判罚。
            if (IsMisfireResult(player, result) && !_engine.IsWinBanned(player))
            {
                // 门槛口径的赋（不含可选役），与判和保持同一口径。
                ApplyMisfire(human, result.ThresholdFu, selfDraw: true);
                if (_engine.MatchOver)
                {
                    _lastOutcome = MakeOutcome("special_flow", Array.Empty<int>(), "call_foul");
                }

                _phase = MatchPhase.HumanDiscard;
                BeginHumanTurn();
                EmitState();
                return true;
            }

            Notify(L.T("app.runtime.msg.handCannotWin"), false);
            return false;
        }

        if (_engine.IsWinBanned(player))
        {
            Notify(L.T("app.runtime.msg.winBanned"), false);
            return false;
        }

        DeclareTsumo(human, result);
        return true;
    }

    /// <summary>错和候选：报听 + 手牌成和形但赋不足起和线（<c>no_yaku</c>）。</summary>
    internal bool IsMisfireResult(Player player, WinResult result)
    {
        if (!player.IsCalled || result.Success || result.Reason != "no_yaku")
        {
            return false;
        }

        int fu = result.ThresholdFu;
        return fu > 0 && fu < _engine.BaseFu;
    }

    /// <summary>
    /// 错和判罚落地：扣点 / 禁和标记 / 解除报听 / 事件与日志。返回 null 表示不构成错和。
    /// 是否终局（出岭）由调用方用 <see cref="MahjongEngine.MatchOver"/> 收口。
    /// </summary>
    private CallPenalty? ApplyMisfire(int playerIndex, int fu, bool selfDraw)
    {
        var penalty = _engine.ApplyCallMisfire(playerIndex, fu);
        if (penalty is null)
        {
            return null;
        }

        _message = penalty.Severe
            ? L.T("app.runtime.msg.misfireSevere", ("fu", fu))
            : L.T("app.runtime.msg.misfireMinor", ("fu", fu), ("z", penalty.Z));
        RecordEvent(
            GameEventTypes.Call,
            playerIndex,
            null,
            string.Format(
                CultureInfo.InvariantCulture,
                "call_foul:fu={0}:z={1}:{2}:{3}",
                fu,
                penalty.Z,
                penalty.Severe ? "severe" : "minor",
                selfDraw ? "tsumo" : "ron"));
        RecordStep(
            playerIndex,
            "call_foul",
            null,
            string.Format(CultureInfo.InvariantCulture, "fu={0}:z={1}", fu, penalty.Z));
        Emit(new MessageEvent(_message, true));
        _engine.CheckDeungnyeong();
        return penalty;
    }

    private bool KanSelfCore(MeldType requested)
    {
        int human = HumanIndex;
        if (human < 0)
        {
            return false;
        }

        var player = _engine.Players[human];
        var ankan = AiPlayer.CanAnkan(player.Hand);
        var kakan = AiPlayer.CanKakan(ViewOf(player));
        bool ankanAllowed = requested == MeldType.Ankan
            && ankan is Tile ankanTile
            && (!player.IsCalled || _engine.CallAllowsAnkan(player, ankanTile, out _));
        bool kakanAllowed = requested == MeldType.Kakan
            && kakan is Tile kakanTile
            && (!player.IsCalled || _engine.CallAllowsKakan(player, kakanTile, out _));

        Tile? tile = ankanAllowed ? ankan : kakanAllowed ? kakan : null;
        if (tile is null)
        {
            Notify(requested == MeldType.Ankan
                ? L.T("app.runtime.msg.noAnkan")
                : L.T("app.runtime.msg.noKakan"), false);
            return false;
        }

        var type = requested == MeldType.Ankan ? MeldType.Ankan : MeldType.Kakan;
        if (!DoKanWithRobCheck(player, tile.Value, type))
        {
            return true; // 被抢杠 / 流局，交给 RunLoop 收口
        }

        _phase = MatchPhase.Idle;
        _message = null;
        var afterKan = SelfPlayDriver.BuildObservation(_engine, human);
        var tsumo = AiPlayer.CheckTsumo(afterKan, _checker);
        if (tsumo.Success)
        {
            DeclareTsumo(human, tsumo);
        }

        return true;
    }

    private bool RonCore()
    {
        if (_pendingRon is not PendingRon pending)
        {
            return false;
        }

        int human = HumanIndex;
        _pendingRon = null;
        _pendingChiList.Clear();
        _phase = MatchPhase.Idle;
        _message = null;

        var ronResult = pending.Result;
        if (ronResult is null)
        {
            // 报听错和：本次和牌不成立（错和家不算和），解除报听并判罚；
            // 同一张牌上其他家的真和牌照常结算（含双和子 / 过庄）。
            ApplyMisfire(human, pending.MisfireFu, selfDraw: false);
            if (_engine.MatchOver)
            {
                _lastOutcome = MakeOutcome("special_flow", Array.Empty<int>(), "call_foul");
                return true;
            }

            EmitState();

            var others = CheckRonForAi(pending.Tile, pending.Discarder);
            if (others.Count > 0)
            {
                DeclareMultiRon(others, pending.Discarder, pending.Tile);
                return true;
            }

            CheckMelds(pending.Tile, pending.Discarder);
            return true;
        }

        var humanPlayer = _engine.Players[human];
        humanPlayer.Hand.Add(pending.Tile);
        humanPlayer.Hand.Sort();

        var winners = new List<RonWinner>
        {
            new(human, EngineSettlement.From(ronResult)),
        };

        foreach (var candidate in CheckRonForAi(pending.Tile, pending.Discarder))
        {
            var player = _engine.Players[candidate.PlayerIndex];
            player.Hand.Add(pending.Tile);
            player.Hand.Sort();
            winners.Add(new RonWinner(candidate.PlayerIndex, EngineSettlement.From(candidate.Result)));
        }

        bool tripleNoDealer = winners.Count >= 3
            && winners.All(w => w.PlayerIndex != _engine.DealerIndex);
        int honba = _engine.Honba;
        int pot = _engine.PotPoints;
        _scoresBeforeWin = _engine.Scores.ToArray();
        _engine.DeclareMultiRon(winners, pending.Discarder);
        _lastOutcome = tripleNoDealer
            ? MakeOutcome("special_flow", Array.Empty<int>(), "triple_ron")
            : MakeOutcome("ron", _engine.LastRonMulti.Select(w => w.PlayerIndex).ToArray(), null);
        CaptureRonDetails(pending.Discarder, honba, pot);
        return true;
    }

    private bool PassRonCore()
    {
        if (_pendingRon is not PendingRon pending)
        {
            return false;
        }

        int human = HumanIndex;
        if (human >= 0)
        {
            RecordEvent(GameEventTypes.Pass, human, null, "ron");
        }

        _pendingRon = null;
        _phase = MatchPhase.Idle;
        _message = null;

        // 荣和试探不再改动玩家手牌（铳张留在牌河），过牌时无事可回滚。
        var candidates = CheckRonForAi(pending.Tile, pending.Discarder);
        if (candidates.Count > 0)
        {
            DeclareMultiRon(candidates, pending.Discarder, pending.Tile);
            return true;
        }

        CheckMelds(pending.Tile, pending.Discarder);
        return true;
    }

    private bool PassMeldCore()
    {
        if (_pendingMeld is not PendingMeld pending)
        {
            return false;
        }

        _pendingMeld = null;
        _pendingChiList.Clear();
        _phase = MatchPhase.Idle;
        _message = null;
        int human = HumanIndex;
        if (human >= 0)
        {
            RecordEvent(GameEventTypes.Pass, human, null, "meld");
        }

        var observation = SelfPlayDriver.BuildObservation(_engine, -1, pending.Discarder, pending.Tile);
        var decision = AiPlayer.DecideMeld(observation, _random.NextDouble(), MeldStyleFor);
        if (!decision.Applied)
        {
            NextTurnInternal();
            return true;
        }

        // 报听后禁吃碰（含明杠）：AI 决策层直接避开。
        // 追役原型：7Neuu 追役状态下的副露约束与 CheckMelds 同口径。
        if (_engine.Players[decision.Target].IsCalled
            || !PersonaAllowsMeld(decision.Target, decision)
            || MeldWorsensHand(decision.Target, decision, pending.Tile))
        {
            NextTurnInternal();
            return true;
        }

        ApplyMeldCore(decision.Target, decision.Type, pending.Tile, pending.Discarder, decision.ChiTrio);
        return true;
    }

    private bool MeldCore(MeldType type, int chiOption)
    {
        if (_pendingMeld is not PendingMeld pending)
        {
            return false;
        }

        int human = HumanIndex;
        var observation = SelfPlayDriver.BuildObservation(_engine, -1, pending.Discarder, pending.Tile);
        var options = AiPlayer.GetMeldOptions(observation);
        bool allowed = type switch
        {
            MeldType.Chi => options.Chi == human,
            MeldType.Pon => options.Pon.Contains(human),
            MeldType.Minkan => options.Kan.Contains(human),
            _ => false,
        };

        _pendingMeld = null;
        if (!allowed)
        {
            _pendingChiList.Clear();
            _phase = MatchPhase.Idle;
            Notify(L.T("app.runtime.msg.meldUnavailable"), false);
            EmitState();
            return false;
        }

        IReadOnlyList<Tile>? trio = null;
        if (type == MeldType.Chi && _pendingChiList.Count > 0)
        {
            int idx = Math.Clamp(chiOption, 0, _pendingChiList.Count - 1);
            trio = _pendingChiList[idx].Trio;
        }

        _pendingChiList.Clear();
        _phase = MatchPhase.Idle;
        _message = null;
        ApplyMeldCore(human, type, pending.Tile, pending.Discarder, trio);
        return true;
    }

    private bool FlowCore(string? reason)
    {
        int human = HumanIndex;
        if (human < 0)
        {
            return false;
        }

        var options = _engine.FlowOptions(_engine.Players[human].Hand);
        if (options.Count == 0)
        {
            Notify(L.T("app.runtime.msg.pushFlowUnavailable"), false);
            return false;
        }

        string picked = reason is not null && options.Contains(reason) ? reason : options[0];
        string code = picked switch
        {
            "九种九牌" => "nine_orphans",
            "十三不靠" => "thirteen_unrelated",
            _ => "special",
        };

        _phase = MatchPhase.Idle;
        _message = null;
        _lastOutcome = MakeOutcome("flow", Array.Empty<int>(), code);
        _engine.DeclarePushFlow(picked, human);
        return true;
    }

    private void AutoPilotStep()
    {
        switch (_phase)
        {
            case MatchPhase.HumanRon:
                RonCore();
                return;

            case MatchPhase.HumanMeld:
                PassMeldCore();
                return;

            default:
                int human = HumanIndex;
                if (human < 0)
                {
                    _phase = MatchPhase.Idle;
                    return;
                }

                if ((AvailableActions() & HumanAction.Tsumo) != 0)
                {
                    TsumoCore();
                    return;
                }

                var player = _engine.Players[human];
                int index = player.LastDraw is Tile drawn ? player.Hand.IndexOf(drawn) : player.Hand.Count - 1;
                if (index < 0)
                {
                    index = player.Hand.Count - 1;
                }

                DiscardCore(index);
                return;
        }
    }

    // ── 结算 / 副露 / 杠 ─────────────────────────────────────────

    private void DeclareTsumo(int playerIndex, WinResult result)
    {
        _phase = MatchPhase.Idle;
        _message = null;
        bool sevenHonors = result.SevenHonors;
        _lastOutcome = MakeOutcome(sevenHonors ? "tiisuin" : "tsumo", new[] { playerIndex }, null);
        var settlement = EngineSettlement.From(result);
        int honba = _engine.Honba;
        int pot = _engine.PotPoints;
        _scoresBeforeWin = _engine.Scores.ToArray();
        _engine.DeclareWin(playerIndex, selfDraw: true, settlement);
        _lastDetails = sevenHonors || settlement.SevenHonors
            ? Array.Empty<SettlementDetail>()
            : new[] { BuildSettlementDetail(playerIndex, selfDraw: true, payerIndex: null, settlement, honba, pot, null) };
    }

    private void DeclareMultiRon(IReadOnlyList<RonCandidate> candidates, int discPlayer, Tile discarded)
    {
        var winners = new List<RonWinner>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var player = _engine.Players[candidate.PlayerIndex];
            // engine.js checkRon：荣和张留在胜者暗手里（自走驱动同样这么加）
            player.Hand.Add(discarded);
            player.Hand.Sort();
            winners.Add(new RonWinner(candidate.PlayerIndex, EngineSettlement.From(candidate.Result)));
        }

        bool tripleNoDealer = candidates.Count >= 3
            && candidates.All(c => c.PlayerIndex != _engine.DealerIndex);
        int honba = _engine.Honba;
        int pot = _engine.PotPoints;
        _scoresBeforeWin = _engine.Scores.ToArray();
        _engine.DeclareMultiRon(winners, discPlayer);
        _lastOutcome = tripleNoDealer
            ? MakeOutcome("special_flow", Array.Empty<int>(), "triple_ron")
            : MakeOutcome("ron", _engine.LastRonMulti.Select(w => w.PlayerIndex).ToArray(), null);
        CaptureRonDetails(discPlayer, honba, pot);
    }

    /// <summary>
    /// 用引擎公开 API 现算一条结算明细。调用时机是引擎已完成结算（赐马已追加进
    /// <see cref="WinSettlement.ActiveYaku"/>），因此这里的数值与引擎实际扣加点数同一口径。
    /// </summary>
    private SettlementDetail BuildSettlementDetail(
        int winnerIndex,
        bool selfDraw,
        int? payerIndex,
        WinSettlement settlement,
        int honba,
        int pot,
        int? engineFinalPoints)
    {
        var player = _engine.Players[winnerIndex];
        var yakuRows = new List<(string Name, int Fu, SettlementYakuFlag Flag)>(settlement.ActiveYaku.Count);
        int maFu = 0;
        int tablelessFu = 0;
        int pointsBonus = 0;
        int? fixedPoints = null;

        foreach (var yaku in settlement.ActiveYaku)
        {
            SettlementYakuFlag flag;
            if (yaku.IsMa)
            {
                flag = SettlementYakuFlag.Ma;
                maFu += yaku.Fu;
                tablelessFu += yaku.Fu;
            }
            else if (yaku.FixedPoints is not null)
            {
                flag = SettlementYakuFlag.FixedPoints;
                fixedPoints ??= yaku.FixedPoints;
            }
            else if (yaku.IsBonus)
            {
                flag = SettlementYakuFlag.Tableless;
                tablelessFu += yaku.Fu;
            }
            else if (OptionalYakuNames.Contains(yaku.Name))
            {
                flag = SettlementYakuFlag.Optional;
            }
            else
            {
                flag = SettlementYakuFlag.Normal;
            }

            pointsBonus += yaku.PointsBonus ?? 0;
            yakuRows.Add((yaku.Name, yaku.Fu, flag));
        }

        int totalFu = settlement.TotalFu + maFu;
        int tableSafeFu = totalFu - tablelessFu;
        int basePoints;
        int tablelessBonus;
        if (fixedPoints is not null)
        {
            // 固定点数役：CalcFinalPoints 直接返回该值，不再叠加表外赋 / 加项。
            basePoints = fixedPoints.Value;
            tablelessBonus = 0;
            pointsBonus = 0;
        }
        else if (settlement.SpecialPoints is not null)
        {
            basePoints = settlement.SpecialPoints.Value;
            tablelessBonus = tablelessFu * 700;
        }
        else
        {
            basePoints = _engine.CalcPoints(tableSafeFu);
            tablelessBonus = tablelessFu * 700;
        }

        int subPoints = _engine.CalcFinalPoints(settlement, totalFu);
        bool dealer = player.IsDealer;
        int honbaBonus = 700 * honba;
        int finalPoints = engineFinalPoints
                          ?? ((dealer ? MahjongEngine.DealerBonus(subPoints) : subPoints) + honbaBonus);
        var (each, remainder) = _engine.SplitPayment(finalPoints);
        string payment = selfDraw
            ? L.T("app.runtime.payment.tsumo", ("points", finalPoints), ("remainder", remainder))
            : L.T("app.runtime.payment.ron", ("points", finalPoints));

        return new SettlementDetail
        {
            WinnerIndex = winnerIndex,
            SelfDraw = selfDraw,
            PayerIndex = selfDraw ? null : payerIndex,
            Yaku = yakuRows,
            TotalFu = totalFu,
            MaFu = maFu,
            TableSafeFu = tableSafeFu,
            BasePoints = basePoints,
            TablelessBonus = tablelessBonus,
            PointsBonus = pointsBonus,
            SubPoints = subPoints,
            DealerMultiplierApplied = dealer,
            HonbaCount = honba,
            HonbaBonus = honbaBonus,
            PotPoints = pot,
            FinalPoints = finalPoints,
            PayEach = selfDraw ? each : 0,
            PayRemainder = selfDraw ? remainder : 0,
            PaymentText = payment,
        };
    }

    /// <summary>多家荣和：以引擎最终生效的胜者列表（<see cref="MahjongEngine.LastRonMulti"/>）为准。</summary>
    private void CaptureRonDetails(int payerIndex, int honba, int pot = 0)
    {
        if (_lastOutcome is null || _lastOutcome.Kind != "ron")
        {
            _lastDetails = Array.Empty<SettlementDetail>();
            return;
        }

        var details = new List<SettlementDetail>(_engine.LastRonMulti.Count);
        foreach (var winner in _engine.LastRonMulti)
        {
            details.Add(BuildSettlementDetail(
                winner.PlayerIndex,
                selfDraw: false,
                payerIndex,
                winner.Result,
                honba,
                details.Count == 0 ? pot : 0,
                winner.FinalPoints));
        }

        _lastDetails = details;
    }

    /// <summary>副露（AI 与人类共用），含明杠岭上补摸。</summary>
    private void ApplyMeldCore(int playerIndex, MeldType type, Tile tile, int discarder, IReadOnlyList<Tile>? chiTrio)
    {
        // 报听：禁吃碰明杠（规则层兜底提示，正常路径上面已经不给窗口）。
        if (!_engine.CallAllowsMeld(_engine.Players[playerIndex], type, out string? callReason))
        {
            Notify(callReason ?? L.T("app.runtime.msg.callBlocksMeld"), false);
            EmitState();
            return;
        }

        // 副露后这张牌的荣和窗口就结束了：清掉遗留的待荣和状态，否则「和牌」按钮会一直亮着。
        _pendingRon = null;

        var player = _engine.Players[playerIndex];
        _engine.ApplyMeld(playerIndex, type, tile, discarder, chiTrio, _engine.PeekRinshanTile());

        if (type == MeldType.Minkan)
        {
            RecordEvent(GameEventTypes.Meld, playerIndex, tile, "minkan:from=" + discarder);
            RecordStep(playerIndex, "kan_minkan", tile);
            if (!_engine.GameOver && _engine.CurrentDrawn is Tile drawn)
            {
                RecordEvent(GameEventTypes.Kan, playerIndex, drawn, "minkan:rinshan=" + (_engine.Rinshan.Count > 0 ? "yes" : "wall"));
                RecordStep(playerIndex, "rinshan_draw", drawn, via: _engine.Rinshan.Count == 0 ? "wall" : "rinshan");
            }
        }
        else
        {
            string wire = type.Wire();
            RecordEvent(GameEventTypes.Meld, playerIndex, tile, wire + ":from=" + discarder);
            RecordStep(playerIndex, wire, tile);
        }

        if (_engine.GameOver && _lastOutcome is null)
        {
            _lastOutcome = MakeOutcome("flow", Array.Empty<int>(), "exhaustive");
        }

        _phase = player.IsHuman ? MatchPhase.HumanDiscard : MatchPhase.Idle;
        if (player.IsHuman)
        {
            BeginHumanTurn();
        }

        EmitState();
    }

    /// <summary>抢杠检查 + 执行杠（含抢杠 / 三家和牌 / 牌山耗尽流局）。</summary>
    private bool DoKanWithRobCheck(Player player, Tile tile, MeldType type)
    {
        var robbers = CheckRobKan(tile, type, player.Index);
        if (robbers.Count > 0)
        {
            var winners = robbers
                .Select(candidate => new RonWinner(candidate.PlayerIndex, EngineSettlement.From(candidate.Result)))
                .ToList();
            int honba = _engine.Honba;
            int pot = _engine.PotPoints;
            _scoresBeforeWin = _engine.Scores.ToArray();
            // 三家抢杠例外：不触发三和子，按普通三家荣和结算。
            _engine.DeclareMultiRon(winners, player.Index);
            _lastOutcome = MakeOutcome(
                "ron", _engine.LastRonMulti.Select(w => w.PlayerIndex).ToArray(), null);
            CaptureRonDetails(player.Index, honba, pot);
            return false;
        }

        if (!_engine.DoKan(player, tile, type, _engine.PeekRinshanTile()))
        {
            _lastOutcome ??= MakeOutcome("flow", Array.Empty<int>(), "exhaustive");
            return false;
        }

        var drawn = _engine.CurrentDrawn ?? tile;
        string action = type == MeldType.Ankan ? "kan_ankan" : "kan_kakan";
        RecordEvent(GameEventTypes.Kan, player.Index, drawn, type.Wire() + ":rinshan=" + (_engine.Rinshan.Count > 0 ? "yes" : "wall"));
        RecordStep(player.Index, action, drawn, via: _engine.Rinshan.Count == 0 ? "wall" : "rinshan");
        EmitState();
        return true;
    }

    /// <summary>
    /// 人类荣和试探（tryRon）：只在临时副本上加铳张判和，铳张留在牌河、不动玩家手牌。
    /// 这样过牌后手牌张数与听牌状态都不会被改坏。
    /// </summary>
    internal WinResult? TryRon(int playerIndex, Tile tile)
    {
        var player = _engine.Players[playerIndex];
        int meldTiles = 0;
        int kongs = 0;
        foreach (var meld in player.Melds)
        {
            meldTiles += meld.Tiles.Count;
            if (meld.Tiles.Count == 4)
            {
                kongs++;
            }
        }

        if (player.Hand.Count != 13 - meldTiles + kongs)
        {
            return null;
        }

        var trialHand = new List<Tile>(player.Hand) { tile };
        trialHand.Sort();

        var result = _checker.CheckWin(
            trialHand,
            selfDraw: false,
            hasCalled: player.Melds.Count > 0 || player.MinkanCount > 0,
            ankanCount: player.AnkanCount,
            minkanCount: player.MinkanCount,
            melds: ToCoreMelds(player.Melds),
            firstTurn: player.FirstTurn,
            winTile: tile,
            context: BuildWinContext(playerIndex, trialHand, selfDraw: false, tile));

        return result.Success ? result : null;
    }

    /// <summary>
    /// 报听荣和错和候选：手牌加铳张（临时副本）成和形、但赋数不足起和线时返回该手赋数；否则返回 0。
    /// 不改对局状态和玩家手牌。
    /// </summary>
    internal int RonMisfireFu(int playerIndex, Tile tile)
    {
        var player = _engine.Players[playerIndex];
        if (!player.IsCalled)
        {
            return 0;
        }

        if (player.Hand.Count != 13 - player.MeldTiles() + player.KongCount())
        {
            return 0;
        }

        var trialHand = new List<Tile>(player.Hand) { tile };
        trialHand.Sort();

        var result = _checker.CheckWin(
            trialHand,
            selfDraw: false,
            hasCalled: player.Melds.Count > 0 || player.MinkanCount > 0,
            ankanCount: player.AnkanCount,
            minkanCount: player.MinkanCount,
            melds: ToCoreMelds(player.Melds),
            firstTurn: player.FirstTurn,
            winTile: tile,
            context: BuildWinContext(playerIndex, trialHand, selfDraw: false, tile));

        if (result.Success || result.Reason != "no_yaku")
        {
            return 0;
        }

        int fu = result.ThresholdFu;
        return fu > 0 && fu < _engine.BaseFu ? fu : 0;
    }

    /// <summary>抢杠（<c>checkRobKan</c>）：加杠可被任意家抢；暗杠只有国士形能抢。</summary>
    private List<RonCandidate> CheckRobKan(Tile tile, MeldType type, int kanPlayer)
    {
        var winners = new List<RonCandidate>();
        for (int pi = 0; pi < MahjongEngine.PlayerCount; pi++)
        {
            if (pi == kanPlayer)
            {
                continue;
            }

            var player = _engine.Players[pi];
            if (type == MeldType.Ankan && !IsKokushiShape(player))
            {
                continue;
            }

            player.Hand.Add(tile);
            player.Hand.Sort();

            var result = _checker.CheckWin(
                player.Hand,
                selfDraw: false,
                hasCalled: player.Melds.Count > 0 || player.MinkanCount > 0,
                ankanCount: player.AnkanCount,
                minkanCount: player.MinkanCount,
                melds: ToCoreMelds(player.Melds),
                firstTurn: player.FirstTurn,
                winTile: tile,
                context: BuildWinContext(pi, player.Hand, selfDraw: false, tile));

            if (result.Success)
            {
                winners.Add(new RonCandidate(pi, result));
            }
            else
            {
                int pos = player.Hand.FindIndex(t => t == tile);
                if (pos >= 0)
                {
                    player.Hand.RemoveAt(pos);
                }
            }
        }

        return winners;
    }

    private List<RonCandidate> CheckRonForAi(Tile discarded, int discPlayer)
    {
        if (_discardOnly)
        {
            return new List<RonCandidate>();
        }

        var observation = SelfPlayDriver.BuildObservation(_engine, -1, discPlayer, discarded);
        var candidates = AiPlayer.CheckRonDetailed(observation, _checker);
        if (candidates.Count == 0)
        {
            return candidates;
        }

        // 禁和标记（错和罚）同样约束 AI。
        var allowed = new List<RonCandidate>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (!_engine.IsWinBanned(_engine.Players[candidate.PlayerIndex]))
            {
                allowed.Add(candidate);
            }
        }

        foreach (var candidate in allowed)
        {
            RecordAiReaction(candidate.PlayerIndex, "ron");
        }

        return allowed;
    }

    private static bool IsKokushiShape(Player player)
    {
        var kinds = new HashSet<Tile>();
        foreach (var tile in player.Hand)
        {
            if (tile.IsHonor)
            {
                kinds.Add(tile);
            }
            else if (tile.Num is 1 or 9)
            {
                kinds.Add(tile);
            }
            else
            {
                return false;
            }
        }

        return kinds.Count >= 12;
    }

    // ── 局末 ─────────────────────────────────────────────────────

    /// <summary>
    /// 单局结算自检：总分守恒；单和牌局的「分数变化」必须能由结算明细解释。
    /// 多人和牌涉及跳庄等特殊支付，先只查总分；流局由引擎账本审计负责。
    /// </summary>
    private void AuditRoundResult(RoundResult result)
    {
        var issues = new List<string>();

        // 出岭（破产）：引擎会把该家分数直接钉到 -7000，属于规则性调整，总分不守恒是预期。
        if (result.Scores.Any(s => s == -7000))
        {
            return;
        }

        var baseline = result.Kind is "tsumo" or "ron" && _scoresBeforeWin is { Length: 4 }
            ? _scoresBeforeWin
            : result.ScoresBefore;
        int sumBefore = baseline?.Sum() ?? 0;
        int sumAfter = result.Scores.Sum();
        // 场供池不在分数里：本局发出的场供会让总分增加，新产生的余数会让总分减少。
        int potAwarded = result.Details?.Sum(d => d.PotPoints) ?? 0;
        int potCreated = result.Details?.Where(d => d.SelfDraw).Sum(d => d.PayRemainder) ?? 0;
        int adjustmentsNet = result.Adjustments?.Sum(t => (t.To >= 0 ? t.Amount : 0) - (t.From >= 0 ? t.Amount : 0)) ?? 0;
        int expectedSum = sumBefore + potAwarded + adjustmentsNet;
        if (expectedSum != sumAfter)
        {
            issues.Add(L.T("app.runtime.audit.scoreMismatch", ("before", sumBefore), ("after", sumAfter), ("pot", potAwarded)));
        }

        bool win = result.Kind is "tsumo" or "ron";
        if (!win && result.ScoresBefore is { Count: 4 } flowBefore)
        {
            var flowExpected = new int[4];
            foreach (var transfer in result.Transfers ?? Array.Empty<Tiisu.Engine.ScoreTransfer>())
            {
                flowExpected[transfer.From] -= transfer.Amount;
                flowExpected[transfer.To] += transfer.Amount;
            }

            foreach (var transfer in result.Adjustments ?? Array.Empty<Tiisu.Engine.ScoreTransfer>())
            {
                flowExpected[transfer.From] -= transfer.Amount;
                flowExpected[transfer.To] += transfer.Amount;
            }

            for (int i = 0; i < 4; i++)
            {
                int actual = result.Scores[i] - flowBefore[i];
                if (actual != flowExpected[i])
                {
                    issues.Add(L.T("app.runtime.audit.playerLedger",
                        ("name", _engine.Players[i].Name),
                        ("actual", actual.ToString("+#;-#;0", CultureInfo.InvariantCulture)),
                        ("expected", flowExpected[i].ToString("+#;-#;0", CultureInfo.InvariantCulture))));
                }
            }
        }

        if (win && result.Details is { Count: 1 } && baseline is { Count: 4 } before)
        {
            var expected = new int[4];
            var detail = result.Details[0];
            if (detail.SelfDraw)
            {
                int each = detail.PayEach;
                for (int i = 0; i < 4; i++)
                {
                    if (i == detail.WinnerIndex)
                    {
                        continue;
                    }

                    expected[i] -= each;
                    expected[detail.WinnerIndex] += each;
                }
            }
            else
            {
                expected[detail.WinnerIndex] += detail.FinalPoints;
                if (detail.PayerIndex is int payer)
                {
                    expected[payer] -= detail.FinalPoints;
                }
            }

            expected[detail.WinnerIndex] += detail.PotPoints;

            // 结算阶段发生的转账（三和子跳庄 3500）不在 pre-win 快照里，要补进明细账。
            foreach (var transfer in result.Adjustments ?? Array.Empty<Tiisu.Engine.ScoreTransfer>())
            {
                if (transfer.Reason is "三和子跳庄")
                {
                    expected[transfer.From] -= transfer.Amount;
                    expected[transfer.To] += transfer.Amount;
                }
            }

            for (int i = 0; i < 4; i++)
            {
                int actual = result.Scores[i] - before[i];
                if (actual != expected[i])
                {
                    issues.Add(L.T("app.runtime.audit.playerDetail",
                        ("name", _engine.Players[i].Name),
                        ("actual", actual.ToString("+#;-#;0", CultureInfo.InvariantCulture)),
                        ("expected", expected[i].ToString("+#;-#;0", CultureInfo.InvariantCulture))));
                }
            }
        }

        if (issues.Count == 0)
        {
            return;
        }

        AuditIssueCount++;
        string line = "seed=" + MatchSeed + " round=" + result.Round + " kind=" + result.Kind
            + " | " + string.Join(" | ", issues)
            + " | before=" + string.Join(",", result.ScoresBefore ?? Array.Empty<int>())
            + " after=" + string.Join(",", result.Scores)
            + " winners=" + string.Join(",", result.Winners);
        if (_auditIssues.Count < 200)
        {
            _auditIssues.Add(line);
        }

        try
        {
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tiisu-error.log"),
                DateTime.Now.ToString("HH:mm:ss.fff") + L.T("app.runtime.audit.logPrefix") + line + Environment.NewLine);
        }
        catch
        {
            // 日志失败忽略
        }
    }

    private void FinishRound()
    {
        if (_phase is MatchPhase.RoundEnded or MatchPhase.MatchOver)
        {
            return;
        }

        var outcome = _lastOutcome ?? MakeOutcome("flow", Array.Empty<int>(), "exhaustive");

        switch (outcome.Kind)
        {
            case "tsumo":
                RecordWinRound("win_tsumo", "tsumo", outcome.Winners);
                _tsumoWins++;
                break;
            case "ron":
                RecordWinRound("win_ron", "ron", outcome.Winners);
                _ronWins += outcome.Winners.Count;
                break;
            case "tiisuin":
                RecordWinRound("tiisuin_win", "tiisuin", outcome.Winners);
                break;
            case "special_flow":
                RecordFlowRound("special_flow", outcome.Reason ?? "special");
                _drawRounds++;
                _specialFlows++;
                break;
            default:
                RecordFlowRound("flow", outcome.Reason ?? "exhaustive");
                _drawRounds++;
                break;
        }

        _rounds++;
        _roundLog?.Flush(_engine, _session);

        var names = _engine.Players.Select(p => p.Name).ToArray();
        bool winOutcome = outcome.Kind is "tsumo" or "ron";
        var details = winOutcome ? _lastDetails : Array.Empty<SettlementDetail>();
        string? drawReason = outcome.Kind is "flow" or "special_flow"
            ? outcome.Reason ?? "exhaustive"
            : null;
          var result = new RoundResult(
              _engine.HandNumber,
              outcome.Kind,
              outcome.Winners,
              outcome.Reason,
              _engine.Scores.ToArray(),
              _engine.Honba,
              _engine.DealerIndex,
              _engine.MatchOver)
          {
              Details = details,
              DrawReason = drawReason,
              ScoresBefore = _scoresAtRoundStart.ToArray(),
              RoundEpoch = _engine.RoundEpoch,
              Penalties = outcome.Kind is "flow" or "special_flow" ? _engine.LastFlowPenalties : null,
              Transfers = outcome.Kind is "flow" or "special_flow" ? _engine.LastFlowTransfers : null,
              PenaltyAudit = outcome.Kind is "flow" or "special_flow" && _engine.LastFlowPenaltyAudit.Count > 0
                  ? _engine.LastFlowPenaltyAudit
                  : null,
              Adjustments = _engine.RoundTransfers.Count > 0 ? _engine.RoundTransfers.ToArray() : null,
              Simplified = _settings.Ruleset == Ruleset.TuidaoHu,
          };

        if (result.PenaltyAudit is { Count: > 0 })
        {
            try
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tiisu-error.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + L.T("app.runtime.audit.flowPenaltyMismatch")
                    + FormatFlowDiagnostic(result, _phase, _engine.HandNumber) + " | " +
                    string.Join(" | ", result.PenaltyAudit) + Environment.NewLine);
            }
            catch
            {
                // 日志失败忽略
            }
        }

        if (result.Transfers is { Count: > 0 }
            && result.ScoresBefore is { Count: 4 }
            && result.Scores.SequenceEqual(result.ScoresBefore))
        {
            try
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tiisu-error.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff")
                    + " flow-ledger-zero-delta" + FormatFlowDiagnostic(result, _phase, _engine.HandNumber)
                    + Environment.NewLine);
            }
            catch
            {
                // 日志失败忽略
            }
        }

        AuditRoundResult(result);
        _roundStats.Add(BuildRoundStat(outcome, details));

        _scoresBeforeWin = null;
        if (!_discardOnly)
        {
            _stats?.RecordRound(result, names);
        }
        RecordEvent(
            GameEventTypes.RoundEnd,
            -1,
            null,
            string.Format(
                CultureInfo.InvariantCulture,
                "{0}:scores={1}:honba={2}:dealer={3}",
                outcome.Kind.ToLowerInvariant(),
                string.Join(",", _engine.Scores),
                _engine.Honba,
                _engine.DealerIndex));

        ClearPendingInteractions();
        Emit(new RoundEndEvent(result));

        if (_engine.MatchOver)
        {
            _phase = MatchPhase.MatchOver;
            RecordMatchStatsOnce();
            _saveStore?.SaveNow(CaptureSave(inProgress: false));
            string reason = outcome.Kind == "tiisuin"
                ? "tiisuin"
                : _engine.Scores.Contains(-7000) ? "bust" : "match-over";
            _message = reason;
            Emit(new MatchOverEvent(reason));
        }
        else
        {
            // AI 默认确认；人类等按键。确认前不预生成下一局任何数据。
            _roundGate.Reset();
            for (int i = 0; i < MahjongEngine.PlayerCount; i++)
            {
                if (!_engine.Players[i].IsHuman)
                {
                    _roundGate.Confirm(i);
                }
            }

            _phase = MatchPhase.RoundEnded;
        }

        EmitState();
    }

    /// <summary>局末诊断行：局号、阶段、结果类型、前后分数和转账摘要，便于从 tiisu-error.log 还原现场。</summary>
    internal static string FormatFlowDiagnostic(RoundResult result, MatchPhase phase, int handNumber) =>
        $" hand={handNumber} phase={phase} kind={result.Kind} reason={result.DrawReason ?? "-"}"
        + $" scoresBefore=[{FormatScores(result.ScoresBefore)}] scores=[{FormatScores(result.Scores)}]"
        + $" transfers=[{FormatTransfers(result.Transfers)}]";

    private static string FormatScores(IReadOnlyList<int>? scores) =>
        scores is null ? "-" : string.Join(",", scores);

    private static string FormatTransfers(IReadOnlyList<ScoreTransfer>? transfers) =>
        transfers is not { Count: > 0 }
            ? "-"
            : string.Join("; ", transfers.Select(t => $"{t.From}->{t.To}:{t.Amount}:{t.Reason}"));

    /// <summary>把本局结束时可见状态压成 A/B 用的 <see cref="RoundStat"/>（只读，不改引擎 / 事件流）。</summary>
    private RoundStat BuildRoundStat(RoundOutcome outcome, IReadOnlyList<SettlementDetail> details)
    {
        int playerCount = MahjongEngine.PlayerCount;
        var discardsBySeat = new int[playerCount];
        var meldsBySeat = new int[playerCount];
        int totalDiscards = 0;
        for (int seat = 0; seat < playerCount; seat++)
        {
            var player = _engine.Players[seat];
            discardsBySeat[seat] = player.Discards.Count;
            totalDiscards += discardsBySeat[seat];
            meldsBySeat[seat] = player.Melds.Count;
        }

        var payers = details
            .Where(d => !d.SelfDraw && d.PayerIndex is >= 0 and <= 3)
            .Select(d => d.PayerIndex!.Value)
            .Distinct()
            .ToArray();

        // 役种覆盖只算真正的役（排除「表外赋 / 赐马」这类加计项）。
        var yakuNames = details
            .SelectMany(d => d.Yaku)
            .Where(y => y.Flag is SettlementYakuFlag.Normal
                or SettlementYakuFlag.Optional
                or SettlementYakuFlag.FixedPoints)
            .Select(y => y.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return new RoundStat(
            _engine.HandNumber,
            outcome.Kind,
            outcome.Winners,
            payers,
            totalDiscards,
            _engine.Wall.Count,
            yakuNames,
            discardsBySeat,
            meldsBySeat,
            _engine.Scores.ToArray());
    }

    private void RecordWinRound(string action, string kind, IReadOnlyList<int> winners)
    {
        for (int pi = 0; pi < MahjongEngine.PlayerCount; pi++)
        {
            bool won = winners.Contains(pi);
            if (won)
            {
                RecordEvent(GameEventTypes.Win, pi, null, kind);
                _tablePressure.ObserveWin(pi);
            }

            string step = kind == "tiisuin"
                ? (won ? "tiisuin_win" : "witness")
                : (won ? action : "observe");
            RecordStep(pi, step);
        }
    }

    private void RecordFlowRound(string action, string reason)
    {
        RecordEvent(GameEventTypes.Flow, -1, null, reason);
        for (int pi = 0; pi < MahjongEngine.PlayerCount; pi++)
        {
            RecordStep(pi, action, null, reason);
        }
    }

    private void RecordMatchStatsOnce()
    {
        if (_matchStatsRecorded)
        {
            return;
        }

        _matchStatsRecorded = true;
        if (!_discardOnly)
        {
            _stats?.RecordMatchEnd(_engine.Scores, _engine.Players.Select(p => p.Name).ToArray());
        }
    }

    // ── 快照 / 动作 / 事件 ───────────────────────────────────────

    private string PhaseWire => _phase switch
    {
        MatchPhase.HumanDiscard => "human_discard",
        MatchPhase.HumanRon => "human_ron",
        MatchPhase.HumanMeld => "human_meld",
        MatchPhase.RoundEnded => "round_end",
        MatchPhase.MatchOver => "match_over",
        _ => "idle",
    };

    /// <summary>当前可用动作（按钮出现条件与优先级：杠 &gt; 和 &gt; 碰 &gt; 吃 &gt; 过）。</summary>
    /// <summary>
    /// 当前人类回合是否具备「自己摸到的第 14 张」：普通摸牌、明杠/暗杠/加杠的岭上补摸，
    /// 或庄家起手 14 张。只有吃/碰后的出牌回合没有摸牌，不能直接和牌。
    /// </summary>
    private bool CanSelfDrawAtStartOfTurn(int human)
    {
        if (human < 0 || human >= MahjongEngine.PlayerCount)
        {
            return false;
        }

        var player = _engine.Players[human];
        return player.LastDraw is not null
            || (player.IsDealer && player.Hand.Count == 14 && !player.SkipDraw);
    }

    /// <summary>人类摸到和牌形但没有按钮时，给出无役/赋数/禁和提示，避免误以为按钮坏了。</summary>
    private void SetHumanWinHint(Player player)
    {
        if (_message is not null || !CanSelfDrawAtStartOfTurn(player.Index)
            || player.TotalTiles() != 14 + player.KongCount())
        {
            return;
        }

        var observation = SelfPlayDriver.BuildObservation(_engine, player.Index);
        WinResult result = AiPlayer.CheckTsumo(observation, _checker);
        if (result.Success)
        {
            if (_engine.IsWinBanned(player))
            {
                _message = L.T("app.runtime.msg.winBanned");
            }

            return;
        }

        if (result.Reason == "no_yaku")
        {
            _message = result.ActiveYaku.Count == 0
                ? L.T("app.runtime.msg.winNoYaku")
                : L.T("app.runtime.msg.winBelowFu",
                    ("fu", result.ThresholdFu),
                    ("base", _engine.BaseFu));
        }
    }

    public HumanAction AvailableActions()
    {
        _projectedWinResult = null;
        _projectedHasAnkan = false;
        _projectedHasKakan = false;
        var actions = HumanAction.None;
        int human = HumanIndex;
        if (human < 0)
        {
            return actions;
        }

        switch (_phase)
        {
            case MatchPhase.HumanDiscard:
            {
                actions |= HumanAction.Discard;
                var player = _engine.Players[human];
                bool banned = _engine.IsWinBanned(player);
                bool canSelfDraw = CanSelfDrawAtStartOfTurn(human);
                if (canSelfDraw && player.TotalTiles() == 14 + player.KongCount())
                {
                    var observation = SelfPlayDriver.BuildObservation(_engine, human);
                    var tsumo = AiPlayer.CheckTsumo(observation, _checker);
                    _projectedWinResult = tsumo;
                    if (tsumo.Success)
                    {
                        if (!banned)
                        {
                            actions |= HumanAction.Tsumo;
                        }
                    }
                    else if (!banned && IsMisfireResult(player, tsumo))
                    {
                        // 报听错和候选：手牌成和形但赋不足起和线，仍允许「宣布和牌」。
                        actions |= HumanAction.Tsumo;
                    }
                }

                // 吃/碰之后手牌里没有新摸牌，必须先打出一张；
                // 明杠/暗杠/加杠都有岭上补摸，庄家起手 14 张也不受此限制。
                if (canSelfDraw)
                {
                    var ankan = AiPlayer.CanAnkan(player.Hand);
                    bool canKan = false;
                    if (ankan is not null)
                    {
                        // 报听：只有听牌形不变的暗杠可点。
                        canKan = !player.IsCalled || _engine.CallAllowsAnkan(player, ankan.Value, out _);
                        _projectedHasAnkan = canKan;
                    }

                    if (!canKan && AiPlayer.CanKakan(ViewOf(player)) is Tile kakan
                        && (!player.IsCalled || _engine.CallAllowsKakan(player, kakan, out _)))
                    {
                        // 报听：只有听牌形不变的加杠可点；大明杠不在这个入口。
                        _projectedHasKakan = true;
                        canKan = true;
                    }

                    if (canKan)
                    {
                        actions |= HumanAction.Kan;
                    }

                    if (_engine.FlowOptions(player.Hand).Count > 0)
                    {
                        actions |= HumanAction.Flow;
                    }
                }

                // 报听可用性统一由引擎判定：13 张=真听牌；14 张=存在「打出后成听牌形」的弃牌。
                if (!player.IsCalled && _engine.CanDeclareCall(player))
                {
                    actions |= HumanAction.DeclareCall;
                }

                break;
            }

            case MatchPhase.HumanRon:
                actions |= HumanAction.Ron | HumanAction.Pass;
                if (!_engine.Players[human].IsCalled && _pendingRon is PendingRon ron && !ron.IsMisfire
                    && ReturnsTenpai(_engine.Players[human], ron.Tile))
                {
                    actions |= HumanAction.DeclareCall;
                }

                break;

            case MatchPhase.HumanMeld:
                if (_pendingMeld is PendingMeld pending)
                {
                    var player = _engine.Players[human];
                    var observation = SelfPlayDriver.BuildObservation(_engine, -1, pending.Discarder, pending.Tile);
                    var options = AiPlayer.GetMeldOptions(observation);

                    // 报听后禁止吃碰（含明杠），只留「过」。
                    if (!player.IsCalled)
                    {
                        if (options.Kan.Contains(human))
                        {
                            actions |= HumanAction.Kan;
                        }

                        if (options.Pon.Contains(human))
                        {
                            actions |= HumanAction.Pon;
                        }

                        if (options.Chi == human)
                        {
                            actions |= HumanAction.Chi;
                        }
                    }

                    actions |= HumanAction.Pass;

                    if (!player.IsCalled && _engine.CanDeclareCall(player))
                    {
                        actions |= HumanAction.DeclareCall;
                    }
                }

                break;
        }

        return actions;
    }

    /// <summary>荣和窗口里「去掉待牌」后是否已是听牌形（报听按钮用）。</summary>
    private bool ReturnsTenpai(Player player, Tile pendingTile)
    {
        var hand = WithoutTile(player.Hand, pendingTile);
        if (hand.Count + player.MeldTiles() != 13 + player.KongCount())
        {
            return false;
        }

        return _engine.WaitMaskFor(
            hand, player.Melds, player.AnkanCount, player.MinkanCount, player.SeatWind, player.FirstTurn) != 0;
    }

    /// <summary>吃牌多选的按钮文案（如「吃 234m」）。</summary>
    public IReadOnlyList<string> ActionLabels()
    {
        if (_phase != MatchPhase.HumanMeld || _pendingChiList.Count == 0)
        {
            return Array.Empty<string>();
        }

        var labels = new List<string>(_pendingChiList.Count);
        foreach (var option in _pendingChiList)
        {
            var trio = option.Trio;
            if (trio.Count == 0)
            {
                continue;
            }

            var nums = string.Concat(trio.Select(t => t.Num.ToString(CultureInfo.InvariantCulture)));
            labels.Add(L.T("app.runtime.chiLabel", ("tiles", nums + TileNotation.SuitChar(trio[0].Suit))));
        }

        return labels;
    }

    private void EmitState()
    {
        using var perfSnapshot = PerfProbe.Measure("snapshot.build");
        _snapshot = SnapshotBuilder.Build(
            _engine,
            PhaseWire,
            AvailableActions(),
            ActionLabels(),
            _message,
            _settings,
            AiLevelWires(),
            _tenpaiCache,
            _lastReactionMs,
            _tablePressure.Values,
            PersonaArchetypes(),
            _projectedHasAnkan,
            _projectedHasKakan,
            _projectedWinResult) with
        {
            Revision = ++_snapshotRevision,
        };

        // 未开局时引擎是空的；此时落盘会在存档 1 造出一个“空存档”。
        if (_engine.HandNumber > 0)
        {
            _saveStore?.Save(CaptureSave(!_engine.MatchOver));
        }

        Emit(new StateChangedEvent(_snapshot));
    }

    private void Emit(UiEvent uiEvent)
    {
        try
        {
            _emit(uiEvent);
        }
        catch
        {
            // UI 侧异常不能拖死引擎线程。
        }
    }

    private void Notify(string text, bool important) => Emit(new MessageEvent(text, important));

    private void RecordEvent(string type, int playerIndex, Tile? tile, string? detail)
    {
        _events.Add(new GameEvent
        {
            Type = type,
            Round = _engine.HandNumber,
            Player = playerIndex,
            Tile = tile is Tile value ? TileNotation.TileToStr(value) : null,
            Detail = detail,
        });
    }

    private void RecordStep(int playerIndex, string action, Tile? tile = null, string? reason = null, string? via = null)
    {
        _roundLog?.Step(_engine, playerIndex, action, tile, reason, via);
    }

    // ── 共通 ─────────────────────────────────────────────────────

    public int HumanIndex
    {
        get
        {
            for (int i = 0; i < MahjongEngine.PlayerCount; i++)
            {
                if (_engine.Players[i].IsHuman)
                {
                    return i;
                }
            }

            return -1;
        }
    }

    private void StartNewRoundInternal()
    {
        _roundGate.Reset();
        ClearPendingInteractions();
        ClearRoundResults();
        _scoresAtRoundStart = _engine.Scores.ToArray();
        _phase = MatchPhase.Idle;
        _message = null;
        _roundLog?.Clear();

        // 压力/公开反应是“这一手”的状态，不跨局累积。
        ClearPerceptionState();

        int dealer = _engine.DealerIndex;
        if (_firstDeal)
        {
            _firstDeal = false;
            DiceDealer = TileSetFactory.RollDice(_random);
            dealer = TileSetFactory.DetermineDealer(DiceDealer);
        }

        var layout = RoundDealFactory.Cut(dealer, _random);
        DiceCut = layout.Dice;
        _engine.SetDiceInfo(DiceDealer, DiceCut, layout.SkipTiles);
        _engine.StartNewRound(layout.Deal);
        EmitState();
    }

    /// <summary>本场首次定庄骰（与 Web 侧 <c>game.diceDealer</c> 同义）。</summary>
    public IReadOnlyList<int>? DiceDealer { get; private set; }

    /// <summary>本局切牌骰。</summary>
    public IReadOnlyList<int>? DiceCut { get; private set; }

    private void ResetCounters()
    {
        _events.Clear();
        _rounds = 0;
        _tsumoWins = 0;
        _ronWins = 0;
        _drawRounds = 0;
        _specialFlows = 0;
        _matchStatsRecorded = false;
        ClearPendingInteractions();
        ClearRoundResults();
        ClearPerceptionState();
        _roundStats.Clear();
        Array.Clear(_aiCallDeclarationsBySeat);
        _aiCallDeclarations = 0;
    }

    private void ApplyOptionalYaku()
    {
        // 走公开入口（内部加锁），不再反射写私有 HashSet（复核遗留 #3）。
        _checker.SetOptionalEnabled(_settings.OptionalYaku);
    }

    private WinContext BuildWinContext(
        int playerIndex,
        IReadOnlyList<Tile> effectiveHand,
        bool selfDraw,
        Tile? winTile)
    {
        int visible = 0;
        if (winTile is Tile target)
        {
            // 和绝张口径：可见张数 = 四家弃牌河 + 四家副露（含杠）里该牌的数量；手牌不计。
            // 荣和时放铳牌已在弃牌河里，它就是和牌张本身，统计时排除这一张。
            int riverCount = 0;
            foreach (var player in _engine.Players)
            {
                riverCount += Count(player.Discards, target);
                foreach (var meld in player.Melds)
                {
                    visible += Count(meld.Tiles, target);
                }
            }

            visible += riverCount;
            if (!selfDraw && riverCount > 0)
            {
                visible--;
            }
        }

        bool anyCalled = false;
        foreach (var player in _engine.Players)
        {
            if (player.Melds.Count > 0 || player.MinkanCount > 0)
            {
                anyCalled = true;
                break;
            }
        }

        var self = _engine.Players[playerIndex];
        bool renhe = !selfDraw && !self.IsDealer && !anyCalled && self.FirstTurn && self.LastDraw is null;

        return new WinContext
        {
            SeaMoon = selfDraw && self.SeaMoon,
            HaiDei = selfDraw && self.HaiDei,
            RiverFish = !selfDraw && _engine.Wall.Count == 0,
            LastTileVisible = visible,
            RinshanFlower = selfDraw && self.RinshanDrawn,
            RinshanGun = !selfDraw && _engine.KanThisTurn,
            Renhe = renhe,
            SeatWind = self.SeatWind.Wire(),
            RoundWind = _engine.RoundWind.Wire(),
        };
    }

    private static int Count(IReadOnlyList<Tile> tiles, Tile target)
    {
        int count = 0;
        for (int i = 0; i < tiles.Count; i++)
        {
            if (tiles[i] == target)
            {
                count++;
            }
        }

        return count;
    }

    private static List<CoreMeld> ToCoreMelds(IEnumerable<EngineMeld> melds) =>
        melds.Select(meld => new CoreMeld(meld.Type.Wire(), meld.Tiles.ToList())).ToList();

    private static AiPlayerView ViewOf(Player player)
    {
        var view = new AiPlayerView
        {
            SeatWind = player.SeatWind,
            IsDealer = player.IsDealer,
            IsHuman = player.IsHuman,
            FirstTurn = player.FirstTurn,
            AnkanCount = player.AnkanCount,
            MinkanCount = player.MinkanCount,
            LastDraw = player.LastDraw,
            SeaMoon = player.SeaMoon,
            HaiDei = player.HaiDei,
            RinshanDrawn = player.RinshanDrawn,
            FirstTurnTenpai = player.FirstTurnTenpai,
            SkipDraw = player.SkipDraw,
        };

        view.Hand.AddRange(player.Hand);
        view.Discards.AddRange(player.Discards);
        foreach (var meld in player.Melds)
        {
            view.Melds.Add(new EngineMeld(meld.Type, meld.Tiles));
        }

        return view;
    }

    private static string Display(Tile tile) => tile.Suit switch
    {
        Suit.Man => L.T("app.runtime.tile.man", ("num", tile.Num)),
        Suit.Pin => L.T("app.runtime.tile.pin", ("num", tile.Num)),
        Suit.Sou => L.T("app.runtime.tile.sou", ("num", tile.Num)),
        _ => tile.Num switch
        {
            1 => L.T("app.runtime.tile.honor.east"),
            2 => L.T("app.runtime.tile.honor.south"),
            3 => L.T("app.runtime.tile.honor.west"),
            4 => L.T("app.runtime.tile.honor.north"),
            5 => L.T("app.runtime.tile.honor.white"),
            6 => L.T("app.runtime.tile.honor.green"),
            7 => L.T("app.runtime.tile.honor.red"),
            _ => tile.Num.ToString(CultureInfo.InvariantCulture),
        },
    };

    /// <summary>报听后的等待牌文案（engine 侧的待牌 id 列表）。</summary>
    private string WaitText(Player player) =>
        L.T("app.runtime.msg.calledWait", ("wait", string.Join(" ", SnapshotBuilder.TenpaiTileIds(_engine, player))));

    private sealed class SharedRandomSource : IRandomSource
    {
        public double NextDouble() => Random.Shared.NextDouble();
    }
}
