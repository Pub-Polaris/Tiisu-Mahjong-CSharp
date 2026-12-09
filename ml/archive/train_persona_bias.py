#!/usr/bin/env python3
"""Fit a tiny per-persona residual bias on top of the frozen v4 policy.

The v4 logits stay fixed; only a 34-vector per persona is learned to imitate
the persona-styled teacher. This is a small-data alternative to retraining the
full 339->128->34 policy.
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


def load_v4(path: Path):
    raw = json.loads(path.read_text(encoding="utf-8"))
    layers = raw["layers"]
    sd = {
        "fc1.weight": torch.tensor(layers[0]["w"], dtype=torch.float32),
        "fc1.bias": torch.tensor(layers[0]["b"], dtype=torch.float32),
        "fc2.weight": torch.tensor(layers[1]["w"], dtype=torch.float32),
        "fc2.bias": torch.tensor(layers[1]["b"], dtype=torch.float32),
        "fc3.weight": torch.tensor(layers[2]["w"], dtype=torch.float32),
        "fc3.bias": torch.tensor(layers[2]["b"], dtype=torch.float32),
    }
    model = nn.Sequential(
        nn.Linear(raw["features"], raw["hidden"]),
        nn.ReLU(),
        nn.Linear(raw["hidden"], raw["hidden"]),
        nn.ReLU(),
        nn.Linear(raw["hidden"], 34),
    )
    # Sequential indices differ from the training script names.
    model[0].weight.data = sd["fc1.weight"]
    model[0].bias.data = sd["fc1.bias"]
    model[2].weight.data = sd["fc2.weight"]
    model[2].bias.data = sd["fc2.bias"]
    model[4].weight.data = sd["fc3.weight"]
    model[4].bias.data = sd["fc3.bias"]
    mean = np.asarray(raw.get("feature_mean") or [0.0] * raw["features"], dtype=np.float32)
    std = np.asarray(raw.get("feature_std") or [1.0] * raw["features"], dtype=np.float32)
    std[std < 1e-6] = 1.0
    return model, mean, std


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--v4", default="ml/policy_weights_v4.json")
    ap.add_argument("--out-dir", required=True)
    ap.add_argument("--epochs", type=int, default=300)
    ap.add_argument("--lr", type=float, default=0.05)
    ap.add_argument("--device", default="xpu")
    args = ap.parse_args()
    if args.device == "auto":
        args.device = "xpu" if torch.xpu.is_available() else "cpu"
    device = torch.device(args.device)
    base, mean, std = load_v4(Path(args.v4))
    base = base.to(device).eval()
    for p in base.parameters():
        p.requires_grad_(False)

    groups = defaultdict(list)
    with Path(args.data).open("r", encoding="utf-8") as fh:
        for line in fh:
            row = json.loads(line)
            feats = row.get("Features") or []
            persona = row.get("Persona") or ""
            if len(feats) == 339 and persona:
                groups[persona].append((np.asarray(feats, np.float32), int(row["Action"])))

    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    summary = {}
    for persona, rows in sorted(groups.items()):
        rng = np.random.default_rng(3)
        order = rng.permutation(len(rows))
        split = max(1, int(len(order) * 0.9))
        train = [rows[i] for i in order[:split]]
        val = [rows[i] for i in order[split:]]

        def batch(chunk):
            x = (np.stack([v[0] for v in chunk]) - mean) / std
            return (torch.from_numpy(x).to(device),
                    torch.tensor([v[1] for v in chunk], dtype=torch.long, device=device))

        bias = torch.zeros(34, requires_grad=True, device=device)
        opt = torch.optim.Adam([bias], lr=args.lr)
        for epoch in range(args.epochs):
            xb, yb = batch(train)
            with torch.no_grad():
                logits = base(xb)
            loss = F.cross_entropy(logits + bias, yb)
            opt.zero_grad(set_to_none=True)
            loss.backward()
            opt.step()

        with torch.no_grad():
            xb, yb = batch(val)
            val_top1 = float(((base(xb) + bias).argmax(-1) == yb).float().mean())
            base_top1 = float((base(xb).argmax(-1) == yb).float().mean())
        payload = {"persona": persona, "samples": len(rows),
                   "base_val_top1": base_top1, "val_top1": val_top1,
                   "bias": bias.detach().cpu().tolist()}
        path = out_dir / f"persona_bias_{persona}.json"
        path.write_text(json.dumps(payload, separators=(",", ":")), encoding="utf-8")
        summary[persona] = {"samples": len(rows), "base_top1": base_top1,
                            "val_top1": val_top1, "path": str(path)}
        print(f"{persona} base={base_top1:.4f} bias={val_top1:.4f} -> {path}", flush=True)

    (out_dir / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    print(json.dumps(summary, indent=2), flush=True)


if __name__ == "__main__":
    main()
