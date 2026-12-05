"""Training pairs that teach the fixer to read the text around a sentence, to fix real mistakes,
and to keep the writer's English: British, American, Australian, Canadian, Indian or Irish
spelling stays as written.

    python make_context.py notes --n 3500    the teacher (Qwen3.5-9B) writes short notes
    python make_context.py mess              the teacher writes sentences from them with mistakes
    python make_context.py build             the pairs: data/mix.jsonl

"notes" writes data/notes.jsonl: short notes in one variety of English, each with a few names or
terms used more than once. "mess" picks sentences from the notes and has the teacher type each one
again the way people really get it wrong (data/messy.jsonl). "build" makes the pairs: the messy
sentence, more typos on top (often in a name or term from the earlier text), the sentences before
it as the context, and the sentence as the teacher first wrote it as the answer. Some sentences
stay unchanged. It also puts the writer's own spelling back into data/distill.jsonl where the
teacher swapped it for another country's, and writes everything to data/mix.jsonl.
"""
import argparse
import concurrent.futures
import contextlib
import difflib
import json
import os
import random
import re
import subprocess
import time
import urllib.request

from make_data import add_mistakes, typo

HERE = os.path.dirname(os.path.abspath(__file__))

VARIETIES = [
    ("British", "colour, realise, organise, travelled, centre, favourite, programme, grey, defence, mum", 30),
    ("American", "color, realize, organize, traveled, center, favorite, program, gray, defense, mom", 30),
    ("Australian", "colour, realise, organise, travelled, centre, favourite, program, grey, mum, arvo", 12),
    ("Canadian", "colour, realize, organize, travelled, centre, favourite, program, grey, defence", 12),
    ("Indian", "colour, realise, organise, travelled, centre, favourite, programme, grey, prepone", 10),
    ("Irish", "colour, realise, organise, travelled, centre, favourite, programme, grey, mam", 6),
]
KINDS = [
    "a note to self about plans for the week", "notes from a work meeting", "a message to a friend",
    "a diary entry", "study notes for a class", "notes on a side project", "a short travel plan",
    "a shopping and errands note", "notes about a book or show", "a reminder for a family event",
    "notes after a doctor's visit", "a short review of a cafe or restaurant", "notes on learning a skill",
    "a bug report written for a teammate", "a plan for a weekend trip", "notes on a sports team",
    "an email draft to a landlord", "notes on a home repair", "a recipe idea with steps in prose",
    "notes on a job interview", "a summary of a podcast", "a message to a coworker about a deadline",
    "notes on a game they are playing", "a gardening log", "notes for a presentation",
    "a note about a pet", "notes on money and a budget", "a short complaint to a company",
    "notes on a new phone or laptop", "a thank-you message", "notes on a school project",
    "a reflection after a long day", "notes on a running or gym routine", "notes about moving house",
]
WRITERS = [
    "a student", "a nurse", "a software developer", "a teacher", "a small business owner", "a retiree",
    "a teenager", "a parent", "a designer", "a chef", "a mechanic", "an office manager", "a researcher",
    "a musician", "a shop worker", "a freelancer", "a farmer", "a project manager", "a journalist",
]
TYPISTS = [
    "someone still learning English", "someone typing fast on a phone", "a tired student",
    "someone who learned English from friends and games", "a busy parent", "someone writing in a hurry",
]
MISTAKES = [
    "misspelled words (like recieve, definately, tomorow, usefull, wich, untill, alot)",
    "wrong verb forms or tense (I seen, he go, she didn't said, we was)",
    "subject and verb that don't agree (the results was, he don't)",
    "the wrong one of two words (their/there/they're, your/you're, then/than, its/it's, to/too, lose/loose)",
    "a missing or wrong article or preposition (go to school at monday, arrive to, discuss about)",
    "wrong plurals or uncountable nouns (informations, advices, two book)",
    "missing apostrophes and capitals (dont, im, i, monday)",
    "wrong word order or double comparatives (more better, I will pick up you)",
    "a missing word or a doubled word",
]


def note_prompt(rng):
    variety, examples, _ = rng.choices(VARIETIES, weights=[v[2] for v in VARIETIES])[0]
    kind, writer = rng.choice(KINDS), rng.choice(WRITERS)
    n = rng.choice([4, 5, 5, 6, 7])
    casual = rng.random() < 0.35
    return variety, (
        f"Write {kind}, as {writer} would type it in a notes app. Write {n} sentences in one paragraph. "
        f"Use {variety} English spelling and words throughout (for example: {examples}). "
        "Mention a few specific names: people, places, products, apps or technical terms. Make some of them "
        "unusual or made up, and use at least one of them two or three times. "
        + ("Keep it casual, the way people really write, but spell and punctuate everything correctly. "
           if casual else "Write naturally and correctly. ")
        + "No lists, headings, emoji or quotes around the text. Reply with the paragraph only.")


def mess_prompt(sentence, rng):
    kinds = rng.sample(MISTAKES, rng.choice([2, 2, 3, 3, 4]))
    n = rng.choice([1, 2, 2, 3, 3, 4])
    return (f"Rewrite the sentence below the way {rng.choice(TYPISTS)} might type it, with {n} "
            f"mistake{'s' if n > 1 else ''}. Choose from: " + "; ".join(kinds) + ". "
            "Change nothing else: keep the same words, names and meaning, and keep British or American "
            "spelling as it is. Reply with the rewritten sentence only.\n\n" + sentence)


def ask(url, text, temperature, max_tokens):
    body = json.dumps({"messages": [{"role": "user", "content": text}], "temperature": temperature,
                       "top_p": 0.95, "max_tokens": max_tokens,
                       "chat_template_kwargs": {"enable_thinking": False}}).encode()
    req = urllib.request.Request(url + "/v1/chat/completions", body, {"Content-Type": "application/json"})
    r = json.load(urllib.request.urlopen(req, timeout=300))
    c = r["choices"][0]
    return c["message"]["content"].strip() if c.get("finish_reason") == "stop" else None


@contextlib.contextmanager
def teacher(a, port=8091):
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
        yield url
    finally:
        srv.kill()


def run(url, jobs, slots, temperature, max_tokens, keep):
    """Send every (tag, prompt) job to the teacher; yields (tag, answer) for answers keep() likes."""
    t0 = time.time()
    with concurrent.futures.ThreadPoolExecutor(slots) as pool:
        futures = {pool.submit(ask, url, p, temperature, max_tokens): tag for tag, p in jobs}
        kept = 0
        for i, fut in enumerate(concurrent.futures.as_completed(futures), 1):
            try:
                text = fut.result()
            except Exception:
                text = None
            if text and keep(futures[fut], text):
                kept += 1
                yield futures[fut], text
            if i % 250 == 0:
                print(f"{i}/{len(jobs)} done, {kept} kept, {i / (time.time() - t0):.1f}/s", flush=True)


def notes(a):
    rng = random.Random(41)
    jobs = [note_prompt(rng) for _ in range(a.n)]
    out = os.path.join(HERE, "data", "notes.jsonl")
    ok = lambda _, t: "\n" not in t and 150 <= len(t) <= 1200 and t.isascii()
    with teacher(a) as url, open(out, "w", encoding="utf-8") as f:
        for variety, text in run(url, jobs, a.slots, 0.9, 400, ok):
            f.write(json.dumps({"variety": variety, "text": text}, ensure_ascii=False) + "\n")
    print(f"notes -> {out}", flush=True)


SENT = re.compile(r"(?<=[.!?])\s+(?=[A-Z0-9\"'])")
WORD = re.compile(r"[A-Za-z]+(?:'[A-Za-z]+)*")
SKIP_S = {"was", "is", "has", "does", "goes", "this", "thus", "yes", "us", "bus", "plus", "gas", "its", "his"}


def picks():
    """(note number, sentence number, sentence) for the sentences that become pairs."""
    rng = random.Random(43)
    for i, line in enumerate(open(os.path.join(HERE, "data", "notes.jsonl"), encoding="utf-8")):
        sents = SENT.split(json.loads(line)["text"].strip())
        if len(sents) < 3:
            continue
        # Mostly sentences with text before them; sometimes the first, with none.
        ks = rng.sample(range(1, len(sents)), min(len(sents) - 1, rng.choice([2, 2, 3])))
        if rng.random() < 0.2:
            ks.append(0)
        for k in ks:
            if 15 <= len(sents[k]) <= 300:
                yield i, k, sents[k]


def spelling_groups():
    groups = {}
    for i, line in enumerate(open(os.path.join(HERE, "out", "sharp-words.txt"), encoding="utf-8")):
        if "|" in line and not line.startswith("#"):
            for p, part in enumerate(line.split("|")):
                for w in part.split():
                    groups.setdefault(w, set()).add((i, p))
    return groups


def dictionary():
    words = set()
    for line in open(os.path.join(HERE, "out", "sharp-words.txt"), encoding="utf-8"):
        if not line.startswith("#"):
            words.update(w.lower() for w in re.split(r"[ |]", line.strip()) if w)
    return words


def variants(x, y, groups):
    return x != y and any(g == h and p != q for g, p in groups.get(x, ()) for h, q in groups.get(y, ()))


def mess(a):
    rng = random.Random(47)
    groups, known = spelling_groups(), dictionary()
    # Only sentences whose every everyday word is in the dictionary: the teacher would "mistype"
    # slang like gettin' into getting, and the pair would then teach the model to undo a fix.
    rows = {(i, k): s for i, k, s in picks()
            if all(w.lower() in known for w in WORD.findall(s) if w.islower())}
    jobs = [((i, k), mess_prompt(s, rng)) for (i, k), s in rows.items()]
    print(f"{len(jobs)} sentences to mess up", flush=True)

    def ok(key, text):
        clean = rows[key]
        if "\n" in text or text == clean or not text.isascii() or len(text) > len(clean) * 1.25 + 10:
            return False
        if difflib.SequenceMatcher(None, clean.lower(), text.lower()).ratio() < 0.6:
            return False
        # A mistake must not be another country's spelling: that would teach the model to swap them.
        mine = {w.lower() for w in WORD.findall(clean)}
        return not any(variants(m, w.lower(), groups) for w in WORD.findall(text) for m in mine)

    out = os.path.join(HERE, "data", "messy.jsonl")
    with teacher(a) as url, open(out, "w", encoding="utf-8") as f:
        for (i, k), text in run(url, jobs, a.slots, 0.8, 200, ok):
            f.write(json.dumps({"note": i, "k": k, "clean": rows[(i, k)], "messy": text}, ensure_ascii=False) + "\n")
    print(f"messy sentences -> {out}", flush=True)


def context_of(sents):
    """The text before a sentence as Sharp sends it (Grammar.Context): at most 400 characters."""
    s = " ".join(sents).strip()
    if len(s) <= 400:
        return s
    s = s[-400:]
    return s[s.find(" ") + 1:]


def texting(s):
    return s.lower().replace("'", "").rstrip(".!?")


def name_typo(s, context, rng):
    """Misspell a name or term that the writer already used in the context."""
    ctx = set(WORD.findall(context))
    names = [w for w in WORD.findall(s) if w in ctx and len(w) >= 5 and w.isalpha()]
    if not names:
        return None
    rare = [w for w in names if w[0].isupper() or not w.islower()]
    w = rng.choice(rare or names)
    t = typo(w, rng)
    return None if t == w else re.sub(r"\b" + re.escape(w) + r"\b", t, s, count=1)


def word_typo(s, rng):
    words = [m for m in re.finditer(r"\b[a-z]{5,}\b", s)]
    if not words:
        return None
    m = rng.choice(words)
    t = typo(m.group(), rng)
    return s[:m.start()] + t + s[m.end():]


def drop_s(s, rng):
    """'she likes' -> 'she like': the third-person -s people leave off."""
    hits = [m for m in re.finditer(r"\b(?:[Hh]e|[Ss]he|[Ii]t|[Tt]his|[Tt]hat|[A-Z][a-z]+) ([a-z]{3,}?)s\b", s)
            if m.group(1) + "s" not in SKIP_S and not m.group(1).endswith("s")]
    if not hits:
        return None
    m = rng.choice(hits)
    return s[:m.end() - 1] + s[m.end():]


def corrupt(clean, messy, context, rng):
    out = messy or (rng.random() < 0.3 and drop_s(clean, rng)) or add_mistakes(clean, rng) or clean
    if context and rng.random() < 0.45:
        out = name_typo(out, context, rng) or out
    if rng.random() < 0.35:
        out = word_typo(out, rng) or out
    return out if out != clean else None


def keep_spelling(src, dst, groups):
    """Put the writer's spelling back where the teacher swapped it for another country's."""
    own = {w.lower() for w in WORD.findall(src)}

    def back(m):
        w = m.group(0)
        lw = w.lower()
        if lw in own or lw not in groups:
            return w
        for o in own:
            if variants(o, lw, groups):
                return o[0].upper() + o[1:] if w[0].isupper() else o
        return w
    return WORD.sub(back, dst)


def build(a):
    rng = random.Random(43)
    notes_ = [SENT.split(json.loads(l)["text"].strip()) for l in open(os.path.join(HERE, "data", "notes.jsonl"), encoding="utf-8")]
    messy = {}
    path = os.path.join(HERE, "data", "messy.jsonl")
    if os.path.exists(path):
        for l in open(path, encoding="utf-8"):
            r = json.loads(l)
            messy[(r["note"], r["k"])] = r["messy"]
    rows = []
    for i, k, clean in picks():
        before = notes_[i][max(0, k - 6):k]
        if before and rng.random() < 0.25:   # real notes have mistakes in them too
            j = rng.randrange(len(before))
            before[j] = add_mistakes(before[j], rng) or before[j]
        context = context_of(before)
        r = rng.random()
        src = clean if r < 0.12 else texting(clean) if r < 0.2 else corrupt(clean, messy.get((i, k)), context, rng)
        if src:
            rows.append({"context": context, "input": src, "output": clean})
    print(f"{len(rows)} pairs from notes ({len(messy)} with the teacher's mistakes)")

    groups, swapped = spelling_groups(), 0
    for line in open(os.path.join(HERE, "data", "distill.jsonl"), encoding="utf-8"):
        r = json.loads(line)
        out = keep_spelling(r["input"], r["output"], groups)
        swapped += out != r["output"]
        rows.append({"context": "", "input": r["input"], "output": out})
    print(f"{swapped} distilled answers got the writer's spelling back")

    rng.shuffle(rows)
    with open(os.path.join(HERE, "data", "mix.jsonl"), "w", encoding="utf-8") as f:
        for r in rows:
            f.write(json.dumps(r, ensure_ascii=False) + "\n")
    print(f"{len(rows)} pairs -> data/mix.jsonl")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("step", choices=["notes", "mess", "build"])
    ap.add_argument("--n", type=int, default=3500)
    ap.add_argument("--teacher", default=os.path.join(HERE, "models", "Qwen3.5-9B-Q4_K_M.gguf"))
    ap.add_argument("--server", default=os.path.join(HERE, "cuda", "llama-server.exe"))
    ap.add_argument("--slots", type=int, default=8)
    a = ap.parse_args()
    {"notes": notes, "mess": mess, "build": build}[a.step](a)


if __name__ == "__main__":
    main()
