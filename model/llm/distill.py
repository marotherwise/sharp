"""Make training pairs by letting a bigger model (Qwen3.5-9B, Apache-2.0) fix messy text.

    python distill.py --n 16000 --teacher models/Qwen3.5-9B-Q4_K_M.gguf --server cuda/llama-server.exe

Inputs come from one C4_200M shard: its sentences with errors, clean sentences with everyday
mistakes added (make_data.add_mistakes), texting-style text, and some text that is already right.
The teacher's answers become the targets. Answers that look like rewrites or chat are dropped.
Writes data/distill.jsonl with {"input", "output"} lines.
"""
import argparse
import concurrent.futures
import difflib
import json
import os
import random
import re
import subprocess
import time
import urllib.request

import pyarrow.parquet as pq

from make_data import CLEAN, SHARD, add_mistakes

HERE = os.path.dirname(os.path.abspath(__file__))

TEACHER = ("You fix English text. Correct spelling, grammar, punctuation and capitalization, and replace "
           "words that are clearly wrong. Keep the writer's meaning, tone, slang and wording otherwise. "
           "Don't add or remove information. Leave code and links as they are. "
           "If the text is already correct, reply with it unchanged. Reply with the corrected text only.")


def texting(s, rng):
    """How people type in a hurry: no capitals, no apostrophes, no final period."""
    out = s.lower().replace("'", "")
    if rng.random() < 0.8:
        out = out.rstrip(".!?")
    return out


def inputs(n, rng):
    shard = pq.ParquetFile(SHARD)
    groups = list(range(shard.num_row_groups))
    rng.shuffle(groups)
    noisy, clean = [], []
    for g in groups[200:]:   # make_data.py starts at the front; use other rows here
        for r in shard.read_row_group(g).to_pylist():
            s = r["input"]
            if 20 <= len(s) <= 220 and s.isascii() and "http" not in s:
                noisy.append(s)
            if CLEAN.match(r["output"]):
                clean.append(r["output"])
        if len(noisy) >= n and len(clean) >= n:
            break
    rng.shuffle(noisy)
    rng.shuffle(clean)

    texts = noisy[: int(n * 0.35)]
    c = iter(clean)
    for _ in range(int(n * 0.4)):
        s = None
        while not s:
            s = add_mistakes(next(c), rng)
        texts.append(s)
    texts += [texting(next(c), rng) for _ in range(int(n * 0.15))]
    texts += [next(c) for _ in range(int(n * 0.1))]
    rng.shuffle(texts)

    out, i = [], 0
    while i < len(texts):
        k = rng.choice([1, 1, 1, 2, 3])
        out.append(" ".join(texts[i:i + k]))
        i += k
    return out


def ask(url, text):
    body = json.dumps({"messages": [{"role": "system", "content": TEACHER}, {"role": "user", "content": text}],
                       "temperature": 0, "max_tokens": len(text) // 2 + 60,
                       "chat_template_kwargs": {"enable_thinking": False}}).encode()
    req = urllib.request.Request(url + "/v1/chat/completions", body, {"Content-Type": "application/json"})
    r = json.load(urllib.request.urlopen(req, timeout=300))
    c = r["choices"][0]
    return c["message"]["content"].strip() if c.get("finish_reason") == "stop" else None


def keep(src, dst):
    """A correction, not a rewrite or a chatty answer."""
    if not dst or ("\n" in dst and "\n" not in src):
        return False
    if re.match(r"(?i)(here|sure|the corrected|corrected)\b", dst):
        return False
    return difflib.SequenceMatcher(None, src.lower(), dst.lower()).ratio() >= 0.6


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--n", type=int, default=16_000, help="sentences to send (some are joined)")
    ap.add_argument("--teacher", default=os.path.join(HERE, "models", "Qwen3.5-9B-Q4_K_M.gguf"))
    ap.add_argument("--server", default=os.path.join(HERE, "cuda", "llama-server.exe"))
    ap.add_argument("--slots", type=int, default=8)
    ap.add_argument("--out", default=os.path.join(HERE, "data", "distill.jsonl"))
    a = ap.parse_args()

    texts = inputs(a.n, random.Random(23))
    print(f"{len(texts)} texts to fix", flush=True)

    port = 8091
    srv = subprocess.Popen([a.server, "-m", a.teacher, "--port", str(port), "-ngl", "99", "-np", str(a.slots),
                            "-c", str(1024 * a.slots), "--no-webui"],
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    url = f"http://127.0.0.1:{port}"
    try:
        for _ in range(600):
            try:
                if json.load(urllib.request.urlopen(url + "/health")).get("status") == "ok":
                    break
            except Exception:
                pass
            time.sleep(0.5)
        kept, done, t0 = 0, 0, time.time()
        os.makedirs(os.path.dirname(a.out), exist_ok=True)
        with open(a.out, "w", encoding="utf-8") as f, \
                concurrent.futures.ThreadPoolExecutor(a.slots) as pool:
            futures = {pool.submit(ask, url, t): t for t in texts}
            for fut in concurrent.futures.as_completed(futures):
                src, done = futures[fut], done + 1
                try:
                    dst = fut.result()
                except Exception:
                    dst = None
                if keep(src, dst):
                    f.write(json.dumps({"input": src, "output": dst}, ensure_ascii=False) + "\n")
                    kept += 1
                if done % 500 == 0:
                    rate = done / (time.time() - t0)
                    print(f"{done}/{len(texts)} done, {kept} kept, {rate:.1f}/s", flush=True)
        print(f"{kept} pairs kept of {len(texts)}", flush=True)
    finally:
        srv.kill()


if __name__ == "__main__":
    main()
