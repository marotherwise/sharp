# Sharp's text fixer

The grammar fix in Sharp runs a small language model on your own PC through [llama.cpp](https://github.com/ggml-org/llama.cpp). It's [Qwen3.5-2B](https://huggingface.co/Qwen/Qwen3.5-2B) (Apache-2.0), fine-tuned to fix English text and leave everything else alone, then quantized to a GGUF file.

Sharp sends the model the sentence to fix and the few hundred characters before it, so a name or word you already used is spelled the same way again. Every fix then goes through a check in Sharp (`Grammar.Accept` in `src/Grammar.cs`) with an English word list:

- a fix may not bring in a word that isn't English, unless you used it nearby,
- it may not change a name you use, or bring in a name or acronym you never wrote,
- your spelling stays yours: if you write colour, realise or travelled, the fix keeps them, and so it does for color, realize and traveled.

## How it was made

1. **Notes.** `make_context.py notes`: a bigger model, [Qwen3.5-9B](https://huggingface.co/Qwen/Qwen3.5-9B) (Apache-2.0), writes short notes, messages and diary entries in British, American, Australian, Canadian, Indian and Irish English, each with a few names and terms used more than once.
2. **Mistakes.** `make_context.py mess`: the same model types sentences from those notes again the way people really get them wrong: misspellings, wrong verb forms, their/there, missing apostrophes. Mistakes that are just another country's spelling are thrown out.
3. **Pairs.** `make_context.py build`: the messy sentence, more typos on top (often in a name from the earlier text), and the text before it as context. The answer is the sentence as first written. Some sentences stay as they are, to teach the model to leave good text alone.
4. **More pairs.** `distill.py`: sentences from one shard of [C4_200M](https://github.com/google-research-datasets/C4_200M-synthetic-dataset-for-grammatical-error-correction) with errors or added everyday mistakes, fixed by Qwen3.5-9B. `build` puts the writer's own spelling back where the teacher changed it.
5. **Fine-tune.** `train_llm.py` teaches Qwen3.5-2B all of it with LoRA, with the prompt Sharp sends.
6. **Check.** `bench.py` runs hard sentences through a model on the CPU and times them.

The word list is `make_words.py`'s output from the [English Speller Database](https://github.com/en-wl/wordlist) (formerly SCOWL) by Kevin Atkinson: its words up to size 70 in all five spellings, and the groups of words that are spelled differently from country to country.

## Run it yourself

Needs an NVIDIA GPU with 12 GB, the CUDA and CPU builds of llama.cpp release `b13002` in `cuda\` and `bin\`, and the C4_200M shard from `..\train.py`.

```
pip install -r ..\requirements.txt peft
git clone --depth 1 https://github.com/en-wl/wordlist ..\..\..\wordlist
python make_words.py ..\..\..\wordlist
python distill.py --n 16000
python make_context.py notes --n 3500
python make_context.py mess
python make_context.py build
python train_llm.py
python src\<llama.cpp source>\convert_hf_to_gguf.py out\fixer3 --outtype bf16 --outfile out\fixer3-bf16.gguf
bin\llama-quantize.exe out\fixer3-bf16.gguf out\sharp-fixer-2b.gguf Q4_K_M
python bench.py out\sharp-fixer-2b.gguf
```

Then upload the GGUF and `out\sharp-words.txt` to a release, and put their URL, size and SHA-256 in `src/Grammar.cs`.

## Licences

- Qwen3.5-2B and Qwen3.5-9B: Apache-2.0
- C4_200M edits: CC BY 4.0, built on C4 (ODC-BY)
- English Speller Database: MIT-like, see the notice at the top of `sharp-words.txt`
- llama.cpp: MIT
