#!/usr/bin/env python3
"""Small persona-conditioned public-event encoder prototype.

Input: `--export-runtime-events` JSONL (Players + Events).
Task: next public event type and next discard tile, with each actor's persona
embedding available. Prototype only; not connected to the policy runtime.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

TYPES = ["<pad>", "<bos>", "draw", "discard", "meld", "kan", "call", "win", "flow", "round_end", "pass", "reaction"]
PERSONAS = ["unknown", "yan", "sun", "xian", "deng", "shuang", "ye", "yue", "ling"]


def tile_index(tile: str | None) -> int:
    if not tile or len(tile) < 2:
        return 1
    suit, num = tile[0], tile[1:]
    base = {"m": 0, "p": 9, "s": 18, "z": 27}.get(suit, -1)
    if base < 0:
        return 1
    try:
        n = int(num)
    except ValueError:
        return 1
    return 2 + max(0, min(33, 27 + n - 1 if suit == "z" else base + (0 if n == 0 else n - 1)))


def load_rows(path: Path):
    return [json.loads(line) for line in path.open("r", encoding="utf-8") if line.strip()]


class PersonaEncoder(nn.Module):
    def __init__(self, hidden: int):
        super().__init__()
        self.type_emb = nn.Embedding(len(TYPES), 24)
        self.player_emb = nn.Embedding(6, 8)
        self.tile_emb = nn.Embedding(36, 24)
        self.persona_emb = nn.Embedding(len(PERSONAS), 16)
        self.gru = nn.GRU(24 + 8 + 24 + 16, hidden, batch_first=True, num_layers=2)
        self.type_out = nn.Linear(hidden, len(TYPES))
        self.discard_out = nn.Linear(hidden, 36)

    def forward(self, tokens, persona_ids):
        h, _ = self.gru(torch.cat([
            self.type_emb(tokens[:, :, 0]),
            self.player_emb(tokens[:, :, 1]),
            self.tile_emb(tokens[:, :, 2]),
            self.persona_emb(persona_ids),
        ], dim=-1))
        return self.type_out(h), self.discard_out(h)


def persona_id(name: str) -> int:
    # Runtime players are localized names; use a stable hash bucket for unknowns.
    ch = name.strip()[:1]
    return {"砚": 1, "隼": 2, "弦": 3, "灯": 4, "霜": 5, "野": 6, "月": 7, "铃": 8}.get(ch, 0)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--epochs", type=int, default=6)
    ap.add_argument("--batch", type=int, default=64)
    ap.add_argument("--hidden", type=int, default=128)
    ap.add_argument("--max-len", type=int, default=300)
    ap.add_argument("--device", default="xpu")
    args = ap.parse_args()

    if args.device == "auto":
        args.device = "xpu" if torch.xpu.is_available() else "cpu"
    device = torch.device(args.device)
    torch.manual_seed(1)

    seqs = []
    personas = []
    for row in load_rows(Path(args.data)):
        names = row.get("Players") or ["?", "?", "?", "?"]
        ids = [persona_id(str(n)) for n in names]
        seq = [(1, 0, 1)]
        for ev in row.get("Events") or []:
            typ = TYPES.index(ev.get("Type")) if ev.get("Type") in TYPES else 0
            player = int(ev.get("Player", -1))
            pidx = player + 2 if 0 <= player <= 3 else 0
            seq.append((typ, pidx, tile_index(ev.get("Tile"))))
        if len(seq) >= 8:
            seqs.append(seq[:args.max_len])
            personas.append(ids)
    print(f"games={len(seqs)} events={sum(len(s) for s in seqs):,}", flush=True)

    def make_batch(indices):
        max_len = min(args.max_len - 1, max(len(seqs[i]) - 1 for i in indices))
        x = np.zeros((len(indices), max_len, 3), dtype=np.int64)
        pid = np.zeros((len(indices), max_len), dtype=np.int64)
        yt = np.zeros((len(indices), max_len), dtype=np.int64)
        yn = np.full((len(indices), max_len), -100, dtype=np.int64)
        discard_type = TYPES.index("discard")
        for bi, idx in enumerate(indices):
            s = seqs[idx]
            n = min(max_len, len(s) - 1)
            pids = personas[idx]
            next_discard = -100
            for j in range(n - 1, -1, -1):
                if s[j][0] == discard_type:
                    yn[bi, j] = next_discard
                    next_discard = s[j][2]
            for j in range(n):
                x[bi, j] = s[j]
                player = max(0, min(3, s[j][1] - 2))
                pid[bi, j] = pids[player] if 0 <= s[j][1] - 2 <= 3 else 0
                yt[bi, j] = s[j + 1][0]
        return (torch.from_numpy(x).to(device), torch.from_numpy(pid).to(device),
                torch.from_numpy(yt).to(device), torch.from_numpy(yn).to(device))

    rng = np.random.default_rng(1)
    order = rng.permutation(len(seqs))
    split = max(1, int(len(order) * 0.9))
    train_idx = order[:split]
    val_idx = order[split:]
    model = PersonaEncoder(args.hidden).to(device)
    opt = torch.optim.AdamW(model.parameters(), lr=2e-3)
    for epoch in range(args.epochs):
        rng.shuffle(train_idx)
        model.train()
        total = 0.0
        steps = 0
        for begin in range(0, len(train_idx), args.batch):
            x, pid, yt, yn = make_batch(train_idx[begin:begin + args.batch])
            type_logits, discard_logits = model(x, pid)
            loss = 0.7 * F.cross_entropy(type_logits.reshape(-1, len(TYPES)), yt.reshape(-1))
            mask = yn >= 0
            if mask.any():
                loss = loss + 0.3 * F.cross_entropy(discard_logits[mask], yn[mask])
            opt.zero_grad(set_to_none=True)
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 5.0)
            opt.step()
            total += float(loss.item())
            steps += 1

        model.eval()
        type_ok = tile_ok = tile_n = total_n = 0
        with torch.no_grad():
            for begin in range(0, len(val_idx), args.batch):
                x, pid, yt, yn = make_batch(val_idx[begin:begin + args.batch])
                type_logits, discard_logits = model(x, pid)
                type_ok += int((type_logits.argmax(-1) == yt).sum())
                total_n += yt.numel()
                mask = yn >= 0
                if mask.any():
                    tile_ok += int((discard_logits[mask].argmax(-1) == yn[mask]).sum())
                    tile_n += int(mask.sum())
        print(f"epoch {epoch+1}/{args.epochs} loss={total/max(1,steps):.4f} "
              f"type_top1={type_ok/max(1,total_n):.4f} "
              f"next_discard_top1={tile_ok/max(1,tile_n):.4f}", flush=True)

    Path(args.out).parent.mkdir(parents=True, exist_ok=True)
    Path(args.out).write_text(json.dumps({
        "games": len(seqs),
        "events": sum(len(s) for s in seqs),
        "task": "persona-conditioned next event / next discard",
        "note": "prototype only; policy runtime not connected",
    }, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"saved {args.out}", flush=True)


if __name__ == "__main__":
    main()
