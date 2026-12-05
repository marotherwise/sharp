"""Fine-tune Sharp's grammar model.

Starts from Unbabel/gec-t5_small (Apache-2.0) and trains it further on C4_200M,
Google's synthetic grammar-error corpus (edits CC BY 4.0, text from C4 under ODC-BY),
so the result can be shared.

    python train.py --pairs 300000 --epochs 1

The model is saved to out/model. Run export.py next.
"""
import argparse
import difflib
import os
import random
import shutil
import sys

# The threaded weight loader in transformers 5.x crashes on Windows; load one tensor at a time.
os.environ.setdefault("HF_DEACTIVATE_ASYNC_LOAD", "1")

import pyarrow.parquet as pq
import torch
from datasets import Dataset
from huggingface_hub import hf_hub_download, snapshot_download
from safetensors.torch import save_file
from transformers import (AutoTokenizer, DataCollatorForSeq2Seq, Seq2SeqTrainer,
                          Seq2SeqTrainingArguments, T5ForConditionalGeneration)

BASE = "Unbabel/gec-t5_small"
DATA = "liweili/c4_200m"          # columns: input (with errors), output (fixed)
SHARD = "default/partial-train/0000.parquet"   # 1.8M pairs, enough for a few runs
PREFIX = "gec: "                  # the app sends every sentence with this prefix
MAX_LEN = 128


def base_model(path="out/base"):
    """The base model only ships pytorch_model.bin. Convert it to safetensors once,
    so transformers doesn't try (and crash) converting it in a background thread."""
    if os.path.exists(os.path.join(path, "model.safetensors")):
        return path
    src = snapshot_download(BASE)
    os.makedirs(path, exist_ok=True)
    for f in os.listdir(src):
        if f != "pytorch_model.bin" and not f.startswith("."):
            shutil.copy(os.path.join(src, f), path)
    weights = torch.load(os.path.join(src, "pytorch_model.bin"), map_location="cpu", weights_only=True)
    # The embeddings are shared between encoder and decoder; safetensors wants separate copies.
    save_file({k: v.contiguous().clone() for k, v in weights.items()},
              os.path.join(path, "model.safetensors"), metadata={"format": "pt"})
    return path


def is_fix(src, dst):
    """A short sentence whose correction stays close to it."""
    if not (15 <= len(src) <= 200) or src == dst:
        return False
    return difflib.SequenceMatcher(None, src, dst).ratio() >= 0.85


def load_pairs(want):
    """Random pairs from one parquet shard of C4_200M. Keep pairs that are fixes, not
    rewrites, and add some already-correct sentences that must come back unchanged,
    so the model learns to leave good text alone."""
    path = hf_hub_download(DATA, SHARD, repo_type="dataset", revision="refs/convert/parquet", local_dir="data")
    shard = pq.ParquetFile(path)
    groups = list(range(shard.num_row_groups))
    random.Random(7).shuffle(groups)
    rng, rows = random.Random(7), []
    for g in groups:
        for r in shard.read_row_group(g).to_pylist():
            if is_fix(r["input"], r["output"]):
                rows.append(r)
                if rng.random() < 0.2:
                    rows.append({"input": r["output"], "output": r["output"]})
        if len(rows) >= want:
            break
    rng.shuffle(rows)
    return rows[:want]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--pairs", type=int, default=300_000, help="training pairs to take from C4_200M")
    ap.add_argument("--epochs", type=float, default=1.0)
    ap.add_argument("--batch", type=int, default=32)
    ap.add_argument("--lr", type=float, default=3e-4)
    ap.add_argument("--out", default="out/model")
    a = ap.parse_args()

    base = base_model()
    tok = AutoTokenizer.from_pretrained(base)
    model = T5ForConditionalGeneration.from_pretrained(base)

    rows = load_pairs(a.pairs + 2_000)
    held, rows = rows[:2_000], rows[2_000:]
    print(f"{len(rows)} training pairs, {len(held)} held out")

    def encode(batch):
        enc = tok([PREFIX + s for s in batch["input"]], max_length=MAX_LEN, truncation=True)
        enc["labels"] = tok(text_target=batch["output"], max_length=MAX_LEN, truncation=True)["input_ids"]
        return enc

    train = Dataset.from_list(rows).map(encode, batched=True, remove_columns=["input", "output"])
    test = Dataset.from_list(held).map(encode, batched=True, remove_columns=["input", "output"])

    args = Seq2SeqTrainingArguments(
        output_dir="out/checkpoints",
        per_device_train_batch_size=a.batch,
        per_device_eval_batch_size=a.batch,
        learning_rate=a.lr,
        num_train_epochs=a.epochs,
        warmup_steps=0.03,             # a float is a share of all steps
        weight_decay=0.01,
        bf16=torch.cuda.is_available() and torch.cuda.is_bf16_supported(),
        eval_strategy="steps",
        eval_steps=2_000,
        save_steps=2_000,
        save_total_limit=2,
        logging_steps=200,
        predict_with_generate=False,
        dataloader_num_workers=0,
        report_to=[],
    )
    trainer = Seq2SeqTrainer(model=model, args=args, train_dataset=train, eval_dataset=test,
                             data_collator=DataCollatorForSeq2Seq(tok, model=model), processing_class=tok)
    trainer.train()
    trainer.save_model(a.out)
    tok.save_pretrained(a.out)

    # A few held-out examples, to eyeball before shipping.
    model.eval()
    for r in held[:8]:
        ids = tok(PREFIX + r["input"], return_tensors="pt").input_ids.to(model.device)
        out = tok.decode(model.generate(ids, max_length=MAX_LEN)[0], skip_special_tokens=True)
        print("in : " + r["input"])
        print("out: " + out)
        print("ref: " + r["output"] + "\n")


if __name__ == "__main__":
    main()
    # Everything is saved. Skip interpreter shutdown, which crashes in a CUDA thread on Windows.
    sys.stdout.flush()
    os._exit(0)
