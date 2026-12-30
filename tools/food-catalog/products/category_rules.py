"""Category slug for a food, from categories.csv beside this file. No dependencies.

    from category_rules import category
    category(['snacks', 'cashew-nuts'], 'Salted cashews')  -> 'cashew'
    category([], 'Творог 5%')                              -> 'cottage_cheese'

Tags decide first (Open Food Facts `categories_tags`, with or without the `en:` prefix). When they give nothing or only
a broad category, the name decides. Always returns a slug that is in the table; `grocery` when nothing fits.
"""
import csv
import os
import re
import unicodedata

BROAD = {"snack", "sweets", "drink", "grocery"}
KINDS = {"fish", "nuts", "seeds", "beans", "spices", "crustaceans", "mollusks", "beverages", "snacks", "candies"}


def norm(text):
    text = text.lower().replace("ё", "е").replace("й", "\x01")
    text = "".join(c for c in unicodedata.normalize("NFD", text) if not unicodedata.combining(c)).replace("\x01", "й")
    return " ".join(re.sub(r"[^0-9a-zа-я]+", " ", text).split())


def make(words):
    index = {}
    for phrase, slug in words:
        phrase = norm(phrase)
        pattern = None
        if re.search("[а-я]", phrase):  # Russian endings vary; a short word may only grow by two letters
            pattern = re.compile(" ".join(re.escape(w) + (r"\S{0,2}" if len(w) < 5 else r"\S{0,4}") for w in phrase.split()) + " ")
        index.setdefault(phrase.split()[0][:3], []).append((phrase, slug, pattern))

    def by_name(name):
        """English names end with the food, Russian names start with it. A longer phrase wins a tie."""
        head = norm(re.split(r",| with | w/ | in | с | в | со ", " " + name.lower() + " ")[0])
        texts = [head, norm(name)]
        parts = [norm(p) for p in name.split(",")[:2]]
        if len(parts) == 2 and re.search("[a-z]", parts[0]):  # USDA style: "Oil, olive", "Fish, salmon, raw"
            texts[:0] = [parts[1]] if parts[0] in KINDS else [parts[1] + " " + parts[0]]
        for text in texts:
            best = None
            line = " " + text + " "
            for m in re.finditer(r"(?<= )\S+", line):
                for phrase, slug, pattern in index.get(m[0][:3], ()):
                    if pattern:
                        if not pattern.match(line, m.start()):
                            continue
                        key = (1, -m.start(), len(phrase))
                    else:
                        if not line.startswith(phrase + " ", m.start()):
                            continue
                        key = (0, m.start() + len(phrase), len(phrase))
                    if best is None or key > best[0]:
                        best = (key, slug)
            if best:
                return best[1]
        return None

    return by_name


def _load():
    with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "categories.csv"), encoding="utf-8", newline="") as f:
        rows = list(csv.DictReader(f))
    tags = [(r["category"], [t.split("/!") for t in r["off_tags"].split()]) for r in rows]
    return tags, make([(w, r["category"]) for r in rows for w in r["words"].split("|") if w])


_state = None


def category(tags, name):
    global _state
    _state = _state or _load()
    have = {t.removeprefix("en:") for t in tags}
    found = next((slug for slug, rules in _state[0] for t in rules if t[0] in have and not have.intersection(t[1:])), "grocery")
    return (_state[1](name) or found) if found in BROAD else found
