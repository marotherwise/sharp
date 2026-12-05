# Sharp's text fixer

The grammar fix in Sharp runs a small language model on your own PC through [llama.cpp](https://github.com/ggml-org/llama.cpp). It's [Qwen3.5-2B](https://huggingface.co/Qwen/Qwen3.5-2B) (Apache-2.0), fine-tuned to fix English text and leave everything else alone, then quantized to a 1.3 GB GGUF.

## How it was made

1. **Messy text.** `distill.py` takes text from one shard of [C4_200M](https://github.com/google-research-datasets/C4_200M-synthetic-dataset-for-grammatical-error-correction): its sentences with errors, clean sentences with everyday mistakes added (`dont`, `their`/`there`, `could of`, typos, no capital, no period), texting-style text, and some text that is already right.
2. **Good answers.** A bigger model, [Qwen3.5-9B](https://huggingface.co/Qwen/Qwen3.5-9B) (Apache-2.0), fixes each one on the GPU through `llama-server`. Answers that look like rewrites or chat are dropped.
3. **Fine-tune.** `train_llm.py` teaches Qwen3.5-2B those answers with LoRA, using the short prompt Sharp sends.
4. **Check.** `bench.py` runs 24 hard sentences through a model on the CPU and times them.

The first try trained on C4_200M's own corrections (`make_data.py`). It came out timid, because many of those "corrections" still contain errors, so it isn't used.

## Run it yourself

Needs an NVIDIA GPU with 12 GB, the CUDA and CPU builds of llama.cpp release `b13002` in `cuda\` and `bin\`, and the C4_200M shard from `..\train.py`.

```
pip install -r ..\requirements.txt peft
python distill.py --n 16000
python train_llm.py --data data\distill.jsonl
python src\<llama.cpp source>\convert_hf_to_gguf.py out\fixer --outtype bf16 --outfile out\fixer-bf16.gguf
bin\llama-quantize.exe out\fixer-bf16.gguf out\sharp-fixer-2b.gguf Q4_K_M
python bench.py out\sharp-fixer-2b.gguf --short
```

Then upload the GGUF to a release, and put its URL, size and SHA-256 in `src/Grammar.cs`.

## Licences

- Qwen3.5-2B and Qwen3.5-9B: Apache-2.0
- C4_200M edits: CC BY 4.0, built on C4 (ODC-BY)
- llama.cpp: MIT
