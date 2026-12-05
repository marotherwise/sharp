"""Build sharp-words.txt: the English word list Sharp checks fixes against.

    git clone --depth 1 https://github.com/en-wl/wordlist
    python make_words.py wordlist

Reads wordlist/data/scowl-pre.txt (the English Speller Database, formerly SCOWL) and keeps every
word up to size 70 in American, British (-ise and -ize), Canadian and Australian spelling.

The file has three kinds of lines:
    # ...                      the word list's copyright notice
    word                       a known English word
    color colors|colour colours  spelling variants: words in different |-parts are the same word
                               spelled for different countries
Sharp uses it to refuse fixes that put in a word that isn't English, and to keep the writer's
own spelling (colour stays colour, color stays color).
"""
import os
import re
import sys

MAX_SIZE = 70
LINE = re.compile(r"^(?P<sizes>[^:]*?): (?:(?P<tags>[A-Z_][A-Za-z_\-=. ]*?): )?(?P<lemma>\S+|-) <[^>]*>(?:: (?P<forms>.*))?$")
WORD = re.compile(r"[A-Za-z][A-Za-z'\-]*")


def blocks(path):
    block = []
    for line in open(path, encoding="utf-8"):
        line = line.rstrip("\n")
        if not line:
            if block:
                yield block
            block = []
        else:
            block.append(line)
    if block:
        yield block


def notice(repo):
    text = open(os.path.join(repo, "Copyright"), encoding="utf-8").read()
    general = text.split("\n===")[0].strip()
    au = text.split("=== AU")[1].split("\n===")[0].strip()
    return general + "\n\n" + au


def main():
    repo = sys.argv[1]
    out = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "out", "sharp-words.txt")
    words, groups = set(), []
    for block in blocks(os.path.join(repo, "data", "scowl-pre.txt")):
        by_tags = {}
        for line in block:
            m = LINE.match(line.split(" #")[0].rstrip())
            if not m:
                continue
            first = re.match(r"\d+", m["sizes"])
            if not first or int(first.group()) > MAX_SIZE:
                continue
            found = [] if m["lemma"] == "-" else [m["lemma"]]
            if m["forms"]:
                found += WORD.findall(re.sub(r"(?:\b[A-Z_]+[vV=.]? )*\b[A-Z_]+[vV=.]?: ", "", m["forms"]))
            found = [w.rstrip("-") for w in found if w.isascii() and " " not in w]
            found = [w for w in found if w and w[0].isalpha()]
            words.update(found)
            tags = (m["tags"] or "").split()
            # Only real spellings count, not the rarer variants (marked v or V) of one country.
            countries = frozenset(t.rstrip("=.") for t in tags if not t.endswith(("v", "V")) and t[:1] in "ABZCD")
            if countries:
                by_tags.setdefault(countries, set()).update(w.lower() for w in found)
        if len(by_tags) > 1:
            parts = [sorted(ws) for ws in by_tags.values()]
            if all(parts):
                groups.append("|".join(" ".join(p) for p in parts))

    os.makedirs(os.path.dirname(out), exist_ok=True)
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        for line in notice(repo).splitlines():
            f.write(("# " + line).rstrip() + "\n")
        for w in sorted(words, key=str.lower):
            f.write(w + "\n")
        for g in sorted(set(groups)):
            f.write(g + "\n")
    print(f"{len(words)} words, {len(groups)} spelling groups -> {out}")


if __name__ == "__main__":
    main()
