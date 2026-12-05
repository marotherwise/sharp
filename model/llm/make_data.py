"""Build the training pairs for Sharp's text-fixing LLM.

    python make_data.py --n 40000

Three kinds of pairs, all from one C4_200M shard (edits CC BY 4.0, text from C4 under ODC-BY):
  - real pairs from C4_200M whose correction looks like clean text,
  - clean sentences with everyday mistakes added (dont, their/there, could of, typos, no final period),
  - clean sentences that must come back unchanged.
Some are joined into short paragraphs, since Sharp sends whole paragraphs.
Writes data/fix.jsonl with {"input", "output"} lines.
"""
import argparse
import difflib
import json
import os
import random
import re

import pyarrow.parquet as pq

SHARD = os.path.join(os.path.dirname(__file__), "..", "data", "default", "partial-train", "0000.parquet")

CLEAN = re.compile(r"^[A-Z][A-Za-z0-9 ,.;:'\"()?!%$&/-]{18,200}[.!?]$")

# Mistakes people really make, as (right, wrong) word pairs. Matched as whole words.
SWAPS = [
    ("their", "there"), ("there", "their"), ("they're", "their"), ("your", "you're"), ("you're", "your"),
    ("than", "then"), ("then", "than"), ("too", "to"), ("to", "too"), ("it's", "its"), ("its", "it's"),
    ("affect", "effect"), ("effect", "affect"), ("lose", "loose"), ("could have", "could of"),
    ("would have", "would of"), ("should have", "should of"), ("a lot", "alot"), ("we're", "were"),
    ("were", "we're"), ("whose", "who's"), ("fewer", "less"), ("an", "a"), ("is", "are"), ("are", "is"),
    ("has", "have"), ("have", "has"), ("was", "were"), ("doesn't", "don't"), ("went", "gone"),
]
APOS = ["don't", "doesn't", "didn't", "can't", "won't", "isn't", "aren't", "wasn't", "I'm", "I've",
        "I'll", "I'd", "it's", "that's", "there's", "what's", "you're", "we're", "they're", "let's"]
COMMON_TYPOS = {"receive": "recieve", "definitely": "definately", "separate": "seperate",
                "necessary": "neccessary", "until": "untill", "tomorrow": "tommorow", "believe": "beleive",
                "beginning": "begining", "occurred": "occured", "really": "realy", "which": "wich",
                "because": "becuase", "probably": "probly", "different": "diffrent", "would": "woud"}


def typo(word, rng):
    if len(word) < 5 or not word.isalpha():
        return word
    i = rng.randrange(1, len(word) - 1)
    kind = rng.random()
    if kind < 0.35:
        return word[:i] + word[i + 1:]                           # drop a letter
    if kind < 0.7:
        return word[:i] + word[i] + word[i:]                     # double a letter
    return word[:i - 1] + word[i] + word[i - 1] + word[i + 1:]   # swap two letters


def add_mistakes(s, rng):
    """1 to 3 everyday mistakes. Returns None if none could be added."""
    out = s
    for _ in range(rng.choice([1, 1, 2, 2, 3])):
        k = rng.random()
        if k < 0.35:
            right, wrong = rng.choice(SWAPS)
            pat = re.compile(r"\b" + re.escape(right) + r"\b")
            if pat.search(out):
                out = pat.sub(wrong, out, count=1)
        elif k < 0.55:
            a = rng.choice(APOS)
            if a in out:
                out = out.replace(a, a.replace("'", ""), 1)
        elif k < 0.7:
            words = out.split(" ")
            j = rng.randrange(len(words))
            w = words[j].lower()
            words[j] = COMMON_TYPOS.get(w, typo(words[j], rng))
            out = " ".join(words)
        elif k < 0.8:
            out = out.rstrip(".!?")                               # no final period
        elif k < 0.9:
            out = out[0].lower() + out[1:]                        # no capital at the start
            out = re.sub(r"\bI\b", "i", out)
        else:
            words = out.split(" ")
            j = rng.randrange(len(words))
            words.insert(j, words[j])                             # a doubled word
            out = " ".join(words)
    return out if out != s else None


def good_pair(src, dst):
    if not CLEAN.match(dst) or src == dst or not (15 <= len(src) <= 220):
        return False
    return difflib.SequenceMatcher(None, src, dst).ratio() >= 0.8


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--n", type=int, default=40_000)
    ap.add_argument("--out", default=os.path.join(os.path.dirname(__file__), "data", "fix.jsonl"))
    a = ap.parse_args()
    rng = random.Random(11)

    shard = pq.ParquetFile(SHARD)
    groups = list(range(shard.num_row_groups))
    rng.shuffle(groups)
    real, clean = [], []
    for g in groups:
        for r in shard.read_row_group(g).to_pylist():
            if good_pair(r["input"], r["output"]):
                real.append((r["input"], r["output"]))
            elif CLEAN.match(r["output"]):
                clean.append(r["output"])
        if len(real) >= a.n and len(clean) >= a.n:
            break

    pairs = []
    for s, t in real[: int(a.n * 0.4)]:
        pairs.append((s, t))
    for t in clean[: int(a.n * 0.45)]:
        s = add_mistakes(t, rng)
        if s:
            pairs.append((s, t))
    for t in clean[int(a.n * 0.45): int(a.n * 0.6)]:
        pairs.append((t, t))
    rng.shuffle(pairs)

    # Join some into paragraphs of 2 or 3 sentences.
    out, i = [], 0
    while i < len(pairs):
        k = rng.choice([1, 1, 1, 2, 3])
        chunk = pairs[i:i + k]
        i += k
        out.append({"input": " ".join(s for s, _ in chunk), "output": " ".join(t for _, t in chunk)})

    os.makedirs(os.path.dirname(a.out), exist_ok=True)
    with open(a.out, "w", encoding="utf-8") as f:
        for r in out:
            f.write(json.dumps(r, ensure_ascii=False) + "\n")
    print(f"{len(out)} examples ({len(real)} real pairs, {len(clean)} clean sentences seen)")


if __name__ == "__main__":
    main()
