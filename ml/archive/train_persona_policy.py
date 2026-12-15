#!/usr/bin/env python3
"""Train one small discard policy per persona from persona-styled selfplay.

Input is the JSONL emitted by:
  Tiisu.DevTools --export-selfplay ... --persona-style
Output uses the same layer schema as ml/policy_weights_v4.json so the C#
NeuralPolicyAi loader can read each file unchanged.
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


class PolicyNet(nn.Module):
    def __init__(self, features: int, hidden: int):
        super().__init__()
        self.fc1 = nn.Linear(features, hidden)
        self.fc2 = nn.Linear(hidden, hidden)
        self.fc3 = nn.Linear(hidden, 34)

    def forward(self, x):
        x = F.relu(self.fc1(x))
        x = F.relu(self.fc2(x))
        return self.fc3(x)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--out-dir", required=True)
    ap.add_argument("--epochs", type=int, default=24)
    ap.add_argument("--batch", type=int, default=64)
    ap.add_argument("--hidden", type=int, default=128)
    ap.add_argument("--device", default="xpu")
    args = ap.parse_args()
    if args.device == "auto":
        args.device = "xpu" if torch.xpu.is_available() else "cpu"
    device = torch.device(args.device)

    groups = defaultdict(list)
    with Path(args.data).open("r", encoding="utf-8") as fh:
        for line in fh:
            row = json.loads(line)
            persona = row.get("Persona") or ""
            feats = row.get("Features") or []
            if not persona or len(feats) != 339:
                continue
            groups[persona].append((np.asarray(feats, dtype=np.float32), int(row["Action"])))

    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    summary = {}
    for persona, rows in sorted(groups.items()):
        rng = np.random.default_rng(1)
        order = rng.permutation(len(rows))
        split = max(1, int(len(order) * 0.9))
        train = [rows[i] for i in order[:split]]
        val = [rows[i] for i in order[split:]]
        x = np.stack([v[0] for v in train])
        mean = x.mean(0)
        std = x.std(0)
        std[std < 1e-6] = 1.0

        model = PolicyNet(339, args.hidden).to(device)
        opt = torch.optim.AdamW(model.parameters(), lr=2e-3)
        best = 0.0
        best_state = None
        for epoch in range(args.epochs):
            rng.shuffle(order)
            model.train()
            total = 0.0
            steps = 0
            for begin in range(0, len(train), args.batch):
                chunk = train[begin:begin + args.batch]
                xb = torch.from_numpy((np.stack([v[0] for v in chunk]) - mean) / std).to(device)
                yb = torch.tensor([v[1] for v in chunk], dtype=torch.long, device=device)
                logits = model(xb)
                loss = F.cross_entropy(logits, yb)
                opt.zero_grad(set_to_none=True)
                loss.backward()
                torch.nn.utils.clip_grad_norm_(model.parameters(), 5.0)
                opt.step()
                total += float(loss.item())
                steps += 1
            model.eval()
            with torch.no_grad():
                xb = torch.from_numpy((np.stack([v[0] for v in val]) - mean) / std).to(device)
                yb = torch.tensor([v[1] for v in val], dtype=torch.long, device=device)
                acc = float((model(xb).argmax(-1) == yb).float().mean())
            if acc > best:
                best = acc
                best_state = {k: v.detach().clone() for k, v in model.state_dict().items()}
            print(f"{persona} epoch {epoch + 1}/{args.epochs} loss={total/max(1,steps):.4f} val_top1={acc:.4f}", flush=True)

        model.load_state_dict(best_state)
        model.eval()
        weights = {}
        for name, param in model.state_dict().items():
            weights[name] = param.detach().cpu().numpy()
        payload = {
            "version": 5,
            "persona": persona,
            "features": 339,
            "hidden": args.hidden,
            "layers": [
                {"w": weights["fc1.weight"].tolist(), "b": weights["fc1.bias"].tolist()},
                {"w": weights["fc2.weight"].tolist(), "b": weights["fc2.bias"].tolist()},
                {"w": weights["fc3.weight"].tolist(), "b": weights["fc3.bias"].tolist()},
            ],
            "feature_mean": mean.tolist(),
            "feature_std": std.tolist(),
        }
        path = out_dir / f"persona_policy_{persona}.json"
        path.write_text(json.dumps(payload, separators=(",", ":")), encoding="utf-8")
        summary[persona] = {"samples": len(rows), "val_top1": best, "path": str(path)}
        print(f"saved {path} val_top1={best:.4f}", flush=True)

    (out_dir / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    print(json.dumps(summary, indent=2), flush=True)


if __name__ == "__main__":
    main()
