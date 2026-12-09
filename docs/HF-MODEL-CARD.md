---
license: mit
language:
  - en
tags:
  - mahjong
  - game-ai
  - policy-network
  - self-play
  - tiisu-mahjong
---

# 7Neuu v4 — Tiisu Mahjong discard policy

Small neural discard policy for **Tiisu Mahjong (七子麻将)**, a single-player desktop mahjong variant built around 7-fu minimum hands, call/riichi-like declarations, and 4-player AI matches.

This is a **reference policy**, not a claim of expert-level strength.

## Model summary

| Item | Value |
|---|---|
| Name | 7Neuu v4 |
| Task | Choose one discard from the current 14-tile hand |
| Architecture | 3-layer MLP: `339 → 128 → 128 → 34`, ReLU |
| Parameters | ~64k |
| Input | 339 handcrafted features, z-score normalized |
| Output | 34 tile-class logits; argmax = discard |
| Weight format | FP32 safetensors (JSON compatibility) |
| SafeTensors size | 261,160 bytes |
| SafeTensors SHA-256 | `1C7EA37E3942D2023D124BC4BF13B5FCDA97EE11915810BC77101CEC7878D2F4` |
| File size (JSON) | 1,427,116 bytes |
| SHA-256 (JSON) | `B3650D2819D6BD3FEC75805A83F994EDA9E7A0696F25599D14C5951C2B581680` |
| Validation top-1 | 0.947 |
| Training samples | 2,365,513 |
| Self-play games | 100,000 |
| License | MIT |

## Files

| File | Description |
|---|---|
| `policy_weights_v4.safetensors` | Canonical FP32 tensors + metadata |
| `policy_weights_v4.json` | Human-readable compatibility backup |
| `README.md` | This model card |

The app downloads `policy_weights_v4.safetensors` into:

```text
%APPDATA%\TiisuMahjong\models\policy_weights_v4.safetensors
```

If safetensors is unavailable, the app falls back to the JSON file. Mirror fallback: `hf-mirror.com`.

## Input features (339)

| Range | Meaning |
|---|---|
| 0–33 | Own hand tile counts |
| 34–169 | Four players' discard rivers |
| 170–305 | Four players' meld tiles |
| 306–309 | Meld group counts |
| 310–317 | Scores and score differences |
| 318 | Honba |
| 319–322 | Round wind one-hot |
| 323–326 | Seat wind one-hot |
| 327–338 | Hand-pattern features: sequences, triplets, pairs, flush/outside tendencies, three-colour combinations, honour pairs |

The model does **not** see the wall order or other players' concealed hands. It uses only public table state and the acting player's own hand.

## Training

- Generated entirely with the project's own engine.
- Self-play: 100,000 games, 10% random legal-discard exploration.
- Samples: 2,365,513.
- Rewards: final point difference plus call/shanten/misfire/deal-in/fold/lead-decay terms, normalized with `tanh(raw / 20)`.
- Feature z-score normalization is stored with the weights.
- Label smoothing: 0.02.
- No MCR, Tenhou, or other external hand datasets.
- Training script: `ml/train_policy_selfplay.py`.

## Evaluation

- Validation top-1 agreement with self-play teacher: **0.947**.
- This number measures imitation of the self-play teacher, not human-level strength.
- The project's own A/B tests treat v4 as a neutral reference; role/persona variants are experimental.

## Intended use

- Offline single-player Tiisu Mahjong in the desktop app.
- Research/reference for small self-play discard policies.
- Not for online play, real-money gambling, or hiding information from opponents.

## Limitations

- Trained on a non-standard mahjong variant; do not assume standard riichi strength.
- Only chooses discards. Calls, melds, riichi/call declarations, and win decisions are handled by the game's rule layer.
- Does not model long-horizon opponent psychology or full game search.
- Validation accuracy is not a win-rate guarantee.
- If the weight file is missing, the app falls back to a discard-only AI and does not count the match.

## Usage

C# loader accepts either format:

```csharp
int index = NeuralPolicyAi.ChooseDiscard(context, weightsPath);
```

SafeTensors tensor names:

```text
fc1.weight [128, 339]  fc1.bias [128]
fc2.weight [128, 128]  fc2.bias [128]
fc3.weight [34, 128]   fc3.bias [34]
feature_mean [339]      feature_std [339]
```

JSON compatibility schema:

```json
{
  "version": 4,
  "features": 339,
  "hidden": 128,
  "layers": [
    { "w": [[...]], "b": [...] },
    { "w": [[...]], "b": [...] },
    { "w": [[...]], "b": [...] }
  ],
  "feature_mean": [...],
  "feature_std": [...]
}
```

## Provenance

- Source code: [Tiisu Mahjong C# desktop](https://github.com/Pub-Polaris/Tiisu-Mahjong-CSharp)
- Rules/main repository: [Tiisu-Mahjong-main](https://github.com/Pub-Polaris/Tiisu-Mahjong-main)
- Training pipeline: `docs/SELFPLAY_TRAINING.md`, `docs/ML-PROVENANCE.md`
- Weight training used the project's own engine only; no third-party model weights.

## 中文摘要

7Neuu v4 是七子麻将桌面版的弃牌策略网：339 维公开场况 + 自家手牌特征，输出 34 种牌的 logit。模型只用项目引擎自博弈 10 万局、236 万条样本训练，验证集 top-1 为 0.947。它只负责弃牌，不负责吃碰杠/报听/和牌判断；权重缺失时游戏会进入“AI 只弃牌、本局不计分”模式。该模型是参考权重，不代表棋力承诺。

## License

MIT. See the main repository's `LICENSE` and `THIRD-PARTY-NOTICES.md` for asset and rule-text licenses.

By DSH
