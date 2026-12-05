"""Export the trained model to the INT8 ONNX files Sharp downloads.

    python export.py out/model

Run it with the packages in requirements-export.txt. Writes out/onnx/{encoder_model,
decoder_model}.onnx and tokenizer.json, checks that the INT8 model still fixes a few
sentences, and prints each file's size and SHA-256 for the Parts list in src/Grammar.cs.
"""
import hashlib
import os
import shutil
import sys

import numpy as np
import onnxruntime as ort
import torch
from onnxruntime.quantization import QuantType, quantize_dynamic
from transformers import AutoTokenizer, T5ForConditionalGeneration

PREFIX = "gec: "
OPSET = 14   # what the onnxruntime.dll Sharp downloads (1.20.1) runs without surprises


class Encoder(torch.nn.Module):
    def __init__(self, model):
        super().__init__()
        self.encoder = model.get_encoder()

    def forward(self, input_ids, attention_mask):
        return self.encoder(input_ids=input_ids, attention_mask=attention_mask).last_hidden_state


class Decoder(torch.nn.Module):
    """One decoding step without a cache: Sharp re-runs it on the whole prefix each time.
    Sentences are short, so that costs little and keeps the app's side simple."""

    def __init__(self, model):
        super().__init__()
        self.model = model

    def forward(self, encoder_attention_mask, input_ids, encoder_hidden_states):
        return self.model(encoder_outputs=(encoder_hidden_states,), attention_mask=encoder_attention_mask,
                          decoder_input_ids=input_ids, use_cache=False).logits


def export(model, out):
    ids = torch.ones(1, 9, dtype=torch.long)
    mask = torch.ones(1, 9, dtype=torch.long)
    hidden = torch.zeros(1, 9, model.config.d_model)
    dec = torch.zeros(1, 3, dtype=torch.long)
    enc_axes = {0: "batch_size", 1: "encoder_sequence_length"}
    torch.onnx.export(Encoder(model), (ids, mask), os.path.join(out, "encoder_model.onnx"),
                      input_names=["input_ids", "attention_mask"], output_names=["last_hidden_state"],
                      dynamic_axes={"input_ids": enc_axes, "attention_mask": enc_axes, "last_hidden_state": enc_axes},
                      opset_version=OPSET, dynamo=False)
    torch.onnx.export(Decoder(model), (mask, dec, hidden), os.path.join(out, "decoder_model.onnx"),
                      input_names=["encoder_attention_mask", "input_ids", "encoder_hidden_states"],
                      output_names=["logits"],
                      dynamic_axes={"encoder_attention_mask": enc_axes, "encoder_hidden_states": enc_axes,
                                    "input_ids": {0: "batch_size", 1: "decoder_sequence_length"},
                                    "logits": {0: "batch_size", 1: "decoder_sequence_length"}},
                      opset_version=OPSET, dynamo=False)


def fix(tok, enc, dec, text, max_len=128):
    """Greedy decoding, the same loop Sharp runs."""
    ids = np.array([tok(PREFIX + text).input_ids], dtype=np.int64)
    mask = np.ones_like(ids)
    hidden = enc.run(["last_hidden_state"], {"input_ids": ids, "attention_mask": mask})[0]
    out = [0]   # T5 starts decoding from the pad token
    while len(out) < max_len:
        logits = dec.run(["logits"], {"encoder_attention_mask": mask, "input_ids": np.array([out], dtype=np.int64),
                                      "encoder_hidden_states": hidden})[0]
        nxt = int(logits[0, -1].argmax())
        if nxt == tok.eos_token_id:
            break
        out.append(nxt)
    return tok.decode(out, skip_special_tokens=True)


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def main():
    src = sys.argv[1] if len(sys.argv) > 1 else "out/model"
    fp32, out = "out/onnx-fp32", "out/onnx"
    os.makedirs(fp32, exist_ok=True)
    os.makedirs(out, exist_ok=True)

    tok = AutoTokenizer.from_pretrained(src)
    export(T5ForConditionalGeneration.from_pretrained(src).eval(), fp32)
    for name in ("encoder_model.onnx", "decoder_model.onnx"):
        quantize_dynamic(os.path.join(fp32, name), os.path.join(out, name), weight_type=QuantType.QInt8)
    shutil.copy(os.path.join(src, "tokenizer.json"), os.path.join(out, "tokenizer.json"))

    enc = ort.InferenceSession(os.path.join(out, "encoder_model.onnx"), providers=["CPUExecutionProvider"])
    dec = ort.InferenceSession(os.path.join(out, "decoder_model.onnx"), providers=["CPUExecutionProvider"])
    for s in ("She go to school every day.", "He don't know nothing about it.",
              "I has a apple and two banana.", "This sentence is already fine."):
        print(f"{s}  ->  {fix(tok, enc, dec, s)}")
    print()
    for name in ("encoder_model.onnx", "decoder_model.onnx", "tokenizer.json"):
        p = os.path.join(out, name)
        print(f"{name:22} {os.path.getsize(p):>11}  {sha256(p)}")


if __name__ == "__main__":
    main()
