#!/usr/bin/env python3
"""Train per-persona residual discard heads on top of frozen v4 logits.

Input: JSONL from:
  Tiisu.DevTools --export-selfplay ... --persona-neural-style
         --teacher-style-strength 3.0 --teacher-danger-coefficient 4.0

The base v4 logits stay frozen. Each persona gets a small 339->64->34
residual head, so starting point is close to v4 rather than from scratch.
"""
from __future__ import annotations

import argparse
import json
from collections import defaultdict
from pathlib import Path

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F


class ResidualNet(nn.Module):
    def __init__(self, features: int = 339, hidden: int = 64):
        super().__init__()
        self.fc1 = nn.Linear(features, hidden)
        self.fc2 = nn.Linear(hidden, hidden)
        self.fc3 = nn.Linear(hidden, 34)

    def forward(self, x):
        x = F.relu(self.fc1(x))
        x = F.relu(self.fc2(x))
        return self.fc3(x)


def load_v4(path: Path):
    raw = json.loads(path.read_text(encoding="utf-8"))
    layers = raw["layers"]
    mean = np.asarray(raw.get("feature_mean") or [0.0] * raw["features"], dtype=np.float32)
    std = np.asarray(raw.get("feature_std") or [1.0] * raw["features"], dtype=np.float32)
    std[std < 1e-6] = 1.0
    w = {
        "l1": np.asarray(layers[0]["w"], dtype=np.float32),
        "b1": np.asarray(layers[0]["b"], dtype=np.float32),
        "l2": np.asarray(layers[1]["w"], dtype=np.float32),
        "b2": np.asarray(layers[1]["b"], dtype=np.float32),
        "l3": np.asarray(layers[2]["w"], dtype=np.float32),
        "b3": np.asarray(layers[2]["b"], dtype=np.float32),
    }
    return w, mean, std


def base_logits(x: np.ndarray, w, mean, std):
    x = (x - mean) / std
    h = np.maximum(x @ w["l1"].T + w["b1"], 0)
    h = np.maximum(h @ w["l2"].T + w["b2"], 0)
    return h @ w["l3"].T + w["b3"]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--out-dir", required=True)
    ap.add_argument("--v4", default="ml/policy_weights_v4.json")
    ap.add_argument("--epochs", type=int, default=30)
    ap.add_argument("--batch", type=int, default=128)
    ap.add_argument("--hidden", type=int, default=64)
    ap.add_argument("--kl-weight", type=float, default=0.2)
    ap.add_argument("--device", default="xpu")
    args = ap.parse_args()
    if args.device == "auto":
        args.device = "xpu" if torch.xpu.is_available() else "cpu"
    device = torch.device(args.device)

    w, mean, std = load_v4(Path(args.v4))
    groups = defaultdict(list)
    with Path(args.data).open("r", encoding="utf-8") as fh:
        for line in fh:
            row = json.loads(line)
            persona = row.get("Persona") or ""
            feats = row.get("Features") or []
            if not persona or len(feats) != 339:
                continue
            groups[persona].append((np.asarray(feats, dtype=np.float32),
                                    int(row["Action"]), int(row.get("Game", 0))))

    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    summary = {}
    for persona, rows in sorted(groups.items()):
        rng = np.random.default_rng(7)
        games = sorted({r[2] for r in rows})
        rng.shuffle(games)
        split = max(1, int(len(games) * 0.9))
        train_games = set(games[:split])
        train = [r for r in rows if r[2] in train_games]
        val = [r for r in rows if r[2] not in train_games]

        x_all = np.stack([r[0] for r in train])
        mean_x = x_all.mean(0)
        std_x = x_all.std(0)
        std_x[std_x < 1e-6] = 1.0

        model = ResidualNet(339, args.hidden).to(device)
        # 初始化残差接近 0。
        nn.init.zeros_(model.fc3.weight)
        nn.init.zeros_(model.fc3.bias)
        opt = torch.optim.AdamW(model.parameters(), lr=1e-3)
        best = 0.0
        best_state = None
        for epoch in range(args.epochs):
            rng.shuffle(train)
            model.train()
            total = 0.0
            steps = 0
            for begin in range(0, len(train), args.batch):
                chunk = train[begin:begin + args.batch]
                raw = np.stack([r[0] for r in chunk])
                xb = torch.from_numpy((raw - mean_x) / std_x).to(device)
                base = torch.from_numpy(base_logits(raw, w, mean, std)).to(device)
                yb = torch.tensor([r[1] for r in chunk], dtype=torch.long, device=device)
                logits = base + model(xb)
                loss = F.cross_entropy(logits, yb)
                if args.kl_weight > 0:
                    loss = loss + args.kl_weight * F.kl_div(
                        F.log_softmax(logits, dim=-1),
                        F.softmax(base, dim=-1),
                        reduction="batchmean")
                opt.zero_grad(set_to_none=True)
                loss.backward()
                torch.nn.utils.clip_grad_norm_(model.parameters(), 5.0)
                opt.step()
                total += float(loss.item())
                steps += 1
            model.eval()
            with torch.no_grad():
                raw = np.stack([r[0] for r in val])
                xb = torch.from_numpy((raw - mean_x) / std_x).to(device)
                base = torch.from_numpy(base_logits(raw, w, mean, std)).to(device)
                yb = torch.tensor([r[1] for r in val], dtype=torch.long, device=device)
                acc = float(((base + model(xb)).argmax(-1) == yb).float().mean())
                base_acc = float((base.argmax(-1) == yb).float().mean())
            if acc > best:
                best = acc
                best_state = {k: v.detach().clone() for k, v in model.state_dict().items()}
            print(f"{persona} epoch {epoch + 1}/{args.epochs} loss={total/max(1,steps):.4f} "
                  f"base={base_acc:.4f} residual={acc:.4f}", flush=True)

        model.load_state_dict(best_state)
        model.eval()
        weights = {k: v.detach().cpu().numpy() for k, v in model.state_dict().items()}
        payload = {
            "version": 1,
            "persona": persona,
            "features": 339,
            "hidden": args.hidden,
            "layers": [
                {"w": weights["fc1.weight"].tolist(), "b": weights["fc1.bias"].tolist()},
                {"w": weights["fc2.weight"].tolist(), "b": weights["fc2.bias"].tolist()},
                {"w": weights["fc3.weight"].tolist(), "b": weights["fc3.bias"].tolist()},
            ],
            "feature_mean": mean_x.tolist(),
            "feature_std": std_x.tolist(),
        }
        path = out_dir / f"persona_residual_{persona}.json"
        path.write_text(json.dumps(payload, separators=(",", ":")), encoding="utf-8")
        summary[persona] = {"samples": len(rows), "val_top1": best, "path": str(path)}
        print(f"saved {path} val_top1={best:.4f}", flush=True)

    (out_dir / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    print(json.dumps(summary, indent=2), flush=True)


if __name__ == "__main__":
    main()
