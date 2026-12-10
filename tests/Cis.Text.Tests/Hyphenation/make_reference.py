"""Writes where English words break, by pyphen (the hyphen library LibreOffice uses) as the independent oracle.

Run from the repository root after changing the patterns (the same hyph-en-us.tex Cis.Generators reads):

    python3 -I tests/Cis.Text.Tests/Hyphenation/make_reference.py <hyph-en-us.tex>

pyphen is given the patterns of the TeX file as a hyphen dictionary, with the file's hyphenmins (2 and 3). The words
are every 40th word of macOS's /usr/share/dict/words that is all lowercase letters, at least five long and not one
of the file's exceptions (pyphen has no list of exceptions; the tests check those on their own). Each line of
`en-us.txt` is a word and the word with its breaks marked by hyphens.
"""

import os
import re
import sys
import tempfile

import pyphen

HERE = os.path.dirname(os.path.abspath(__file__))


def block(text, name):
    start = text.index("\\" + name + "{")
    start = text.index("\n", start) + 1
    end = text.index("\n}", start)
    lines = [line.split("%", 1)[0] for line in text[start:end].split("\n")]
    return " ".join(lines).split()


def main():
    if len(sys.argv) != 2:
        sys.exit("usage: make_reference.py <hyph-en-us.tex>")
    with open(sys.argv[1], encoding="utf-8") as f:
        text = f.read()
    patterns = block(text, "patterns")
    exceptions = {word.replace("-", "") for word in block(text, "hyphenation")}
    if len(patterns) != 4938:
        sys.exit(f"{len(patterns)} patterns, not 4938")

    with tempfile.TemporaryDirectory() as folder:
        dictionary = os.path.join(folder, "hyph_en_US.dic")
        with open(dictionary, "w", encoding="utf-8") as f:
            f.write("UTF-8\n")
            f.write("\n".join(patterns) + "\n")
        hyphenator = pyphen.Pyphen(filename=dictionary, left=2, right=3)

        with open("/usr/share/dict/words", encoding="utf-8") as f:
            words = [w.strip() for w in f]
        words = [w for w in words if re.fullmatch("[a-z]{5,}", w) and w not in exceptions][::40]
        lines = [f"{word} {hyphenator.inserted(word)}" for word in words]

    with open(os.path.join(HERE, "en-us.txt"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    print(f"{len(lines)} words")


if __name__ == "__main__":
    main()
