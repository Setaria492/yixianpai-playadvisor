# -*- coding: utf-8 -*-
"""Build assets/cards.json for the formal overlay.

Names and levels come from the YxBattleSim battle_config that ships with the
mod.  Effect text is taken from the local wiki dump (877 cards / per-level
texts); cards without a matching dump entry stay text-less instead of
inventing an effect.
"""
from __future__ import annotations

import argparse
import json
import re
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent


def parse_wiki(path: Path):
    text = path.read_text(encoding="utf-8")
    blocks = re.split(r"^═+$", text, flags=re.M)
    by_key = {}
    by_name = {}
    for block in blocks:
        m = re.search(r"^\s*\d+\.\s*(.+?)\s*（卡牌ID：(\d+)）", block, re.M)
        if not m:
            continue
        name = m.group(1).strip()
        tm = re.search(r"^归属 / 类型：(.*)$", block, re.M)
        typ = tm.group(1).strip() if tm else ""
        by_name.setdefault(name, typ)
        parts = re.split(r"【等级\s*(\d+)\s*·\s*([^】]+)】", block)
        for i in range(1, len(parts), 3):
            level = int(parts[i])
            body = parts[i + 2].strip()
            if body:
                by_key.setdefault((name, level), body)
    return by_key, by_name


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--config", default=str(HERE.parent / "mod" / "data" / "battle_config.json"))
    ap.add_argument("--wiki", default=str(ROOT / "弈仙牌_877张卡牌及各等级效果.txt"))
    ap.add_argument("--out", default=str(HERE / "assets" / "cards.json"))
    args = ap.parse_args()

    config = json.loads(Path(args.config).read_text(encoding="utf-8"))["card"]
    wiki, wiki_type = parse_wiki(Path(args.wiki))
    cards = {}
    missing = []
    for key, row in config.items():
        try:
            cid = int(key)
        except ValueError:
            continue
        if cid < 0:
            continue
        name = str(row.get("n") or "")
        level = int(row.get("r", 0) or 0) + 1
        text = wiki.get((name, level))
        if text is None:
            missing.append(cid)
        entry = {"name": name, "level": level}
        if text is not None:
            entry["text"] = text
        typ = wiki_type.get(name)
        if typ:
            entry["type"] = typ
        cards[str(cid)] = entry

    # A few non-card ids are still used in tool snapshots (e.g. 0 = 普通攻击).
    if "0" not in cards:
        cards["0"] = {"name": "普通攻击", "level": 1, "text": "1攻"}
    out = {
        "version": "0.0.0",
        "source": "battle_config.json + 弈仙牌_877张卡牌及各等级效果.txt",
        "cards": cards,
        "missingText": len(missing),
    }
    dest = Path(args.out)
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_text(json.dumps(out, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    print(f"wrote {dest} cards={len(cards)} missingText={len(missing)} bytes={dest.stat().st_size}")


if __name__ == "__main__":
    main()
