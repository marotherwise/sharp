"""Fine-tune Qwen3.5-2B (Apache-2.0) into Sharp's text fixer, with LoRA.

    python make_context.py build
    python train_llm.py

Saves the merged model to out/fixer3. The prompt here is the one Sharp sends (Grammar.cs), so keep
them in step: the system text, and the user text with the earlier text in front when there is any.
"""
import argparse
import json
import os
import sys

# The threaded weight loader in transformers 5.x crashes on Windows; load one tensor at a time.
os.environ.setdefault("HF_DEACTIVATE_ASYNC_LOAD", "1")
# Don't fetch kernel code from the Hub at run time; the built-in PyTorch path is slower but local.
os.environ.setdefault("USE_HUB_KERNELS", "NO")

import torch
from peft import LoraConfig, get_peft_model
from torch.utils.data import Dataset
from transformers import AutoModelForCausalLM, AutoTokenizer, Trainer, TrainingArguments

BASE = "Qwen/Qwen3.5-2B"
SYSTEM = ("Fix the English text. Keep the writer's spelling (British, American or any other English), "
          "names and words. Reply with the corrected text only.")
HERE = os.path.dirname(os.path.abspath(__file__))


def user_text(r):
    c = r.get("context", "")
    return "Earlier text: " + c + "\n\nText to fix: " + r["input"] if c else r["input"]


def prompt(tok, r):
    msgs = [{"role": "system", "content": SYSTEM}, {"role": "user", "content": user_text(r)}]
    return tok.apply_chat_template(msgs, add_generation_prompt=True, enable_thinking=False, tokenize=False)


class Pairs(Dataset):
    """Prompt tokens are masked out of the loss: the model learns only the answer."""

    def __init__(self, tok, rows):
        self.items = []
        for r in rows:
            p = tok(prompt(tok, r), add_special_tokens=False)["input_ids"]
            a = tok(r["output"] + "<|im_end|>\n", add_special_tokens=False)["input_ids"]
            ids = (p + a)[:640]
            self.items.append((ids, ([-100] * len(p) + a)[:640]))

    def __len__(self):
        return len(self.items)

    def __getitem__(self, i):
        return self.items[i]


def collate(pad):
    def run(batch):
        n = max(len(ids) for ids, _ in batch)
        ids = torch.full((len(batch), n), pad)
        labels = torch.full((len(batch), n), -100)
        mask = torch.zeros((len(batch), n), dtype=torch.long)
        for i, (x, y) in enumerate(batch):
            ids[i, :len(x)] = torch.tensor(x)
            labels[i, :len(y)] = torch.tensor(y)
            mask[i, :len(x)] = 1
        return {"input_ids": ids, "labels": labels, "attention_mask": mask}
    return run


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", default=os.path.join(HERE, "data", "mix.jsonl"))
    ap.add_argument("--limit", type=int, default=0, help="use only this many examples (for a quick test)")
    ap.add_argument("--epochs", type=float, default=1.0)
    ap.add_argument("--out", default=os.path.join(HERE, "out", "fixer3"))
    a = ap.parse_args()

    rows = [json.loads(l) for l in open(a.data, encoding="utf-8")]
    if a.limit:
        rows = rows[:a.limit]
    tok = AutoTokenizer.from_pretrained(BASE)
    model = AutoModelForCausalLM.from_pretrained(BASE, dtype=torch.bfloat16)
    model.gradient_checkpointing_enable()
    model.enable_input_require_grads()
    model = get_peft_model(model, LoraConfig(r=16, lora_alpha=32, lora_dropout=0.05, task_type="CAUSAL_LM",
                                             target_modules="all-linear"))
    model.print_trainable_parameters()

    held = rows[:200]
    train = Pairs(tok, rows[200:])
    args = TrainingArguments(
        output_dir=os.path.join(HERE, "out", "checkpoints"),
        per_device_train_batch_size=8,
        gradient_accumulation_steps=2,
        learning_rate=2e-4,
        num_train_epochs=a.epochs,
        warmup_steps=0.03,
        lr_scheduler_type="cosine",
        bf16=True,
        logging_steps=25,
        save_steps=500,
        save_total_limit=2,
        dataloader_num_workers=0,
        report_to=[],
        remove_unused_columns=False,
    )
    Trainer(model=model, args=args, train_dataset=train, data_collator=collate(tok.pad_token_id)).train()

    model = model.merge_and_unload()
    model.save_pretrained(a.out)
    tok.save_pretrained(a.out)

    model.eval()
    for r in held[:8]:
        ids = tok(prompt(tok, r), return_tensors="pt", add_special_tokens=False).to(model.device)
        out = model.generate(**ids, max_new_tokens=200, do_sample=False)
        print("ctx: " + r.get("context", ""))
        print("in : " + r["input"])
        print("out: " + tok.decode(out[0, ids["input_ids"].shape[1]:], skip_special_tokens=True).strip())
        print("ref: " + r["output"] + "\n")


if __name__ == "__main__":
    main()
    # Everything is saved. Skip interpreter shutdown, which crashes in a CUDA thread on Windows.
    sys.stdout.flush()
    os._exit(0)
