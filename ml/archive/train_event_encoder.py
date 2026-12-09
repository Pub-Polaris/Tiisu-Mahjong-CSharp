#!/usr/bin/env python3
"""Minimal public-event sequence encoder prototype.

Input: JSONL rows from `--export-events`.
Task: given a prefix, predict the next event type and the acting player.

This is a sequence-modelling sanity check, not a policy model.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F


TYPES = ["<pad>", "<bos>", "draw", "discard", "meld", "kan", "call", "win", "flow", "round_end"]


def tile_index(tile: str | None) -> int:
    if not tile or len(tile) < 2:
        return 1
    # Event tile ids are suit-first: "m3", "p9", "s2", "z1".
    suit, num = tile[0], tile[1:]
    base = {"m": 0, "p": 9, "s": 18, "z": 27}.get(suit, -1)
    if base < 0:
        return 1
    try:
        n = int(num)
    except ValueError:
        return 1
    if suit == "z":
        idx = 27 + (n - 1)
    else:
        idx = base + (0 if n == 0 else n - 1)
    return 2 + max(0, min(33, idx))


def load_rows(path: Path):
    rows = []
    with path.open("r", encoding="utf-8") as f:
        for line in f:
            if line.strip():
                rows.append(json.loads(line))
    return rows


class EventEncoder(nn.Module):
    def __init__(self, hidden: int):
        super().__init__()
        self.type_emb = nn.Embedding(len(TYPES), 32)
        self.player_emb = nn.Embedding(6, 8)
        self.tile_emb = nn.Embedding(36, 32)
        self.gru = nn.GRU(32 + 8 + 32, hidden, batch_first=True, num_layers=2)
        self.type_out = nn.Linear(hidden, len(TYPES))
        self.player_out = nn.Linear(hidden, 6)
        self.next_discard_out = nn.Linear(hidden, 36)

    def forward(self, tokens):
        h, _ = self.gru(torch.cat([
            self.type_emb(tokens[:, :, 0]),
            self.player_emb(tokens[:, :, 1]),
            self.tile_emb(tokens[:, :, 2]),
        ], dim=-1))
        return self.type_out(h), self.player_out(h), self.next_discard_out(h)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--epochs", type=int, default=6)
    ap.add_argument("--batch", type=int, default=64)
    ap.add_argument("--hidden", type=int, default=128)
    ap.add_argument("--max-len", type=int, default=400)
    ap.add_argument("--device", default="xpu", choices=["auto", "xpu", "cpu"])
    args = ap.parse_args()

    if args.device == "auto":
        args.device = "xpu" if torch.xpu.is_available() else "cpu"
    if args.device == "xpu" and not torch.xpu.is_available():
        raise SystemExit("xpu unavailable")
    device = torch.device(args.device)
    torch.manual_seed(1)

    seqs = []
    for row in load_rows(Path(args.data)):
        seq = [(1, 0, 1)]  # BOS
        for ev in row.get("Events") or []:
            typ = TYPES.index(ev.get("Type")) if ev.get("Type") in TYPES else 0
            player = int(ev.get("Player", -1))
            player = player + 2 if 0 <= player <= 3 else 0
            seq.append((typ, player, tile_index(ev.get("Tile"))))
        if len(seq) >= 8:
            seqs.append(seq[:args.max_len])
    print(f"games={len(seqs)} events={sum(len(s) for s in seqs):,}", flush=True)

    def make_batch(indices):
        max_len = min(args.max_len - 1, max(len(seqs[i]) - 1 for i in indices))
        x = np.zeros((len(indices), max_len, 3), dtype=np.int64)
        yt = np.zeros((len(indices), max_len), dtype=np.int64)
        yp = np.zeros((len(indices), max_len), dtype=np.int64)
        yn = np.full((len(indices), max_len), -100, dtype=np.int64)
        discard_type = TYPES.index("discard")
        for bi, idx in enumerate(indices):
            s = seqs[idx]
            n = min(max_len, len(s) - 1)
            for j in range(n):
                x[bi, j] = s[j]
                yt[bi, j] = s[j + 1][0]
                yp[bi, j] = s[j + 1][1]

            next_discard = -100
            for j in range(n - 1, -1, -1):
                if s[j][0] == discard_type:
                    yn[bi, j] = next_discard
                    next_discard = s[j][2]
        return (torch.from_numpy(x).to(device),
                torch.from_numpy(yt).to(device),
                torch.from_numpy(yp).to(device),
                torch.from_numpy(yn).to(device))

    rng = np.random.default_rng(1)
    order = rng.permutation(len(seqs))
    split = max(1, int(len(order) * 0.9))
    train_idx = order[:split]
    val_idx = order[split:]
    model = EventEncoder(args.hidden).to(device)
    opt = torch.optim.AdamW(model.parameters(), lr=2e-3)
    for epoch in range(args.epochs):
        rng.shuffle(train_idx)
        model.train()
        total = 0.0
        steps = 0
        for begin in range(0, len(train_idx), args.batch):
            x, yt, yp, yn = make_batch(train_idx[begin:begin + args.batch])
            type_logits, player_logits, tile_logits = model(x)
            loss = (0.7 * F.cross_entropy(type_logits.reshape(-1, len(TYPES)), yt.reshape(-1))
                    + 0.3 * F.cross_entropy(player_logits.reshape(-1, 6), yp.reshape(-1)))
            mask = yn >= 0
            if mask.any():
                loss = loss + 0.5 * F.cross_entropy(tile_logits[mask], yn[mask])
            opt.zero_grad(set_to_none=True)
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 5.0)
            opt.step()
            total += float(loss.item())
            steps += 1

        model.eval()
        type_ok = player_ok = tile_ok = tile_top3 = total_n = tile_n = 0
        with torch.no_grad():
            for begin in range(0, len(val_idx), args.batch):
                x, yt, yp, yn = make_batch(val_idx[begin:begin + args.batch])
                type_logits, player_logits, tile_logits = model(x)
                type_ok += int((type_logits.argmax(-1) == yt).sum())
                player_ok += int((player_logits.argmax(-1) == yp).sum())
                total_n += yt.numel()
                mask = yn >= 0
                if mask.any():
                    logits = tile_logits[mask]
                    target = yn[mask]
                    tile_ok += int((logits.argmax(-1) == target).sum())
                    top3 = logits.topk(3, dim=-1).indices
                    tile_top3 += int((top3 == target[:, None]).any(dim=-1).sum())
                    tile_n += int(mask.sum())
        print(f"epoch {epoch+1}/{args.epochs} loss={total/max(1,steps):.4f} "
              f"type_top1={type_ok/max(1,total_n):.4f} "
              f"player_top1={player_ok/max(1,total_n):.4f} "
              f"next_discard_top1={tile_ok/max(1,tile_n):.4f} "
              f"next_discard_top3={tile_top3/max(1,tile_n):.4f}", flush=True)

    Path(args.out).parent.mkdir(parents=True, exist_ok=True)
    Path(args.out).write_text(json.dumps({
        "games": len(seqs),
        "events": sum(len(s) for s in seqs),
        "task": "next event type + next acting player",
        "note": "prototype only; no policy integration",
    }, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"saved {args.out}", flush=True)


if __name__ == "__main__":
    main()
