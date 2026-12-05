"""Try a grammar model on hard sentences, on CPU, through llama-server, with the prompt Sharp sends.

    python bench.py out/sharp-fixer-2b.gguf
    python bench.py out/sharp-fixer-2b.gguf --teacher    (the long instruction distill.py gives the teacher)
    python bench.py Qwen/Qwen3.5-2B                       (a Hugging Face model, on the GPU)

Each test is the text before the sentence (what Sharp sends as the earlier text) and the sentence.
The model's raw answer is shown; Sharp's own checks (Grammar.Accept) come after it in the app.
"""
import json
import os
import subprocess
import sys
import time
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))

TESTS = [
    ("", "Please I want the model to be smart, this model look dumb."),
    ("", "i dont want it like windows dumb native, i want it like real ai that fix text"),
    ("", "Their going too the store tomorow, and there car is broke."),
    ("", "Me and him goes to the gym everyday but he never lift heavy."),
    ("", "I would of went if I knew it was this much fun."),
    ("", "The data shows that less people are reading books then before."),
    ("", "Can you borrow me your charger? Mine is dead since yesterday."),
    ("", "Its been a long time since we last seen each other, how you been?"),
    ("", "I recieved you're email and I will definately reply by monday."),
    ("", "The effect of the new policy are still not clear for most of employees."),
    ("", "She told me she is coming tomorrow but she didnt said what time."),
    ("", "Despite of the rain we decided to go hiking, it was a great idea."),
    ("", "I'm looking forward to hear from you soon."),
    ("", "The team have discussed about the problem in yesterday meeting."),
    ("", "lowkey this app is fire, ngl i use it everyday"),
    ("", "He has a lot of experiences in software developing."),
    ("", "This sentence is already perfectly fine."),
    ("", "We shipped the update on Friday, and nobody noticed."),
    ("", "If I would have known, I would have told you."),
    ("", "The informations you gave me was very usefull."),
    ("", "I seen the movie last night and it was more better then the book."),
    ("", "Every students in the class have they're own laptop."),
    ("", "Call me when you arrive to the airport, I will pick up you."),
    ("", "Run `npm install` then open http://localhost:3000 in you browser."),
    # The writer's own English: nothing to change but the mistakes.
    ("", "My favourite colour is grey and I realise its not for everyone."),
    ("", "We travelled to the city centre and organised a programme for the kids."),
    ("", "The theatre was full and the neighbours was very loud."),
    ("", "I realize the color of the theater seats is gray."),
    ("", "See you this arvo at the servo, mate."),
    ("", "Mum said the lift in our block of flats is broken again."),
    # The text before the sentence tells the model which names and words are meant.
    ("I've been learning Kubernetes for work. My manager, Priyanka, set up the cluster last week.",
     "priyanka said the kubernets cluster are ready now"),
    ("Our app is called Zentrio and it runs on Windows.", "I think zentrio need a better logo"),
    ("Me and Siobhan are going to Galway next weekend.", "siobhan booked the hostel but she dont know the address"),
    ("We use the FlimFlam app for lesson plans at St. Jude's.", "The flimflam app crash every time I open it"),
    ("Note to self: call Dr. Okonkwo about the results.", "Dr. Okonkow said the results was fine."),
    ("The colour scheme for the new website is teal and grey.", "I need to finalise the colour of the buttons tomorow."),
]

SYSTEM = ("Fix the English text. Keep the writer's spelling (British, American or any other English), "
          "names and words. Reply with the corrected text only.")   # what Sharp sends; see train_llm.py
if "--teacher" in sys.argv:
    sys.argv.remove("--teacher")
    sys.path.insert(0, HERE)
    from distill import TEACHER as SYSTEM
OLD = "--v2" in sys.argv   # model v2 (Sharp 1.1): a shorter instruction, and it never saw earlier text
if OLD:
    sys.argv.remove("--v2")
    SYSTEM = "Fix the English text. Reply with the corrected text only."


def user_text(context, text):
    return "Earlier text: " + context + "\n\nText to fix: " + text if context and not OLD else text


def hf(repo):
    """The same prompt through transformers on the GPU: for judging quality, not speed."""
    os.environ.setdefault("HF_DEACTIVATE_ASYNC_LOAD", "1")
    import torch
    from transformers import AutoModelForCausalLM, AutoTokenizer
    tok = AutoTokenizer.from_pretrained(repo)
    model = AutoModelForCausalLM.from_pretrained(repo, dtype=torch.bfloat16).cuda().eval()
    for c, s in TESTS:
        msgs = [{"role": "system", "content": SYSTEM}, {"role": "user", "content": user_text(c, s)}]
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
        for c, s in TESTS:
            body = json.dumps({"messages": [{"role": "system", "content": SYSTEM},
                                            {"role": "user", "content": user_text(c, s)}],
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
    rows = llm(os.path.join(HERE, what)) if what.endswith(".gguf") else hf(what)
    total = 0.0
    for s, out, sec in rows:
        total += sec
        print(f"{sec*1000:6.0f} ms {'= ' if out == s else '  '}{out}")
    print(f"avg {total / len(TESTS) * 1000:.0f} ms per sentence")


if __name__ == "__main__":
    main()
    sys.stdout.flush()
    os._exit(0)   # skip interpreter shutdown, which crashes in a CUDA thread on Windows
