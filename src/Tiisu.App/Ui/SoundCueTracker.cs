using System;
using Tiisu.App.Assets;
using Tiisu.App.Runtime;
using Tiisu.App.Table;

namespace Tiisu.App.Ui;

/// <summary>按快照差异播报牌桌音效与语音；保持声画节奏而不改引擎流程。</summary>
internal sealed class SoundCueTracker
{
    private int _lastHandCount = -1;
    private int _lastDiscardTotal = -1;
    private int _lastMeldTotal = -1;
    private string _lastPhase = string.Empty;
    private int _lastTenpaiCount;
    private string _lastRoundLabel = string.Empty;

    public void Play(TableViewModel vm, ISoundEffects? sound, RoundResult? settlement)
    {
        if (vm.Seats.Count == 0)
        {
            return;
        }

        int hand = vm.Seats[0].Hand.Count;
        int discards = 0;
        int melds = 0;
        foreach (var seat in vm.Seats)
        {
            discards += seat.Discards.Count;
            melds += seat.Melds.Count;
        }

        if (_lastHandCount >= 0 && hand > _lastHandCount)
        {
            sound?.Play(SoundEffects.Cue.Draw);
        }

        if (_lastDiscardTotal >= 0 && discards > _lastDiscardTotal)
        {
            sound?.Play(SoundEffects.Cue.Discard);
        }

        if (_lastMeldTotal >= 0 && melds > _lastMeldTotal)
        {
            sound?.Play(SoundEffects.Cue.Call);
            sound?.PlayVoice(NewestMeldVoice(vm));
        }

        if (_lastPhase != vm.Phase && vm.Phase is "round_end" or "match_over")
        {
            bool won = settlement is { Details.Count: > 0 };
            sound?.Play(won ? SoundEffects.Cue.Win : SoundEffects.Cue.Flow);
            if (settlement is { Details.Count: > 0 } settled)
            {
                sound?.PlayVoice(settled.Details[0].SelfDraw ? "zimo" : "ronghe");
            }
            else
            {
                sound?.PlayVoice("liuju");
            }
        }

        if (_lastRoundLabel.Length > 0 && !string.Equals(_lastRoundLabel, vm.RoundLabel, StringComparison.Ordinal)
            && vm.Phase is "human_discard" or "human_meld" or "human_ron")
        {
            sound?.Play(SoundEffects.Cue.Deal);
        }

        _lastRoundLabel = vm.RoundLabel;

        if (_lastTenpaiCount == 0 && vm.TenpaiTiles.Count > 0)
        {
            sound?.PlayVoice("tingpai");
        }

        _lastTenpaiCount = vm.TenpaiTiles.Count;
        _lastHandCount = hand;
        _lastDiscardTotal = discards;
        _lastMeldTotal = melds;
        _lastPhase = vm.Phase;
    }

    private static string NewestMeldVoice(TableViewModel vm)
    {
        foreach (var seat in vm.Seats)
        {
            if (seat.Melds.Count == 0)
            {
                continue;
            }

            return TableScreen.VoiceForMeld(seat.Melds[^1].Type);
        }

        return "peng";
    }
}
