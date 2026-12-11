# Grammar model, first version

Sharp now uses a small language model for the grammar fix: see [llm/](llm/).

This folder made the first one, a T5 model that ran through ONNX Runtime in Sharp 1.0. It's [Unbabel/gec-t5_small](https://huggingface.co/Unbabel/gec-t5_small) (Apache-2.0, 60M parameters), fine-tuned by the scripts here and exported to INT8 ONNX, and it stays in the [model-v1 release](https://github.com/marotherwise/sharp/releases/tag/model-v1).

## Train

Needs an NVIDIA GPU. An RTX 3060 with 12 GB trains 500k pairs in about half an hour.

```
python -m venv .venv
.venv\Scripts\activate
pip install -r requirements.txt
python train.py --pairs 500000
```

`train.py` downloads one shard (370 MB, 1.8M pairs) of [C4_200M](https://github.com/google-research-datasets/C4_200M-synthetic-dataset-for-grammatical-error-correction), Google's synthetic grammar-error corpus, keeps the pairs that are small fixes rather than rewrites, and fine-tunes on them. It prints a few before and after examples when it's done.

## Export

onnxruntime has no wheels for the newest Python, so export from a second venv on Python 3.10 to 3.13:

```
py -3.13 -m venv .venv-export
.venv-export\Scripts\activate
pip install torch --index-url https://download.pytorch.org/whl/cpu
pip install -r requirements-export.txt
python export.py out/model
```

`export.py` writes the INT8 ONNX files to `out/onnx`, runs a few sentences through them with the same loop the app uses, and prints each file's size and SHA-256.

## Ship it

1. Upload the three files from `out/onnx` to a GitHub release (or a Hugging Face repo you own).
2. In `src/Grammar.cs`, point the model URLs at them and paste in the sizes and SHA-256 values from `export.py`.
3. Rebuild. The app refuses any file whose checksum doesn't match.

## Licences

- Unbabel/gec-t5_small: Apache-2.0
- C4_200M edits: CC BY 4.0, built on C4 (ODC-BY)
- ONNX Runtime: MIT

Avoid datasets marked non-commercial or research-only (JFLEG, Lang-8, NUCLE, W&I+LOCNESS), so the model stays free to share.
