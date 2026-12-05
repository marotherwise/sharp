"""Compare grammar models on hard sentences, on CPU, through llama-server.

    python bench.py models/Qwen3.5-2B-Q4_K_M.gguf
    python bench.py t5            (the current ONNX model, for comparison)
"""
import json
import os
import subprocess
import sys
import time
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))

TESTS = [
    "Please I want the model to be smart, this model look dumb.",
    "i dont want it like windows dumb native, i want it like real ai that fix text",
    "Their going too the store tomorow, and there car is broke.",
    "Me and him goes to the gym everyday but he never lift heavy.",
    "I would of went if I knew it was this much fun.",
    "The data shows that less people are reading books then before.",
    "Can you borrow me your charger? Mine is dead since yesterday.",
    "Its been a long time since we last seen each other, how you been?",
    "I recieved you're email and I will definately reply by monday.",
    "The effect of the new policy are still not clear for most of employees.",
    "She told me she is coming tomorrow but she didnt said what time.",
    "Despite of the rain we decided to go hiking, it was a great idea.",
    "I'm looking forward to hear from you soon.",
    "The team have discussed about the problem in yesterday meeting.",
    "lowkey this app is fire, ngl i use it everyday",
    "He has a lot of experiences in software developing.",
    "This sentence is already perfectly fine.",
    "We shipped the update on Friday, and nobody noticed.",
    "If I would have known, I would have told you.",
    "The informations you gave me was very usefull.",
    "I seen the movie last night and it was more better then the book.",
    "Every students in the class have they're own laptop.",
    "Call me when you arrive to the airport, I will pick up you.",
    "Run `npm install` then open http://localhost:3000 in you browser.",
]

SYSTEM = ("You fix English text. Correct spelling, grammar, punctuation and capitalization, and replace "
          "words that are clearly wrong. Keep the writer's meaning, tone, slang and wording otherwise. "
          "Don't add or remove information. Leave code and links as they are. "
          "Reply with the corrected text only.")
SHORT = "Fix the English text. Reply with the corrected text only."   # what Sharp sends; see train_llm.py
if "--short" in sys.argv:
    sys.argv.remove("--short")
    SYSTEM = SHORT


def t5():
    sys.path.insert(0, os.path.join(HERE, ".."))
    import onnxruntime as ort
    from transformers import AutoTokenizer
    from export import fix
    d = os.path.join(HERE, "..", "out", "onnx")
    tok = AutoTokenizer.from_pretrained(os.path.join(HERE, "..", "out", "model"))
    enc = ort.InferenceSession(os.path.join(d, "encoder_model.onnx"))
    dec = ort.InferenceSession(os.path.join(d, "decoder_model.onnx"))
    for s in TESTS:
        t = time.time()
        out = fix(tok, enc, dec, s)
        yield s, out, time.time() - t


def hf(repo):
    """The same prompt through transformers on the GPU: for judging quality, not speed."""
    os.environ.setdefault("HF_DEACTIVATE_ASYNC_LOAD", "1")
    import torch
    from transformers import AutoModelForCausalLM, AutoTokenizer
    tok = AutoTokenizer.from_pretrained(repo)
    model = AutoModelForCausalLM.from_pretrained(repo, dtype=torch.bfloat16).cuda().eval()
    for s in TESTS:
        msgs = [{"role": "system", "content": SYSTEM}, {"role": "user", "content": s}]
        ids = tok.apply_chat_template(msgs, add_generation_prompt=True, enable_thinking=False,
                                      return_tensors="pt", return_dict=True).to("cuda")
        t = time.time()
        out = model.generate(**ids, max_new_tokens=200, do_sample=False)
        text = tok.decode(out[0, ids["input_ids"].shape[1]:], skip_special_tokens=True)
        yield s, text.strip(), time.time() - t


def llm(model, port=8090):
    exe = os.path.join(HERE, "bin", "llama-server.exe")
    srv = subprocess.Popen([exe, "-m", model, "--port", str(port), "-c", "2048", "-ngl", "0", "--no-webui"],
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        url = f"http://127.0.0.1:{port}"
        for _ in range(240):
            try:
                if json.load(urllib.request.urlopen(url + "/health")).get("status") == "ok":
                    break
            except Exception:
                pass
            time.sleep(0.5)
        for s in TESTS:
            body = json.dumps({"messages": [{"role": "system", "content": SYSTEM}, {"role": "user", "content": s}],
                               "temperature": 0, "max_tokens": 200,
                               "chat_template_kwargs": {"enable_thinking": False}}).encode()
            t = time.time()
            r = json.load(urllib.request.urlopen(urllib.request.Request(
                url + "/v1/chat/completions", body, {"Content-Type": "application/json"})))
            yield s, r["choices"][0]["message"]["content"].strip(), time.time() - t
    finally:
        srv.kill()


def main():
    what = sys.argv[1]
    if what == "t5":
        rows = t5()
    elif what.endswith(".gguf"):
        rows = llm(os.path.join(HERE, what))
    else:
        rows = hf(what)
    total, changed_ok = 0.0, 0
    for s, out, sec in rows:
        total += sec
        mark = "  " if out != s else "= "
        print(f"{sec*1000:6.0f} ms {mark}{out}")
    print(f"avg {total / len(TESTS) * 1000:.0f} ms per sentence")


if __name__ == "__main__":
    main()
    sys.stdout.flush()
    os._exit(0)   # skip interpreter shutdown, which crashes in a CUDA thread on Windows
