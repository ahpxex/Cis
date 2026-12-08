"""Writes the shaping reference data Cis.Text's shaper is checked against, using HarfBuzz's hb-shape as the oracle.

Run from the repository root after changing a test font or the cases below:

    python3 -I tests/Cis.Text.Tests/Shaping/make_shaping_reference.py

hb-shape runs with HarfBuzz's own OpenType font functions and shaper (`--font-funcs=ot --shapers=ot`), never
CoreText. It reports clusters as character (code point) indices; this script turns them, and feature ranges, into
the UTF-16 offsets Cis uses.

Each case group is written as a header line:

    @ <font> script=<ISO 15924> direction=<ltr|rtl> language=<OpenType tag, bcp47:<BCP 47 tag>, or -> features=<list or -> \
      variations=<list or -> bot=<0|1> eot=<0|1> before=<escaped> after=<escaped> [drop=<tags>] [ptem=<size>]

(before and after escape spaces as well).

followed by one line per text: the text (UTF-16 code units outside printable ASCII, and # and @, which start comment and
header lines, escaped as \\uXXXX; a backslash as \\\\; a text of just -, which stands for an empty one, as \\u002D), a
tab, and the glyphs as `gid,cluster,x_advance,x_offset,y_offset,flags` separated by spaces. Features are
`tag=value` or `tag=value@start:end` (UTF-16 offsets). `drop` lists tables removed from the font, here and in the
test alike, to reach the fallbacks for fonts without them (positioning marks and spaces without GPOS, glyph classes
without GDEF). `ptem` is the size in points the text is set at (hb-shape's `--font-ptem`), which Apple's trak table
depends on. The file is gzipped deterministically.

Before writing, it builds the synthetic fonts and those of aat_fonts.py, variation_fonts.py, indic_fonts.py and
use_fonts.py, and
checks that each Apple table test group shapes differently without each table its `changes` names exactly when it
says the table changes the result (so a table HarfBuzz rejects or ignores can't pass for one it applies).

A second argument writes the data for other fonts instead: a JSON file listing case groups in the form of
LOCAL_EXAMPLE below. That is how fonts that can't be committed (the system's) are checked locally; see
ShapingReferenceTests.
"""

import gzip
import json
import os
import random
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
FONTS = os.path.join(HERE, "..", "..", "Cis.Testing", "Fonts")
HB_SHAPE = "hb-shape"

LATIN_WORDS = [
    "Hello, World!", "office affluent", "fi fl ffi ffl ff", "The quick brown fox jumps over the lazy dog.",
    "AVATAR Typography WAVE", "Tr Ty Te To LT", "1234567890", "1/2 3/4", "(a) [b] {c}", "naïve café résumé",
    "Ærøskøbing Œuvre straße", "\"quoted\" 'single' «guillemets»", "a­b", "a​b", "a‍b", "a‌b",
    "é", "äöü", "Å", "ñ Ñ", "ç", "ì́",
    "x́", "́abc", " em en thin hair narrow fig punct math",
    "a‑b", "a︀b", "é️", "", " ", "  double  spaces  ", "tab\tseparated",
]

# Marks: stacking and reordering by combining class, decomposition where the font lacks the precomposed character
# (Latin Extended Additional and Greek Extended aren't in the subset), the CGJ that blocks reordering, and spaces of
# every width (U+3000 and some others are missing, so their width falls back).
MARK_TEXT = [
    "x\u0301 X\u0301 q\u0323\u0307 a\u0310\u0308", "\u1EAD \u1EC7 \u1EDD", "Ti\u1EBFng Vi\u1EC7t", "\u1E69 \u1E0B\u0323",
    "a\u0301\u0323 a\u0323\u0301 a\u034F\u0323\u0301", "\u03AC \u1F00 \u1FB6 \u1FB7", "\u0439 \u0451 \u0419\u0301",
    "e\u0328\u0301 o\u031B\u0300 u\u031B\u0309", "\u0301abc \u0301", "a\u20DD b\u20E3 1\u20E3", "i\u0307 I\u0307 \u0130",
    "a\u0300\u0300\u0300\u0300\u0300\u0300", "a\u1DC0 b\u1AB0 c\u0362d", "\u25CC\u0301 \u00A0\u0301",
    "a\u2000b\u2001c\u2002d\u2003e\u2004f\u2005g\u2006h\u2007i\u2008j\u2009k\u200Al\u202Fm\u205Fn\u3000o\u1680p",
    "\u2002\u0301 x\u200D\u0301 x\u200C\u0301 x\u2060\u0301", "fi\u0301 \uFB01\u0301",
]

# For the synthetic font: every letter, the contexts its rules look for, ligatures with marks between their
# components, and marks stacked on bases, ligatures and each other.
SYNTHETIC_TEXT = [
    "abcdefghijklmnopqrstuvwxyz", "aab abc bcd cde ace bed", "eat bet tea net ten", "office affix fluffiest",
    "f\u0301i f\u0301f\u0301i fi\u0301 ffi\u0300\u0301\u0303", "xyz x\u0301yz xy\u0323z", "quiz wove zebra",
    "Wave AVATAR Type Yes", "nmnmuvw mnnuw", "a\u0301\u0300 e\u0303\u0301 o\u0323\u0323 i\u0301 u\u0323",
    "ab\u0301c a\u0301b", "abcdeabcde", "et tet e\u0301t", "noon onon", "g h gh hg gggg hhhh", "ff fff ffff",
    "f\u0301x\u0301 fx\u0301 f\u0301x x\u0301 fx\u0301\u0300 x\u0300\u0301 fx\u0323",
]

# Hebrew: points and dagesh (composed into presentation forms only for fonts without mark positioning), shin and sin
# dots, the patah/qamats + sheva/hiriq + meteg order HarfBuzz rearranges, cantillation, and punctuation.
HEBREW_TEXT = [
    "\u05E9\u05C1\u05B8\u05DC\u05D5\u05B9\u05DD", "\u05D1\u05BC\u05B0\u05E8\u05B5\u05D0\u05E9\u05C1\u05B4\u05D9\u05EA",
    "\u05D9\u05B4 \u05D0\u05B7 \u05D0\u05B8 \u05D5\u05B9 \u05F2\u05B7", "\u05D1\u05BF \u05DB\u05BF \u05E4\u05BF \u05E9\u05BC\u05C1 \u05E9\u05C2\u05BC",
    "\u05D0\u05BC \u05D1\u05BC \u05D7\u05BC \u05DE\u05BC \u05EA\u05BC \uFB2A\u05BC \uFB49\u05C2",
    "\u05D1\u05B7\u05B0\u05BD \u05D1\u05B8\u05B4\u05BD \u05D1\u05B7\u05B0\u05A5 \u05D1\u05B7\u05BD\u05B0",
    "\u05D1\u0591\u05B7 \u05D1\u05B7\u0591 \u05D0\u05BE\u05D1 \u05F3\u05F4 abc 123", "\u05D9\u05B4\u05E9\u05B0\u05C2\u05E8\u05B8\u05D0\u05B5\u05DC",
]

# Hangul: syllables the font has and lacks, jamo that compose (<L,V>, <L,V,T>, <LV,T>) and don't (old jamo, a T that
# doesn't combine), tone marks after a syllable and alone, and compatibility jamo.
HANGUL_TEXT = [
    "\uAC00\uAC01 \uD55C\uAD6D\uC5B4", "\u1100\u1161 \u1100\u1161\u11A8 \u1100\u1161\u11C2", "\uAC00\u11A8 \uAC00\u11C3 \uAC01\u11A8",
    "\u1113\u1176\u11C3 \u1100\u1176 \uA960\u1161 \u1100\uD7B0\uD7CB", "\uB098 \uB098\u11A8 \u1102\u1161",
    "\uAC00\u302E \u1100\u1161\u302F \u302E \uAC00\u302E\u302F", "\u3131\u314F \u1100 \u1161 \u11A8", "\u115F\u1160 \u1100\u1160",
]

# Arabic: joining across words, transparent marks and joiners; lam-alef and the other ligatures; marks in the order
# UAX #53 gives modifier marks; shadda with a vowel and the three-component ligatures fallback shaping makes; tatweel,
# digits, the signs that span numbers, Persian and Urdu letters, and Latin among it all.
ARABIC_TEXT = [
    "\u0628\u0633\u0645 \u0627\u0644\u0644\u0647 \u0627\u0644\u0631\u062D\u0645\u0646 \u0627\u0644\u0631\u062D\u064A\u0645",
    "\u0644\u0627 \u0644\u0623 \u0644\u0625 \u0644\u0622 \u0628\u0644\u0627 \u0644\u0627\u0645",
    "\u0628\u200D \u200D\u0628 \u0628\u200C\u0628 \u0644\u200D\u0627 \u0644\u200C\u0627 \u0628\u034F\u0628",
    "\u0628\u0651\u064E \u0627\u0654\u064E \u0627\u064F\u0654 \u0628\u0650\u0655 \u0647\u0670 \u0628\u06E8\u0651\u0654",
    "\u0628\u0651\u064C \u0628\u0651\u064E \u0628\u0651\u064F \u0628\u0651\u0650 \u0628\u064E\u0651 \u0628\u0651\u064B",
    "\u0644\u0645\u062D \u0644\u0645\u062D\u0628 \u0628\u0644\u0645\u062D \u0644\u0644\u0647 \u0628\u0645 \u0628\u0645\u0628 \u062A\u0645\u0631",
    "\u0628\u0640\u0628 \u0640\u0628\u0640 \u0661\u0662\u0663 123 \u0600\u0661\u0662 \u0601\u0661\u0662\u0663\u0664",
    "\u067E\u0686\u0698\u06AF \u06CC\u06A9\u06C1 \u06D2\u06BA \u06F4\u06F5",
    "\u0628\u0631 \u0628\u0631\u064E \u0646\u0646 \u0628\u0645\u0628 \u0644\u0622 \u06F4",
    "abc \u0628\u0627\u0628 def", "\u0628", "\u0627", "\u0621", "\u0628\u0628", "\u064E\u0628", "\u0628 \u0627\u0654\u0655",
]

# Syriac: alaph after the letters that choose its fin2, fin3 and med2 forms, dalath and rish, the abbreviation mark
# that stch stretches over a word, and vowels.
SYRIAC_TEXT = [
    "\u0710 \u0712\u0710 \u0715\u0710 \u072A\u0710 \u0718\u0710 \u0712\u0710\u0712 \u0715\u0710\u0712",
    "\u0722\u0718\u0717\u072A\u0710 \u0710\u0720\u0717\u0710 \u0712\u072B\u0721\u0710",
    "\u070F\u0712\u0713\u0714 \u070F\u0729\u0710 \u0712\u070F\u0712\u0712\u0712\u0712",
    "\u0712\u0730\u0710\u0733 \u0715\u0732\u072A\u0741 \u0710\u0308 \u0712\u0640\u0712",
    "\u0712\u0730\u0654 \u0710\u0732\u0654\u0308 \u0712\u0654\u0730\u0655",
]

# For the kern test fonts (aat_fonts.py): the pairs each subtable kerns, marks between them, the state machine's T
# and vowels (with a hyphen it steps back over), the glyphs it raises and drops across the line, and pairs none kerns.
# Thai: SARA AM after tone and above-base vowel marks (decomposed, its NIKHAHIT moved before them), alone and after a
# NIKHAHIT of its own, consonants with ascenders and with removable and strict descenders under marks of each kind,
# PHINTHU among the below vowels, and words.
THAI_TEXT = [
    "\u0E19\u0E49\u0E33", "\u0E14\u0E4B\u0E33", "\u0E01\u0E33", "\u0E1B\u0E31\u0E49\u0E33", "\u0E33", "\u0E01\u0E4D\u0E48\u0E33",
    "\u0E1B\u0E48 \u0E1B\u0E34\u0E49 \u0E1B\u0E31\u0E4C \u0E1F\u0E37\u0E48 \u0E1D\u0E4C",
    "\u0E0D\u0E38 \u0E10\u0E39 \u0E0E\u0E38 \u0E0F\u0E3A \u0E0D\u0E34\u0E49 \u0E01\u0E38\u0E48 \u0E01\u0E3A\u0E38",
    "\u0E01\u0E48 \u0E01\u0E34\u0E48 \u0E01\u0E47\u0E4C \u0E01\u0E4D\u0E4B", "\u0E2A\u0E27\u0E31\u0E2A\u0E14\u0E35\u0E04\u0E23\u0E31\u0E1A",
    "\u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22 \u0E51\u0E52\u0E53", "\u0E48\u0E33 \u0E38", "a\u0E33\u0E49",
]

# Lao: SARA AM after tone and above-base marks, alone, and words.
LAO_TEXT = [
    "\u0E99\u0EC9\u0EB3", "\u0E81\u0EB3", "\u0E81\u0EB1\u0EC9\u0EB3", "\u0EB3", "\u0E81\u0EBB\u0EC8\u0EB3",
    "\u0EAA\u0EB0\u0E9A\u0EB2\u0E8D\u0E94\u0EB5", "\u0EAB\u0EBC\u0EB2\u0EA7 \u0E81\u0EB8\u0EC8 \u0E9B\u0EB4\u0EC9",
]

# Khmer: COENG RO after the base and after other COENGs (moved to the start, what follows it taking cfar), pre-base
# and split vowels (decomposed into U+17C1 and themselves), broken syllables (given dotted circles), ROBAT, the
# Xgroup and Ygroup marks, joiners inside syllables, syllables longer than the 64 glyphs taken as one, and words.
KHMER_TEXT = [
    "\u1780\u17D2\u179A", "\u1784\u17D2\u179A\u17D2\u1782", "\u1784\u17D2\u1782\u17D2\u179A",
    "\u1780\u17D2\u1781\u17D2\u1782\u17D2\u179A", "\u1780\u17D2\u179A\u17C1 \u1780\u17D2\u179A\u17BE",
    "\u1780\u17C1 \u1780\u17BE \u1780\u17BF \u1780\u17C0 \u1780\u17C4 \u1780\u17C5 \u1780\u17C2\u17C6",
    "\u17C1 \u17D2\u1780 \u17B6\u17C6 \u17C7\u17C7 \u17CC\u17D2\u1780", "\u17BE",
    "\u1780\u17CC \u1780\u200D\u17CC \u1780\u17C6 \u1780\u17C7 \u1780\u17B7\u17C6\u17C7 \u1780\u17D2\u1781\u17C9",
    "\u1780\u200C\u17D2\u1781 \u1780\u17D2\u200D\u1781 \u1780\u200C\u17B7 \u1780\u17D2\u17A2",
    "\u1780" + "\u17C7" * 70, "\u1780" + "\u17D2\u1781" * 40 + "\u17C1",
    "\u1797\u17B6\u179F\u17B6\u1781\u17D2\u1798\u17C2\u179A \u179F\u17BD\u179F\u17D2\u178F\u17B8",
    "\u1780\u1798\u17D2\u1796\u17BB\u1787\u17B6 \u17E1\u17E2\u17E3 \u17D4 \u25CC\u17C1 \u00A0\u17B7",
]

# Myanmar: kinzi (moved after the base), the medial RA and pre-base vowels (moved before it, in their order, each
# with its variation selector), below vowels and the marks after them, the other medials, stacked consonants, broken
# syllables, placeholders, joiners, Shan, and words.
MYANMAR_TEXT = [
    "\u1004\u103A\u1039\u1000 \u1004\u103A\u1039\u1000\u103C\u1031", "\u1000\u103C \u1000\u1031 \u1000\u103C\u1031\u102C\u103A",
    "\u1000\u1031\u1031 \u1000\u1031\uFE00\u1031 \u1000\u103C\u1031\u1031\u102D", "\u1000\uFE00 \u1000\u1031\uFE00",
    "\u1000\u102F\u1036 \u1000\u102F\u1037 \u1000\u102F\u102D\u1037 \u1000\u1030\u1036\u1038",
    "\u1019\u1039\u1018 \u1000\u103B\u103D\u103E \u1000\u103E\u102F", "\u1031 \u103C\u1000 \u102D\u102F \u1039\u1000",
    "\u2022\u1031 \u00A0\u102D \u25CC\u103C \u104E\u1031", "\u1000\u200C\u103A \u1000\u200D\u1031 \u1000\u103A\u200D",
    "\u1075\u1087 \u1075\u1082\u1062\u1089 \u101B\u103A\u1039\u1000",
    "\u1019\u103C\u1014\u103A\u1019\u102C \u1019\u1004\u103A\u1039\u1002\u101C\u102C\u1015\u102B",
    "\u1041\u1042\u1043\u104A\u104B", "\u1000" + "\u1036" * 70,
]

# The Indic scripts. Devanagari: left matras (moved past half forms, back to the base after a halant and ZWNJ but not
# ZWJ, a halant after one staying), the reph (and none of a Ra without another consonant, before a ZWJ or with only a sign after it), the eyelash
# Ra, nuktas and RRA (which doesn't decompose), syllable modifiers and vedic signs, broken syllables, vowel sequences
# broken with a dotted circle (the three-character one too), syllables longer than the 64 glyphs taken as one, words.
DEVANAGARI_TEXT = [
    "\u0915\u093F \u0915\u094D\u0937\u093F \u0938\u094D\u0924\u094D\u0930\u0940 \u0915\u093F\u093F",
    "\u0930\u094D\u0915 \u0930\u094D\u0915\u093F \u0930\u094D\u0915\u0947 \u0930\u094D\u0915\u0902 \u0927\u0930\u094D\u092E",
    "\u0930\u094D \u0930\u094D\u200D \u0930\u094D\u200C\u0915 \u0930\u094D\u200D\u0915 \u0930\u200D\u094D\u0915",
    "\u0924\u094D\u0930\u094D\u0915 \u0924\u094D\u0930\u094D\u200D\u0915 \u091F\u094D\u0930\u094D \u0926\u094D\u0930",
    "\u091F\u094D\u200C\u092F\u093F \u091F\u094D\u200D\u092F\u093F \u0915\u094D\u200D \u0915\u200D\u094D\u0937",
    "\u092B\u093F\u094D \u0930\u094D\u0915\u094B\u094D \u0915\u094D\u0915\u094D \u0938\u094D\u200C",
    "\u0915\u093C \u0931 \u0930\u093C \u0929 \u095B\u093F \u0915\u093C\u094D\u0937",
    "\u0915\u0901 \u0915\u093E\u0902 \u0915\u0903 \u0915\u0951 \u0915\u093F\u0902 \u0930\u094D\u0915\u0951",
    "\u0930\u094D\u0902 \u0930\u094D\u0903 \u094D\u0915\u093F",
    "\u093F \u094D\u0915 \u0905\u093E \u0905\u0945 \u0906\u0947 \u0930\u094D\u0907 \u25CC\u093F \u00A0\u093F",
    "\u0939\u093F\u0928\u094D\u0926\u0940 \u0926\u0947\u0935\u0928\u093E\u0917\u0930\u0940 \u0915\u094D\u0937\u0924\u094D\u0930\u093F\u092F",
    "\u0967\u0968\u0969 \u0964 \u0915\u0964", "\u0915" + "\u094D\u0915" * 40 + "\u093F", "\u0915" + "\u0901" * 70,
]

# Bengali: the reph after the below-base forms, Ya-phalaa (Ra, halant, Ya; with a ZWJ before or after the halant), a
# post-base form before a below-base one (the base), below-base forms before the base, split matras (decomposed, and
# not composed again), RRA and RHA (which don't decompose) and YYA (composed from YA and NUKTA), left matras at the
# start of a word (taking init) and after a letter, KHANDA TA, broken syllables, vowel sequences, conjuncts, words.
BENGALI_TEXT = [
    "\u09B0\u09CD\u0995 \u09B0\u09CD\u0995\u09BF \u09B0\u09CD\u0995\u09CD\u09AF \u09B0\u09CD\u09AF \u0995\u09CD\u09AF",
    "\u09B0\u200D\u09CD\u09AF \u09B0\u09CD\u200D\u09AF \u09B0\u09CD\u200C\u0995",
    "\u0995\u09CB \u0995\u09CC \u0995\u09C7\u09BE \u0995\u09C7\u09D7 \u09B0\u09CD\u0995\u09CB",
    "\u09DC \u09DD \u09DF \u09AF\u09BC \u09A1\u09BC \u09A2\u09BC\u09BF",
    "\u0995\u09BF \u0995\u09C7 \u0995\u09BF\u0995\u09BF \u0986\u0995\u09C8 x\u0995\u09BF \u200C\u0995\u09BF",
    "\u09CE \u09BF \u09CD\u0995 \u0985\u09BE \u098B\u09C3 \u098C\u09E2",
    "\u0995\u09CD\u09B7 \u099C\u09CD\u099E \u09B8\u09CD\u09A4\u09CD\u09B0 \u0995\u09CD\u09B0 \u09AA\u09CD\u09B0\u09C7",
    "\u09AC\u09BE\u0982\u09B2\u09BE \u09AD\u09BE\u09B7\u09BE \u0986\u09AE\u09BE\u09B0 \u09B8\u09CB\u09A8\u09BE\u09B0",
    "\u0995\u0981 \u0995\u0982 \u0995\u0983 \u09E6\u09E7 \u09F3 \u0995\u09CD\u200D",
    "\u0995\u09CD\u09AF\u09CD\u09B0 \u0995\u09CD\u09B0\u09CD\u0995 \u09AA\u09CD\u09B0\u09CD\u09A4",
]

# Gurmukhi: subjoined and post-base forms (a post-base form before a below-base one is the base), the reph's place
# (before the below-base forms), BINDI before the matra II, ADDAK and TIPPI, nuktas (LLA and SHA, excluded from
# composition), broken syllables, vowel sequences, words.
GURMUKHI_TEXT = [
    "\u0A15\u0A3F \u0A15\u0A4D\u0A30 \u0A15\u0A4D\u0A35 \u0A15\u0A4D\u0A2F \u0A15\u0A4D\u0A39 \u0A15\u0A4D\u0A30\u0A3F",
    "\u0A30\u0A4D\u0A15 \u0A30\u0A4D\u0A15\u0A3F", "\u0A71\u0A15 \u0A15\u0A70 \u0A15\u0A71\u0A47 \u0A15\u0A51",
    "\u0A15\u0A02\u0A40 \u0A15\u0A4D\u0A2F\u0A02\u0A40 \u0A15\u0A4D\u0A2F\u0A4D\u0A30",
    "\u0A5B \u0A15\u0A3C \u0A33 \u0A36 \u0A32\u0A3C",
    "\u0A3F \u0A4D \u0A05\u0A3E \u0A72\u0A3F \u0A73\u0A41 \u0A73\u0A4B",
    "\u0A2A\u0A70\u0A1C\u0A3E\u0A2C\u0A40 \u0A17\u0A41\u0A30\u0A2E\u0A41\u0A16\u0A40",
]

# Oriya: the reph after the main consonant, split matras, conjuncts and post-base forms, broken syllables, vowel
# sequences, words.
ORIYA_TEXT = [
    "\u0B30\u0B4D\u0B15 \u0B30\u0B4D\u0B15\u0B3F \u0B30\u0B4D\u0B15\u0B4D\u0B5F \u0B30\u0B4D\u0B15\u0B4D\u0B30",
    "\u0B15\u0B48 \u0B15\u0B4B \u0B15\u0B4C \u0B15\u0B47\u0B3E \u0B15\u0B47\u0B57 \u0B15\u0B47\u0B56",
    "\u0B15\u0B4D\u0B37 \u0B15\u0B4D\u0B30 \u0B15\u0B4D\u0B5F \u0B38\u0B4D\u0B24\u0B4D\u0B30 \u0B15\u0B4D\u0B30\u0B47",
    "\u0B47 \u0B4D\u0B15 \u0B05\u0B3E \u0B0F\u0B57 \u0B13\u0B57",
    "\u0B13\u0B21\u0B3C\u0B3F\u0B06 \u0B2D\u0B3E\u0B37\u0B3E",
]

# Tamil: split matras (AU, which doesn't decompose), left matras (which go after what 'half' formed), conjuncts, SHRI,
# the reph's place after the post-base forms, broken syllables, vowel sequences, words.
TAMIL_TEXT = [
    "\u0B95\u0BCA \u0B95\u0BCB \u0B95\u0BCC \u0B95\u0BC6\u0BBE \u0B94 \u0B92\u0BD7",
    "\u0B95\u0BCD\u0BB7 \u0BB8\u0BCD\u0BB0\u0BC0 \u0B95\u0BCD\u0B95\u0BC8 \u0B95\u0BCD\u0BB7\u0BC6 \u0B9F\u0BBF \u0B9F\u0BC0",
    "\u0BB0\u0BCD\u0B95 \u0BB0\u0BCD\u0B95\u0BC6", "\u0BC6 \u0BCD \u0B85\u0BC6 \u0B92\u0BCC",
    "\u0BA4\u0BAE\u0BBF\u0BB4\u0BCD \u0BA8\u0BC6\u0BB1\u0BCD\u0BB1\u0BBF \u0BB8\u0BCD\u0BB0\u0BC0\u0BB2",
]

# Telugu: the reph written explicitly (Ra, halant, ZWJ) and not, and moved after a halant and joiner before the base,
# below-base forms after the base only, the split matra AI, broken syllables, vowel sequences, words.
TELUGU_TEXT = [
    "\u0C30\u0C4D\u0C15 \u0C30\u0C4D\u200D\u0C15 \u0C30\u0C4D\u200D\u0C15\u0C3F \u0C30\u0C4D\u200D",
    "\u0C30\u0C4D\u200D\u0C15\u0C4D\u200D\u0C15 \u0C30\u0C4D\u200D\u0C15\u0C4D\u0C15",
    "\u0C15\u0C4D\u0C15 \u0C15\u0C4D\u0C37 \u0C38\u0C4D\u0C24\u0C4D\u0C30 \u0C15\u0C4D\u0C30\u0C41 \u0C15\u0C4D\u0C15\u0C4D",
    "\u0C15\u0C48 \u0C15\u0C46\u0C56 \u0C15\u0C3F\u0C55", "\u0C3F \u0C4D \u0C12\u0C55 \u0C12\u0C4C \u0C06\u0C46",
    "\u0C24\u0C46\u0C32\u0C41\u0C17\u0C41 \u0C2D\u0C3E\u0C37",
]

# Kannada: Ra, halant, ZWJ (taken as Ra, ZWJ, halant), the reph after the post-base forms (or after a halant and joiner
# before the base), below-base forms after the base only, split matras, two halants in a row, broken syllables, vowel
# sequences, words.
KANNADA_TEXT = [
    "\u0CB0\u0CCD\u0C95 \u0CB0\u0CCD\u200D\u0C95 \u0CB0\u200D\u0CCD\u0C95 \u0CB0\u0CCD\u0C95\u0CBF",
    "\u0CB0\u0CCD\u0C95\u0CCD\u200D\u0C95 \u0CB0\u0CCD\u0C95\u0CCD\u0C95",
    "\u0C95\u0CC0 \u0C95\u0CC7 \u0C95\u0CC8 \u0C95\u0CCA \u0C95\u0CCB \u0C95\u0CBF\u0CD5 \u0C95\u0CC6\u0CC2",
    "\u0C9A\u0CCD\u0C9A\u0CCD \u0C95\u0CCD\u0C95\u0CCD\u0C95 \u0C95\u0CCD\u0CB7 \u0C95\u0CCD\u0CB0\u0CC6",
    "\u0CBF \u0CCD \u0C89\u0CBE \u0C8B\u0CBE \u0C92\u0CCC",
    "\u0C95\u0CA8\u0CCD\u0CA8\u0CA1 \u0CAD\u0CBE\u0CB7\u0CC6",
]

# Malayalam: DOT REPH (a broken syllable of its own gets its dotted circle after it), the pre-base-reordering Ra,
# split matras, chillus, below-base forms that didn't form, broken syllables, vowel sequences, words.
MALAYALAM_TEXT = [
    "\u0D4E\u0D15 \u0D4E\u0D15\u0D4D\u0D15 \u0D4E\u0D15\u0D3F \u0D4E \u0D4E\u0D4E",
    "\u0D15\u0D4D\u0D30 \u0D15\u0D4D\u0D30\u0D46 \u0D15\u0D4D\u0D30\u0D3F \u0D2A\u0D4D\u0D30\u0D47 \u0D15\u0D4D\u200D\u0D30",
    "\u0D15\u0D4A \u0D15\u0D4B \u0D15\u0D4C \u0D15\u0D46\u0D57 \u0D30\u0D4D\u0D15",
    "\u0D7A \u0D7B \u0D7C \u0D28\u0D4D\u200D \u0D15\u0D4D\u0D15 \u0D15\u0D4D\u0D37 \u0D2F\u0D4D\u0D2F",
    "\u0D15\u0D4D\u0D32 \u0D2A\u0D4D\u0D32 \u0D15\u0D4D\u0D35 \u0D15\u0D4D\u0D32\u0D46 \u0D38\u0D4D\u0D31\u0D4D\u0D31",
    "\u0D3F \u0D4D \u0D07\u0D57 \u0D12\u0D3E \u0D0E\u0D46",
    "\u0D2E\u0D32\u0D2F\u0D3E\u0D33\u0D02 \u0D15\u0D47\u0D30\u0D33\u0D02",
]

# The Universal Shaping Engine. Newa: pre-base vowels moved to the start of the syllable, the reph (Ra and virama, with a
# ZWJ and a ZWNJ after them, alone), moved before the first glyph after the base, half and post-base forms, signs,
# broken syllables, words, digits and dandas, a syllable longer than 64 glyphs.
NEWA_TEXT = [
    "\U0001140E\U00011436 \U0001140E\U00011442\U00011432\U00011436 \U00011433\U00011442\U0001141F\U00011442\U0001142C\U00011437",
    "\U0001142C\U00011442\U0001140E \U0001142C\U00011442\U0001140E\U00011436 \U0001142C\U00011442\U0001140E\U0001143E \U0001142C\U00011442\U0001140E\U00011444 \U00011422\U0001142C\U00011442\U00011429",
    "\U0001142C\U00011442 \U0001142C\U00011442‍\U0001140E \U0001142C\U00011442‌\U0001140E \U0001140E\U00011442‍\U00011432 \U0001140E\U00011442‌\U00011432",
    "\U0001140E\U00011442\U0001142B \U00011425\U00011442\U0001142C\U00011436 \U0001140E\U00011442\U0001142C \U00011433\U00011442\U00011430 \U0001142C\U00011442\U0001141F\U00011442\U00011430\U00011436",
    "\U0001140E\U00011443 \U0001140E\U00011435\U00011444 \U0001140E\U00011445 \U0001140E\U00011446\U00011436 \U0001142C\U00011442\U00011444 \U0001140E\U00011438\U00011440",
    "\U00011436 \U00011442\U0001140E \U00011400\U00011435 ◌\U00011436  \U00011436 \U00011444\U00011444",
    "\U00011423\U0001143E\U00011425\U00011435\U0001142E \U00011428\U00011435\U00011432\U00011435",
    "\U00011451\U00011452\U00011453 \U0001144B \U0001140E\U0001144C", "\U0001140E" + "\U00011442\U0001140E" * 40 + "\U00011436",
]

# Sinhala: the conjuncts a ZWJ makes (yansaya, rakaransaya, repaya, touching letters) and the explicit al-lakuna, the
# kombuva and the split vowels with it, written whole and in pieces (which stay in pieces), after conjuncts, the
# other vowel signs, broken syllables, vowel sequences broken with a dotted circle, words, Sinhala Lith digits.
SINHALA_TEXT = [
    "ඥ ක්‍ය ක්‍ර ර්‍ක ක‍්ක ක්ක",
    "කෙ කේ කෛ කො කෝ කෞ",
    "කේ කො කෝ කෞ",
    "ක්‍රෙ ක්‍යේ ර්‍කෙ ක්කෙ",
    "කං කඃ කි කී කු කූ කෘ රු",
    "ෙ ් ාං ◌ෙ  ්",
    "අා උෟ ඍෘ එ් ඔෟ",
    "සිංහල ශ්‍රී ලංකා",
    "෧෨ ෴", "ක" + "්ක" * 40 + "ෙ",
]

# Mongolian, which the Universal Shaping Engine joins as Arabic: words, a letter alone and joined, free variation
# selectors (which take the form of the letter before them), the vowel separator, NNBSP (whose suffix joins), the
# joiners, Todo, Sibe, Manchu and Ali Gali letters, digits and punctuation.
MONGOLIAN_TEXT = [
    "ᠮᠣᠩᠭᠣᠯ ᠪᠢᠴᠢᠭ",
    "ᠠ ᠠᠠ ᠠᠠᠠ ᠨᠠ ᠠᠨ ᠠᠨᠠ",
    "ᠠ᠋ ᠠ᠋ᠠ ᠭ᠌ᠠ ᠨ᠋ᠠ᠍ ᠠᠠ᠏",
    "ᠠ᠎ᠠ ᠨᠠ᠎ᠠ ᠠ ᠠᠠ ᠮᠠ‍ ᠠ‌ᠠ ‍ᠠ‍",
    "ᡗᡃ ᡣᠠ ᡶᠠ ᢇᢂ ᠠᢩ",
    "᠑᠒ ᠀ᠠ ᠂ ᠃ ᠠ᠆ᠠ",
]

KERN_TEXT = [
    "AVA VAV", "Tote To Yo. LT LV", "P, P. K, Ka", "avav ff", "Wa, We. Wx", "T\u0301o A\u0301V a\u0323v",
    "T-o Te-a", "TTo", "T\u0301o V\u0323", "abcd bcd", "ab\u0301cdx a\u0301b\u0323c", "Tea Toe Tab", "r, r. ro", "x", "",
]

# For the kerx test fonts: each subtable's pairs (Y and Q and F reach the overflowing and cut lookup values), the
# vowel machine with its reset, the backwards machine, the glyphs raised across the line, marks the anchor subtables
# attach (one after a comma that fails to become the mark), what the kern table would kern, and pairs mirrored.
KERX_TEXT = [
    "AVA VAV", "Tote To Tea Te-a Tx", "Wa We Wo Yo", "Ya Y. Pa P. Po", "Ka Ko Xa Xo Qa Za Yx", "Fa Fo La Lo F, L,",
    "a\u0300 a\u0323 a\u0301 o\u0301", "a,\u0300 b\u0300\u0323", "A\u0300 A\u0323 a A\u0300", "i\u0323 i\u0300\u0323",
    "bcd abcde", "T\u0301o b\u0301c", "xy AV", "\u0323A \u0300a", "x", "",
    # The same pairs mirrored, for right-to-left runs, whose glyphs are kerned in visual order.
    "oT eT aW aY .Y aK oK oF ,F aL eToT dcb",
]

# For the morx and mort test fonts (aat_fonts.py): each subtable's state machine (rearranging p..q, r and v
# stretches, substituting f..g and a marked h at the end, forming ligatures of x y z, x y and s t u with marks
# between, inserting around m..n, n, i and k, and endlessly at Z and R), the features' glyphs (a to e, o, j, n), the directions W..L and K..E
# run in, and texts with and without the glyphs that start each subtable, under four glyphs (where HarfBuzz looks
# for them glyph by glyph) and over (where it keeps a set of the text's glyphs).
MORX_TEXT = [
    "pabq pabcdr pr pabcdv qab", "fg fxg hx hfg fh g", "h", "xyz x\u0301yz xy. xy x stu xxyz", "mn m n mxn i k m",
    "abcde onj", "LW WL KE EK ik", "ab", "abc", "abcd", "abcde", "mab", "aaaam", "x\u0301y\u0323 b",
    "pq\u0301 st\u0300u", "kk", "Z", "aZ", "R", "fg", "x yz", "xy", "pawbcq", "ea", "sttu", "tu", "gyy", "y", "gRy", "",
]

LANGUAGE_TEXT = ["Şş Ţţ Șș Țț", "l·l L·L ŀl", "Ņņ Ļļ Ķķ", "ga ɡ ɑ", "fi ffi"]

CJK_TEXT = ["汉字排版测试", "中文日本語한국어", "「永国体」，。、", "汉字 ABC 123", "日本語のテキスト", "한국어"]


def _cases():
    sans = "SourceSans3-Subset.otf"
    noto = "NotoSans-VF-Subset.ttf"
    cjk = "NotoSansCJKsc-Subset.otf"
    cjk_vf = "NotoSansCJKsc-VF-Subset.otf"
    emoji = "NotoColorEmoji-Subset.ttf"
    cases = []
    for font in (sans, noto):
        cases.append(dict(font=font, texts=LATIN_WORDS))
        cases.append(dict(font=font, texts=LATIN_WORDS, direction="rtl"))
        cases.append(dict(font=font, texts=LATIN_WORDS, bot=True, eot=True))
        cases.append(dict(font=font, texts=["fi", "ff", "1/2"], before="o", after="i"))
        for features in ["smcp", "c2sc,smcp", "-liga", "-kern", "onum,pnum", "frac", "aalt=2", "salt", "ss01",
                         "ss04", "case", "sups", "subs", "ordn", "zero", "liga=0,kern=0", "smcp[1:3]", "liga[0:2]=0",
                         "aalt[2:4]=3", "dlig", "rand"]:
            cases.append(dict(font=font, features=features, texts=LATIN_WORDS[:12]))
        cases.append(dict(font=font, script="Cyrl", texts=["abc", "Hello"]))
        cases.append(dict(font=font, script="Zyyy", texts=["1/2 (x)", "...", "a b c"]))
        cases.append(dict(font=font, language="TRK", texts=["fi fl ijk İi", "office"]))
        cases.append(dict(font=font, language="NLD", texts=["IJ ij fijn"]))
        cases.append(dict(font=font, script="Grek", texts=["abc"]))
    for location in [{"wght": 900}, {"wght": 100, "wdth": 62.5}, {"wght": 550, "wdth": 80}, {"wght": 367}]:
        cases.append(dict(font=noto, variations=location, texts=LATIN_WORDS))
        cases.append(dict(font=noto, variations=location, features="smcp,onum", texts=LATIN_WORDS[:10]))
    for font in (cjk, cjk_vf):
        for language in [None, "JAN", "KOR", "ZHT", "ZHH", "ZHS"]:
            for script in ["Hani", "Kana", "Hang", "Latn"]:
                cases.append(dict(font=font, script=script, language=language, texts=CJK_TEXT))
        for features in ["palt", "halt", "fwid", "hwid", "pwid", "dlig", "aalt=2", "-kern", "kern,palt[0:3]"]:
            cases.append(dict(font=font, script="Hani", features=features, texts=CJK_TEXT + LATIN_WORDS[:6]))
        cases.append(dict(font=font, script="Hani", direction="rtl", texts=CJK_TEXT))
    # BCP 47 tags, given to HarfBuzz as they are and mapped to language systems as it maps them (LanguageTags): for
    # Macao, ZHTM before ZHH, of which the font has only ZHH; an extended language subtag; a private-use system; and
    # languages the font has no system for.
    for bcp47 in ["ja", "ko", "zh", "zh-Hant", "zh-TW", "zh-HK", "zh-Hant-HK", "zh-MO", "zh-Hans-TW", "yue", "zh-yue",
                  "ja-JP-x-hbotKOR", "x-hbot-5a484820", "en", "und", "JA_jp"]:
        cases.append(dict(font=cjk, script="Hani", bcp47=bcp47, texts=CJK_TEXT))
    for bcp47 in ["ro", "mo", "ro-MD", "ca", "mh", "nv", "en-fonipa", "und-fonnapa", "x-hbotROM", "tr"]:
        cases.append(dict(font="NotoSans-Subset.ttf", bcp47=bcp47, texts=LANGUAGE_TEXT))
    for bcp47 in ["sr", "mk", "sr-Cyrl-RS", "ru"]:
        cases.append(dict(font="NotoSans-Subset.ttf", script="Cyrl", bcp47=bcp47, texts=["бгдпт", "БГДПТ ѓќ"]))
    for location in [{"wght": 400}, {"wght": 900}, {"wght": 550}]:
        cases.append(dict(font=cjk_vf, script="Hani", variations=location, texts=CJK_TEXT + LATIN_WORDS[:6]))
        cases.append(dict(font=cjk_vf, script="Hani", variations=location, features="palt", texts=CJK_TEXT))
    emoji_texts = ["😀👍🏽❤️🎉🌈🔥✨", "👍🏽", "❤️", "❤︎", "👍‍🔥", "a😀b", "✨✨"]
    cases.append(dict(font=emoji, script="Zyyy", texts=emoji_texts))
    cases.append(dict(font=emoji, script="Zyyy", direction="rtl", texts=emoji_texts))
    marks = "NotoSans-Subset.ttf"
    for drop in (None, ["GPOS"], ["GPOS", "GDEF"], ["GSUB", "GPOS", "GDEF"]):
        for direction in ("ltr", "rtl"):
            case = dict(font=marks, direction=direction, texts=MARK_TEXT + LATIN_WORDS)
            if drop:
                case["drop"] = drop
            cases.append(case)
    for drop in (["GPOS"], ["GPOS", "GDEF"]):
        cases.append(dict(font=sans, drop=drop, texts=LATIN_WORDS))
        cases.append(dict(font=noto, drop=drop, variations={"wght": 700}, texts=LATIN_WORDS))
    cases.append(dict(font=marks, script="Grek", texts=MARK_TEXT[5:6] + ["\u03B1\u0301\u0345 \u03C9\u0342\u0345"]))
    cases.append(dict(font=marks, script="Cyrl", texts=MARK_TEXT[6:7] + ["\u0430\u0483 \u0436\u0488"]))
    for features in [None, "ss01", "ss02", "ss03", "ss03=2", "ss03=3", "ss03=4", "ss04", "ss05", "ss06", "ss07", "ss08",
                     "ss09", "ss10", "ss11", "ss12", "ss13", "ss14", "ss15", "ss16", "ss17", "ss18", "ss19", "ss20",
                     "ss21", "ss22", "ss23", "ss04,ss14,ss15", "ss01,ss05,ss09", "ss12[2:8]", "-rand,-kern,-mark",
                     "ss04[0:3],ss14", "ss24", "ss24,ss14", "ss24,ss14,-mark"]:
        case = dict(font=SYNTHETIC, texts=SYNTHETIC_TEXT)
        if features:
            case["features"] = features
        cases.append(case)
    cases.append(dict(font=SYNTHETIC, features="ss25", texts=SYNTHETIC_TEXT + ["ms mms sms mmmms"]))
    for features in ["ss04,ss12,ss14", "ss09,ss16"]:
        cases.append(dict(font=SYNTHETIC, direction="rtl", features=features, texts=SYNTHETIC_TEXT))
        cases.append(dict(font=SYNTHETIC, drop=["GDEF"], features=features, texts=SYNTHETIC_TEXT))
    hebrew = "NotoSansHebrew-Subset.ttf"
    for drop in (None, ["GPOS"], ["GPOS", "GDEF"]):
        case = dict(font=hebrew, script="Hebr", direction="rtl", texts=HEBREW_TEXT)
        if drop:
            case["drop"] = drop
        cases.append(case)
    cases.append(dict(font=hebrew, script="Hebr", direction="ltr", texts=HEBREW_TEXT))
    cases.append(dict(font=hebrew, script="Hebr", direction="rtl", features="-mark,dlig", texts=HEBREW_TEXT))
    cases.append(dict(font=marks, script="Hebr", direction="rtl", texts=HEBREW_TEXT[:3]))
    korean = "NotoSansKR-Subset.ttf"
    for font in (korean, cjk):
        cases.append(dict(font=font, script="Hang", texts=HANGUL_TEXT))
    cases.append(dict(font=korean, script="Hang", direction="rtl", texts=HANGUL_TEXT))
    cases.append(dict(font=korean, script="Hang", features="-ljmo,calt", texts=HANGUL_TEXT))
    cases.append(dict(font=korean, script="Hang", drop=["GSUB"], texts=HANGUL_TEXT))
    cases.append(dict(font=korean, script="Hang", language="KOR", texts=HANGUL_TEXT))
    arabic = "NotoSansArabic-Subset.ttf"
    syriac = "NotoSansSyriac-Subset.ttf"
    for drop in (None, ["GSUB"], ["GSUB", "GDEF"], ["GSUB", "GPOS", "GDEF"], ["GPOS"]):
        case = dict(font=arabic, script="Arab", direction="rtl", texts=ARABIC_TEXT)
        if drop:
            case["drop"] = drop
        cases.append(case)
    cases.append(dict(font=arabic, script="Arab", direction="ltr", texts=ARABIC_TEXT))
    cases.append(dict(font=arabic, script="Arab", direction="rtl", bot=True, eot=True, texts=ARABIC_TEXT))
    for before, after in (("\u0628", "\u0628"), ("\u0628\u064E", "\u064E\u0627"), ("\u0627", " "), ("\u200D", "\u200D")):
        for drop in (None, ["GSUB"]):
            case = dict(font=arabic, script="Arab", direction="rtl", before=before, after=after,
                        texts=["\u0628", "\u0644", "\u0627", "\u0628\u0628", "\u064E", "\u0640"])
            if drop:
                case["drop"] = drop
            cases.append(case)
    for features in ["-rlig", "-liga", "-init,-medi", "-fina", "dlig", "-ccmp", "rlig[0:3]=0", "-isol,-fina,-medi,-init"]:
        cases.append(dict(font=arabic, script="Arab", direction="rtl", features=features, texts=ARABIC_TEXT))
        cases.append(dict(font=arabic, script="Arab", direction="rtl", features=features, drop=["GSUB"], texts=ARABIC_TEXT))
    for language in ("URD", "FAR", "SND"):
        cases.append(dict(font=arabic, script="Arab", direction="rtl", language=language, texts=ARABIC_TEXT))
    for font in (SYNTHETIC_ARABIC, marks):
        for language in (None, "URD"):
            cases.append(dict(font=font, script="Arab", direction="rtl", language=language, texts=ARABIC_TEXT))
    cases.append(dict(font=SYNTHETIC_ARABIC, script="Arab", direction="ltr", texts=ARABIC_TEXT[6:7]))
    cases.append(dict(font=SYNTHETIC_ARABIC, script="Arab", direction="rtl", drop=["GPOS"], texts=ARABIC_TEXT))
    for drop in (None, ["GSUB"], ["GPOS", "GDEF"]):
        case = dict(font=syriac, script="Syrc", direction="rtl", texts=SYRIAC_TEXT)
        if drop:
            case["drop"] = drop
        cases.append(case)
    cases.append(dict(font=syriac, script="Syrc", direction="rtl", features="-stch", texts=SYRIAC_TEXT))
    cases.append(dict(font=syriac, script="Syrc", direction="ltr", texts=SYRIAC_TEXT))
    cases.append(dict(font=syriac, script="Arab", direction="rtl", texts=SYRIAC_TEXT))
    cases.append(dict(font=marks, script="Syrc", direction="rtl", texts=SYRIAC_TEXT))
    # Syriac takes the Arabic shaper only when GSUB has a script for it other than DFLT, or has none at all.
    cases.append(dict(font=SYNTHETIC_ARABIC, script="Syrc", direction="rtl", texts=ARABIC_TEXT))
    thai = "NotoSansThai-Subset.ttf"
    lao = "NotoSansLao-Subset.ttf"
    for drop in (None, ["GPOS"], ["GSUB"], ["GSUB", "GPOS", "GDEF"]):
        case = dict(font=thai, script="Thai", texts=THAI_TEXT)
        if drop:
            case["drop"] = drop
        cases.append(case)
        cases.append(dict(case, font=lao, script="Laoo", texts=LAO_TEXT))
    cases.append(dict(font=thai, script="Thai", direction="rtl", texts=THAI_TEXT))
    cases.append(dict(font=thai, script="Thai", features="-ccmp,-mark", texts=THAI_TEXT))
    # Without a Thai script in GSUB, marks take the private-use glyphs the font has, Windows' before the Mac's; Lao never.
    for drop in (None, ["GPOS"]):
        case = dict(font=THAI_PUA, script="Thai", texts=THAI_TEXT)
        if drop:
            case["drop"] = drop
        cases.append(case)
    cases.append(dict(font=THAI_PUA, script="Laoo", texts=THAI_TEXT))
    cases.append(dict(font=marks, script="Thai", texts=THAI_TEXT[:6]))
    for drop in (None, ["GPOS"], ["GSUB"], ["GSUB", "GPOS", "GDEF"]):
        case = dict(font=KHMER, script="Khmr", texts=KHMER_TEXT)
        if drop:
            case["drop"] = drop
        cases.append(case)
    cases.append(dict(font=KHMER, script="Khmr", direction="rtl", texts=KHMER_TEXT))
    cases.append(dict(font=KHMER, script="Khmr", features="-pref,-blwf,liga,clig=0", texts=KHMER_TEXT))
    # The shaper inserts the dotted circles of a font without Khmer, and a script that isn't Khmer gets none.
    cases.append(dict(font=marks, script="Khmr", texts=KHMER_TEXT))
    cases.append(dict(font=KHMER, script="Latn", texts=KHMER_TEXT))
    # Without GSUB, the Myanmar shaper still runs (and inserts dotted circles); with a GSUB for no Myanmar script, the
    # default shaper does.
    for drop in (None, ["GPOS"], ["GSUB"], ["GSUB", "GPOS", "GDEF"]):
        case = dict(font=MYANMAR, script="Mymr", texts=MYANMAR_TEXT)
        if drop:
            case["drop"] = drop
        cases.append(case)
    cases.append(dict(font=MYANMAR, script="Mymr", direction="rtl", texts=MYANMAR_TEXT))
    cases.append(dict(font=MYANMAR, script="Mymr", features="-blwf,-ccmp,-mark", texts=MYANMAR_TEXT))
    cases.append(dict(font=marks, script="Mymr", texts=MYANMAR_TEXT))
    # The order of the shaper's stages (synthetic-myanmar.fea).
    cases.append(dict(font=SYNTHETIC_MYANMAR, script="Mymr", texts=MYANMAR_TEXT + [
        "\u1001 \u1000\u1031 \u1000\u1039\u1001\u103C \u1000\u1039\u1001\u103C\u1031 \u1001\u1039\u1000\u1031"]))
    # The Indic shaper, with and without each layout table, and with a GSUB for none of the font's scripts (the
    # default shaper); Gujarati has Devanagari's configuration, and is left to HarfBuzz's own tests (see
    # ShapingReferenceTests).
    for font, script, texts in INDIC:
        for drop in (None, ["GPOS"], ["GSUB"], ["GSUB", "GPOS", "GDEF"]):
            case = dict(font=font, script=script, texts=texts)
            if drop:
                case["drop"] = drop
            cases.append(case)
    cases.append(dict(font=DEVANAGARI, script="Deva", direction="rtl", texts=DEVANAGARI_TEXT))
    cases.append(dict(font=DEVANAGARI, script="Deva", features="-rphf,-half,-blwf,-cjct", texts=DEVANAGARI_TEXT))
    cases.append(dict(font=BENGALI, script="Beng", features="-init,liga,-pstf", texts=BENGALI_TEXT))
    cases.append(dict(font=MALAYALAM, script="Mlym", features="-pref", texts=MALAYALAM_TEXT))
    cases.append(dict(font=marks, script="Deva", texts=DEVANAGARI_TEXT))
    cases.append(dict(font=DEVANAGARI, script="Latn", texts=DEVANAGARI_TEXT))
    # The old tags (deva, mlym, knda): halants moved after the last consonant, below-base forms after the base only,
    # Devanagari's eyelash Ra, lookups asked with their context.
    cases.append(dict(font=DEVANAGARI_OLD, script="Deva", texts=DEVANAGARI_TEXT))
    cases.append(dict(font=MALAYALAM_OLD, script="Mlym", texts=MALAYALAM_TEXT))
    cases.append(dict(font=KANNADA_OLD, script="Knda", texts=KANNADA_TEXT))
    # The steps of the Indic shaper that real fonts leave alone (indic_fonts.py), in each script with each set of tags.
    import indic_fonts
    for font in (indic_fonts.NEW, indic_fonts.OLD):
        for script in indic_fonts.SCRIPTS:
            cases.append(dict(font=font, script=script, texts=indic_fonts.texts(script)))
    # The Universal Shaping Engine, with and without each layout table, and with a GSUB for none of the font's scripts
    # (the default shaper).
    for font, script, texts in USE:
        for drop in (None, ["GPOS"], ["GSUB"], ["GSUB", "GPOS", "GDEF"]):
            case = dict(font=font, script=script, texts=texts)
            if drop:
                case["drop"] = drop
            cases.append(case)
        cases.append(dict(font=font, script=script, direction="rtl", texts=texts))
        cases.append(dict(font=font, script="Latn", texts=texts))
    cases.append(dict(font=NEWA, script="Newa", features="-rphf,-pref,-half", texts=NEWA_TEXT))
    cases.append(dict(font=SINHALA, script="Sinh", features="-rphf,-vatu,-pstf,-akhn", texts=SINHALA_TEXT))
    # Mongolian's forms come from the Arabic shaper's joining, not from the syllables.
    cases.append(dict(font=MONGOLIAN, script="Mong", features="-init,-medi", texts=MONGOLIAN_TEXT))
    cases.append(dict(font=MONGOLIAN, script="Mong", features="fina[1:2]=0", texts=MONGOLIAN_TEXT))
    # The marks font has no script of these, so the default shaper takes them, and gives no dotted circles.
    cases.append(dict(font=marks, script="Newa", texts=NEWA_TEXT))
    # The steps of the Universal Shaping Engine that real fonts leave alone (use_fonts.py), and the topographical forms
    # with the features turned on and off by the text, everywhere and over a range.
    import use_fonts
    devanagari = use_fonts.texts(use_fonts.LETTERS, use_fonts.DEVANAGARI)
    malayalam = use_fonts.texts(use_fonts.MALAYALAM_LETTERS, use_fonts.MALAYALAM)
    for font in (use_fonts.FULL, use_fonts.DEV3):
        cases.append(dict(font=font, script="Deva", texts=devanagari))
        cases.append(dict(font=font, script="Mlym", texts=malayalam))
    runs = use_fonts.texts(use_fonts.LETTERS, ["P", "PP", "PPP", "PPPP", "P PP", "PPDP", "KPP"])
    for features in ["isol", "init", "medi", "fina", "isol,init,medi,fina", "-isol", "-init,-fina", "init[1:2]",
                     "isol[0:2]", "medi[2:3]=0", "fina=2"]:
        cases.append(dict(font=use_fonts.FULL, script="Deva", features=features, texts=runs))
    for features in ["-rphf", "-pref", "-akhn", "-ccmp", "-rkrf,-half"]:
        cases.append(dict(font=use_fonts.FULL, script="Deva", features=features, texts=devanagari))
    cases.append(dict(font=use_fonts.FULL, script="Deva", direction="rtl", texts=devanagari))
    # The Khmer shaper's normalization doesn't compose marks: Bengali's split matra stays split.
    cases.append(dict(font=BENGALI, script="Khmr", texts=["\u0995\u09C7\u09BE \u0995\u09CB \u09C7\u09BE"]))
    cases.extend(_kern_cases())
    cases.extend(_kerx_cases())
    cases.extend(_morx_cases())
    cases.extend(_trak_cases())
    cases.extend(_gdef_cases())
    cases.extend(_lookup_variation_cases())
    cases.extend(_random_cases([sans, noto, cjk, emoji, marks]))
    cases.extend(dict(c, drop=["GPOS", "GDEF"]) for c in _random_cases([marks], seed=20261209))
    cases.extend(_random_cases([hebrew, korean], seed=20261210))
    cases.extend(_random_cases([arabic, syriac, SYNTHETIC_ARABIC], seed=20261211))
    cases.extend(dict(c, drop=["GSUB"]) for c in _random_cases([arabic], seed=20261212))
    cases.extend(_random_cases([thai, lao, THAI_PUA], seed=20261213))
    cases.extend(_random_cases([KHMER], seed=20261214))
    cases.extend(_random_cases([MYANMAR], seed=20261215))
    for i, (font, _, _) in enumerate(INDIC):
        cases.extend(_random_cases([font], seed=20261216 + i))
    for i, (font, _, _) in enumerate(USE):
        cases.extend(_random_cases([font], seed=20261224 + i))
    cases.extend(_random_cases([use_fonts.FULL], seed=20261227))
    return cases


def _kern_cases():
    """
    The legacy kern table in its forms (aat_fonts.py). `changes` says whether the table changes what HarfBuzz makes
    of the group: _check_table_cases checks it, so a table HarfBuzz rejects can't pass for one it applies.
    """
    kern, cross, apple, machine = ("AatTest-Kern.ttf", "AatTest-KernCross.ttf", "AatTest-KernApple.ttf",
                                   "AatTest-KernMachine.ttf")
    cases = []

    def add(font, kerns, **case):
        cases.append(dict(case, font=font, texts=KERN_TEXT, changes={"kern": kerns}))

    # GPOS without a kern feature: the kern table kerns. With one (the Turkish language system), it doesn't.
    add(kern, True)
    add(kern, False, language="TRK")
    add(kern, True, direction="rtl")
    add(kern, True, drop=["GPOS"])
    add(kern, True, drop=["GPOS", "GDEF"])
    add(kern, True, drop=["GPOS"], direction="rtl")
    add(kern, False, features="-kern")
    add(kern, True, features="kern[1:4]=0")
    add(kern, True, script="Hebr")
    add(kern, True, script="Hang")
    # Kerning across the line chains every glyph to the one before it, over GPOS's mark attachments; with kern off
    # the chain is still made, though nothing kerns.
    add(cross, True)
    add(cross, True, drop=["GPOS"])
    add(cross, True, drop=["GPOS"], direction="rtl")
    add(cross, True, features="-kern")
    # Apple's form, with state machines: one kerns, one moves glyphs across the line even with kern off.
    add(apple, True)
    add(apple, True, direction="rtl")
    add(apple, True, features="-kern")
    add(apple, True, features="kern[0:3]=0")
    add(apple, True, drop=["GDEF"])
    add(machine, True)
    add(machine, True, direction="rtl")
    add(machine, True, script="Hang")
    # Malformed tables are rejected whole.
    add("AatTest-KernBad.ttf", False)
    add("AatTest-KernBadState.ttf", False)
    return cases


def _kerx_cases():
    """
    Apple's kerx table (with ankr) in its forms (aat_fonts.py), and when it takes GPOS's place. `changes` says which
    tables change what HarfBuzz makes of the group, as for the kern table.
    """
    kerx, gsub = "AatTest-Kerx.ttf", "AatTest-KerxGsub.ttf"
    cases = []

    def add(font, changes, **case):
        cases.append(dict(case, font=font, texts=KERX_TEXT, changes=changes))

    # Without GSUB, kerx positions instead of GPOS, whose marks it attaches itself, and the kern table is ignored.
    applies = {"kerx": True, "ankr": True, "kern": False}
    add(kerx, applies)
    add(kerx, applies, direction="rtl")
    add(kerx, applies, language="TRK")
    add(kerx, applies, features="-kern")
    add(kerx, applies, features="kern[3:9]=0")
    add(kerx, applies, drop=["GDEF"])
    add(kerx, applies, drop=["GPOS"])
    add(kerx, applies, script="Hang")
    add(kerx, applies, script="Hebr", direction="rtl")
    add(kerx, applies, script="Hebr", direction="rtl", features="-kern")
    # With GSUB and GPOS, GPOS positions; where it doesn't kern, kerx still keeps marks from being zeroed. Without
    # GPOS, kerx positions.
    add(gsub, {"kerx": True})
    add(gsub, {"kerx": False}, language="TRK")
    add(gsub, {"kerx": True}, drop=["GPOS"])
    # A kerx table of no subtables still takes GPOS's place, and keeps the kern table from applying.
    add("AatTest-KerxEmpty.ttf", {"kerx": True, "kern": False})
    # Malformed: kerx with a coverage offset past the table, with a tuple vector past its subtable, or before version
    # 2, is rejected whole; a bad ankr leaves every anchor at the origin.
    add("AatTest-KerxBad.ttf", {"kerx": False, "ankr": False})
    add("AatTest-KerxOld.ttf", {"kerx": False})
    add("AatTest-KerxBadAnchors.ttf", {"kerx": True, "ankr": False})
    add("AatTest-KerxBadVector.ttf", {"kerx": False})
    return cases


def _lookup_variation_cases():
    """
    The lookup variations of feature variations version 1.1 (variation_fonts.py), at locations where each condition
    holds and doesn't, with the features they vary turned on and off.
    """
    cases = []
    for variations in ({}, {"TEST": 0.3}, {"TEST": 0.8}, {"TEST": -0.7}, {"DUMY": 1}, {"DUMY": 1, "TEST": 0.8}):
        for features in (None, "zzzz,-liga", "-rlig,-kern"):
            case = dict(font="VariationTest-Lookups.ttf", texts=["abcdefghij", "gabj"], variations=variations)
            if features:
                case["features"] = features
            cases.append(case)
    return cases


def _morx_cases():
    """
    Apple's morx and mort tables in their forms (aat_fonts.py), with features through the feat table, and when they
    take GSUB's place. `changes` says which tables change what HarfBuzz makes of the group, as for the kern table.
    """
    morx, mort = "AatTest-Morx.ttf", "AatTest-Mort.ttf"
    cases = []

    def add(font, changes, **case):
        cases.append(dict(case, font=font, texts=MORX_TEXT, changes=changes))

    # Glyphs a ligature deletes are removed before GPOS positions, or after positioning without it.
    for font, table in ((morx, "morx"), (mort, "mort")):
        add(font, {table: True})
        add(font, {table: True}, direction="rtl")
        add(font, {table: True}, drop=["GPOS"])
        add(font, {table: True}, drop=["GDEF"])
        add(font, {table: True}, features="-liga")
        add(font, {table: True}, features="liga[2:20]=0")
        # A stretch without ligatures in the middle of x y z sends the state machine back to its start.
        add(font, {table: True}, features="liga[1:2]=0")
        add(font, {table: True}, features="smcp")
        add(font, {table: True}, features="smcp[1:3],aalt[5:30]=2")
        add(font, {table: True}, features="dlig,-liga")
        # The first asked for of a setting and its opposite counts, and of an exclusive type's settings.
        add(font, {table: True}, features="-liga,liga")
        add(font, {table: True}, features="aalt=2,aalt=1")
        add(font, {table: True}, features="aalt=1,aalt=2")
        add(font, {table: True}, features="aalt=1,aalt[0:4]=2")
        # The feat table doesn't offer onum's type, so its chain flags are never set.
        add(font, {table: True}, features="onum")
        # A script shaper gives way to the plain one, apart from how it treats marks.
        add(font, {table: True}, script="Arab", direction="rtl")
        add(font, {table: True}, script="Deva")
        add(font, {table: True}, script="Hang")
        # Without GPOS, a script that zeroes marks early and doesn't place them by fallback leaves their offsets.
        add(font, {table: True}, script="Bali", drop=["GPOS"])
    # Without feat, features don't change morx.
    add("AatTest-MorxNoFeat.ttf", {"morx": True}, features="smcp,-liga,aalt=1")
    # A malformed morx table is ignored, and mort used instead.
    add("AatTest-MorxBad.ttf", {"morx": False, "mort": True})
    # morx takes GSUB's place, unless it is AALMAGHRIBI.ttf's.
    add("AatTest-MorxGsub.ttf", {"morx": True, "GSUB": False, "kerx": True})
    add("AatTest-MorxBlocked.ttf", {"morx": False, "GSUB": True})
    # Records of the language tag type turn on for a run in the language ltag names for them, or a more specific one.
    # hb-shape gives no language as x-hbotdflt and an OpenType tag as x-hbot and the tag, which the tag x is a prefix of.
    for font in ("AatTest-MorxLtag.ttf", "AatTest-MortLtag.ttf"):
        for language, matches in (("pl", True), ("pl-PL", True), ("PL_pl", True), ("plx", False), ("sr-Latn-RS", True),
                                  ("sr", False), ("de-DE", True), ("de", True), ("en", False), ("x-foo", True)):
            cases.append(dict(font=font, bcp47=language, texts=["abcdefg ga"], changes={"ltag": matches}))
        cases.append(dict(font=font, texts=["abcdefg ga"], changes={"ltag": True}))
        cases.append(dict(font=font, language="PLK", texts=["abcdefg ga"], changes={"ltag": True}))
        cases.append(dict(font=font, bcp47="pl", features="-liga,smcp", texts=["abcdefg ga"], changes={"ltag": True}))
    return cases


# For the trak test fonts (aat_fonts.py): graphemes of a letter and its marks, which advance by the tracking once,
# one that starts with a mark, spaces, and graphemes that go on with characters other than marks (an emoji modifier,
# a second regional indicator, a halfwidth sound mark), which the font lacks.
TRAK_TEXT = ["Wave AVATAR", "a\u0301b\u0323c a\u0301\u0300", "\u0301ab", "T\u0323o", "ab cd",
             "a\U0001F3FBb \U0001F1EF\U0001F1F5\uFF9Ec"]


def _trak_cases():
    """
    Apple's trak table (aat_fonts.py) at sizes on, between and beyond those it lists. It applies only with a STAT
    table, so `changes` names both, as for the kern table; at 12 points, the size when none is given, the main font's
    tracking is 0.
    """
    trak = "AatTest-Trak.ttf"
    cases = []

    def add(font, changes, **case):
        cases.append(dict(case, font=font, texts=TRAK_TEXT, changes={"trak": changes, "STAT": changes}))

    for ptem in (None, -3, 0.5, 1, 5, 9, 10.5, 12, 13, 18, 24, 50, 72, 100, 144, 200):
        add(trak, ptem not in (None, -3, 12), ptem=ptem)
    add(trak, True, ptem=5, direction="rtl")
    add(trak, True, ptem=18, drop=["GPOS"])
    add(trak, True, ptem=18, drop=["GPOS"], direction="rtl")
    add(trak, True, ptem=18, drop=["GPOS", "GDEF"])
    for ptem in (None, 4, 8.25, 10, 16.5, 20, 33.75, 40):
        add("AatTest-TrakBetween.ttf", True, ptem=ptem)
    for ptem in (None, 50, 100, 300):
        add("AatTest-TrakOne.ttf", True, ptem=ptem)
    # Malformed or too new: not applied.
    for font in ("AatTest-TrakBadVertical.ttf", "AatTest-TrakVersion2.ttf", "AatTest-TrakStat10.ttf",
                 "AatTest-TrakBadStat.ttf"):
        add(font, False, ptem=5)
    return cases


def _gdef_cases():
    """
    A GDEF HarfBuzz ignores by the lengths of the face's tables (aat_fonts.py): the letter x it classes a mark keeps
    its advance and takes no mark position, as the twin font's doesn't, and a real mark is still placed by GPOS.
    Without GPOS the lengths no longer match, and the GDEF counts. `changes` is checked as for the kern table.
    """
    texts = ["xax", "Wx\u0301a\u0323", "x\u0300"]
    cases = []
    for font, blocked in (("AatTest-Gdef.ttf", False), ("AatTest-GdefBlocked.ttf", True)):
        cases.append(dict(font=font, texts=texts, changes={"GDEF": not blocked}))
        cases.append(dict(font=font, texts=texts, changes={"GDEF": not blocked}, direction="rtl"))
        cases.append(dict(font=font, texts=texts, changes={"GDEF": True}, drop=["GPOS"]))
    return cases


def _check_table_cases(cases, font_dir):
    """Fails unless each group with `changes` shapes differently without each table it names exactly when it says so."""
    for case in cases:
        for table, changes in case.get("changes", {}).items():
            stripped = tempfile.NamedTemporaryFile(suffix=".ttf", delete=False).name
            try:
                path = os.path.join(font_dir, case["font"])
                with_table = shape_group(case, _dropped(path, case.get("drop"), stripped + ".a"))[1]
                without = shape_group(case, _dropped(path, (case.get("drop") or []) + [table], stripped + ".b"))[1]
            finally:
                for path in (stripped, stripped + ".a", stripped + ".b"):
                    if os.path.exists(path):
                        os.unlink(path)
            if (with_table != without) != changes:
                raise SystemExit("the %s table %s in group %r" % (table, "does nothing" if changes else "changes the result", case))


def _dropped(font_path, drop, out_path):
    if not drop:
        return font_path
    without_tables(font_path, drop, out_path)
    return out_path


def _random_cases(fonts, seed=20261208):
    """Random strings over each font's characters, with marks, joiners and spaces mixed in, for broad coverage."""
    from fontTools.ttLib import TTFont

    rng = random.Random(seed)
    extras = [0x0300, 0x0301, 0x0302, 0x0303, 0x0308, 0x030A, 0x0327, 0x0328, 0x0331, 0x200C, 0x200D, 0x200B,
              0x00AD, 0x2003, 0x2009, 0x2044, 0xFE0F, 0x034F, 0x2060, 0x0020]
    if any(f in fonts for f in ("NotoSansArabic-Subset.ttf", "NotoSansSyriac-Subset.ttf")):
        # Arabic marks, among them the modifier marks UAX #53 reorders, and tatweel.
        extras += [0x064B, 0x064E, 0x0650, 0x0651, 0x0652, 0x0654, 0x0655, 0x0670, 0x06DC, 0x06E3, 0x0640, 0x0640]
    if any(f in fonts for f in ("NotoSansThai-Subset.ttf", "NotoSansLao-Subset.ttf")):
        # SARA AM and the marks around it, Thai and Lao.
        extras += [0x0E33, 0x0E33, 0x0E48, 0x0E49, 0x0E4B, 0x0E31, 0x0E34, 0x0E38, 0x0E3A, 0x0E4D,
                   0x0EB3, 0x0EB3, 0x0EC8, 0x0EC9, 0x0EB1, 0x0EB4, 0x0EBB, 0x0ECD]
    if KHMER in fonts:
        # COENG, RO, pre-base and split vowels, ROBAT, Xgroup and Ygroup marks.
        extras += [0x17D2, 0x17D2, 0x17D2, 0x179A, 0x179A, 0x17C1, 0x17BE, 0x17C4, 0x17CC, 0x17C6, 0x17C7, 0x17C9]
    if MYANMAR in fonts:
        # Kinzi's ASAT and VIRAMA, the medial RA, pre-base and below vowels, marks after them, a variation selector.
        extras += [0x1039, 0x1039, 0x103A, 0x1004, 0x103C, 0x1031, 0x1031, 0x102F, 0x1036, 0x1037, 0xFE00]
    for font, _, _ in INDIC + USE:
        if font in fonts:
            extras += INDIC_EXTRAS[font]
    cases = []
    for font in fonts:
        cmap = sorted(TTFont(os.path.join(FONTS, font)).getBestCmap())
        pool = [c for c in cmap if 0x20 <= c < 0x7F or c >= 0xA0]
        for direction in ("ltr", "rtl"):
            texts = []
            for _ in range(120):
                length = rng.randint(1, 12)
                chars = [rng.choice(pool) if rng.random() < 0.8 else rng.choice(extras) for _ in range(length)]
                texts.append("".join(chr(c) for c in chars))
            script = "Hani" if "CJK" in font else "Zyyy" if "Emoji" in font else "Latn"
            script = {"NotoSansHebrew-Subset.ttf": "Hebr", "NotoSansKR-Subset.ttf": "Hang", "NotoSansArabic-Subset.ttf": "Arab",
                      "NotoSansSyriac-Subset.ttf": "Syrc", SYNTHETIC_ARABIC: "Arab", "NotoSansThai-Subset.ttf": "Thai",
                      "NotoSansLao-Subset.ttf": "Laoo", THAI_PUA: "Thai", KHMER: "Khmr", MYANMAR: "Mymr",
                      "UseTest.ttf": "Deva", **{f: t for f, t, _ in INDIC + USE}}.get(font, script)
            cases.append(dict(font=font, script=script, direction=direction, texts=texts))
            cases.append(dict(font=font, script=script, direction=direction, features="smcp,-liga,onum", texts=texts[:40]))
    return cases


def escape(text):
    # A lone "-" stands for an empty text or field.
    if text == "-":
        return "\\u002D"
    out = []
    for unit in _utf16_units(text):
        if unit == 0x5C:
            out.append("\\\\")
        elif 0x20 <= unit < 0x7F and unit not in (0x23, 0x40):
            out.append(chr(unit))
        else:
            out.append("\\u%04X" % unit)
    return "".join(out)


def _utf16_units(text):
    data = text.encode("utf-16-le", "surrogatepass")
    return [data[i] | (data[i + 1] << 8) for i in range(0, len(data), 2)]


def _utf16_offsets(text):
    """The UTF-16 offset of each character index (and of the end)."""
    offsets = [0]
    for c in text:
        offsets.append(offsets[-1] + (2 if ord(c) > 0xFFFF else 1))
    return offsets


def _parse_features(spec):
    """hb-shape feature strings: tag, +tag, -tag, tag=value, tag[start:end], tag[start:end]=value."""
    features = []
    for item in [s for s in spec.split(",") if s]:
        value = 1
        if item[0] == "-":
            value, item = 0, item[1:]
        elif item[0] == "+":
            item = item[1:]
        start, end = 0, None
        if "=" in item:
            item, value = item.split("=")
            value = int(value)
        if "[" in item:
            item, bounds = item[:-1].split("[")
            if ":" in bounds:
                lo, hi = bounds.split(":")
                start, end = int(lo or 0), (int(hi) if hi else None)
            elif bounds:
                # tag[n] is the one character n.
                start, end = int(bounds), int(bounds) + 1
        features.append((item, value, start, end))
    return features


def _features_for(spec, text):
    if not spec:
        return "-"
    offsets = _utf16_offsets(text)
    out = []
    for tag, value, start, end in _parse_features(spec):
        if start == 0 and end is None:
            out.append("%s=%d" % (tag, value))
        else:
            lo = offsets[min(start, len(text))]
            hi = offsets[min(end, len(text))] if end is not None else 0x7FFFFFFF
            out.append("%s=%d@%d:%d" % (tag, value, lo, hi))
    return ",".join(out)


def shape_group(case, font_path):
    script = case.get("script", "Latn")
    direction = case.get("direction", "ltr")
    language = case.get("language")
    bcp47 = case.get("bcp47")
    features = case.get("features", "")
    variations = case.get("variations", {})
    command = [HB_SHAPE, "--font-funcs=ot", "--shapers=ot", "--no-glyph-names", "--show-flags", "--output-format=json",
               "--script=" + script, "--direction=" + direction,
               "--language=" + (bcp47 or "x-hbot" + (language or "dflt").ljust(4))]
    if features:
        command.append("--features=" + features)
    if variations:
        command.append("--variations=" + ",".join("%s=%g" % kv for kv in sorted(variations.items())))
    if case.get("ptem"):
        command.append("--font-ptem=%g" % case["ptem"])
    if case.get("bot"):
        command.append("--bot")
    if case.get("eot"):
        command.append("--eot")
    if case.get("before"):
        command.append("--text-before=" + case["before"])
    if case.get("after"):
        command.append("--text-after=" + case["after"])
    texts = case["texts"]
    # hb-shape shapes a file line by line; an empty line comes out as [].
    with tempfile.NamedTemporaryFile("w", encoding="utf-8", suffix=".txt", delete=False) as f:
        f.write("\n".join(texts) + "\n")
        path = f.name
    try:
        output = subprocess.run(command + ["--text-file=" + path, font_path], check=True, capture_output=True,
                                text=True).stdout.splitlines()
    finally:
        os.unlink(path)
    if len(output) != len(texts):
        raise SystemExit("hb-shape returned %d lines for %d texts: %s" % (len(output), len(texts), " ".join(command)))
    lines = []
    for text, line in zip(texts, output):
        offsets = _utf16_offsets(text)
        glyphs = " ".join("%d,%d,%d,%d,%d,%d" % (g["g"], offsets[g["cl"]], g["ax"], g["dx"], g["dy"], g.get("fl", 0))
                          for g in (json.loads(line) if line.strip() else []))
        lines.append((text, glyphs))
    return command, lines


def header(case, font_name, text):
    variations = case.get("variations", {})
    return "@ %s script=%s direction=%s language=%s features=%s variations=%s bot=%d eot=%d before=%s after=%s" % (
        font_name, case.get("script", "Latn"), case.get("direction", "ltr"),
        case.get("language") or ("bcp47:" + case["bcp47"] if case.get("bcp47") else "-"),
        _features_for(case.get("features", ""), text),
        ",".join("%s=%g" % kv for kv in sorted(variations.items())) or "-",
        1 if case.get("bot") else 0, 1 if case.get("eot") else 0,
        _escape_field(case.get("before", "")), _escape_field(case.get("after", ""))) + (
        " drop=" + ",".join(case["drop"]) if case.get("drop") else "") + (
        " ptem=%g" % case["ptem"] if case.get("ptem") else "")


def _escape_field(text):
    """Context text for a header field, which a space would end: escaped as text is, and spaces too; - when empty."""
    return escape(text).replace(" ", "\\u0020") or "-"


SYNTHETIC = "NotoSans-Synthetic.ttf"
SYNTHETIC_ARABIC = "NotoSansArabic-Synthetic.ttf"
THAI_PUA = "NotoSansThai-Pua.ttf"
KHMER = "NotoSansKhmer-Subset.ttf"
MYANMAR = "NotoSansMyanmar-Subset.ttf"
SYNTHETIC_MYANMAR = "NotoSansMyanmar-Synthetic.ttf"
DEVANAGARI = "NotoSansDevanagari-Subset.ttf"
BENGALI = "NotoSansBengali-Subset.ttf"
MALAYALAM = "NotoSansMalayalam-Subset.ttf"
KANNADA = "NotoSansKannada-Subset.ttf"
INDIC = [
    (DEVANAGARI, "Deva", DEVANAGARI_TEXT), (BENGALI, "Beng", BENGALI_TEXT),
    ("NotoSansGurmukhi-Subset.ttf", "Guru", GURMUKHI_TEXT), ("NotoSansOriya-Subset.ttf", "Orya", ORIYA_TEXT),
    ("NotoSansTamil-Subset.ttf", "Taml", TAMIL_TEXT), ("NotoSansTelugu-Subset.ttf", "Telu", TELUGU_TEXT),
    (KANNADA, "Knda", KANNADA_TEXT), (MALAYALAM, "Mlym", MALAYALAM_TEXT),
]
# For each Indic font's random texts: its virama (twice), Ra, nukta, left and split matras, the joiners, a dotted
# circle; Malayalam's DOT REPH.
INDIC_EXTRAS = {
    DEVANAGARI: [0x094D, 0x094D, 0x0930, 0x093C, 0x093F, 0x0947, 0x0902, 0x0951, 0x200C, 0x200D, 0x25CC],
    BENGALI: [0x09CD, 0x09CD, 0x09B0, 0x09AF, 0x09BC, 0x09BF, 0x09C7, 0x09BE, 0x09D7, 0x200C, 0x200D, 0x25CC],
    "NotoSansGurmukhi-Subset.ttf": [0x0A4D, 0x0A4D, 0x0A30, 0x0A3C, 0x0A3F, 0x0A71, 0x0A70, 0x200C, 0x200D, 0x25CC],
    "NotoSansOriya-Subset.ttf": [0x0B4D, 0x0B4D, 0x0B30, 0x0B3C, 0x0B47, 0x0B3E, 0x0B56, 0x0B57, 0x200C, 0x200D, 0x25CC],
    "NotoSansTamil-Subset.ttf": [0x0BCD, 0x0BCD, 0x0BB0, 0x0BC6, 0x0BC7, 0x0BBE, 0x0BD7, 0x200C, 0x200D, 0x25CC],
    "NotoSansTelugu-Subset.ttf": [0x0C4D, 0x0C4D, 0x0C30, 0x0C46, 0x0C56, 0x0C55, 0x200C, 0x200D, 0x200D, 0x25CC],
    KANNADA: [0x0CCD, 0x0CCD, 0x0CB0, 0x0CBC, 0x0CBF, 0x0CC6, 0x0CC2, 0x0CD5, 0x200C, 0x200D, 0x200D, 0x25CC],
    MALAYALAM: [0x0D4D, 0x0D4D, 0x0D30, 0x0D4E, 0x0D46, 0x0D47, 0x0D3E, 0x0D57, 0x200C, 0x200D, 0x25CC],
}
# The Universal Shaping Engine's fonts, and the characters mixed into their random texts: Newa's virama (twice), Ra,
# pre-base vowel, nukta and signs; Sinhala's al-lakuna (twice) and the consonants it joins with a ZWJ, the kombuva and
# the vowel signs that make split vowels with it; Mongolian's free variation selectors, vowel separator and NNBSP.
NEWA = "NotoSansNewa-Subset.ttf"
SINHALA = "NotoSansSinhala-Subset.ttf"
MONGOLIAN = "NotoSansMongolian-Subset.ttf"
USE = [(NEWA, "Newa", NEWA_TEXT), (SINHALA, "Sinh", SINHALA_TEXT), (MONGOLIAN, "Mong", MONGOLIAN_TEXT)]
INDIC_EXTRAS.update({
    NEWA: [0x11442, 0x11442, 0x1142C, 0x11436, 0x11446, 0x11443, 0x11444, 0x200C, 0x200D, 0x25CC],
    SINHALA: [0x0DCA, 0x0DCA, 0x200D, 0x200D, 0x0DBB, 0x0DBA, 0x0DD9, 0x0DCF, 0x0DDF, 0x0D82, 0x25CC],
    MONGOLIAN: [0x180B, 0x180C, 0x180D, 0x180F, 0x180E, 0x202F, 0x200D, 0x200C],
})
# The Indic fonts with only the old tags: (font, its new script tag, the old one, the font made, the texts it is
# subset to). Devanagari and Malayalam have both, and lose the new one; Kannada's new one is renamed.
DEVANAGARI_OLD = "NotoSansDevanagari-Old.ttf"
MALAYALAM_OLD = "NotoSansMalayalam-Old.ttf"
KANNADA_OLD = "NotoSansKannada-Old.ttf"
OLD_INDIC = [
    (DEVANAGARI, "dev2", "deva", DEVANAGARI_OLD, DEVANAGARI_TEXT), (MALAYALAM, "mlm2", "mlym", MALAYALAM_OLD, MALAYALAM_TEXT),
    (KANNADA, "knd2", "knda", KANNADA_OLD, KANNADA_TEXT),
]

# The private-use characters THAI_PUA maps, for the Thai shaper's fallback to them, with the letters whose glyphs it
# maps them to so that each shows: Windows' for shifting marks down and left, the Mac's for shifting them down-left
# and for consonants without descenders (whose Windows code points it leaves out, as old Mac fonts do).
THAI_PUA_CHARACTERS = {
    0xF70A: "A", 0xF70B: "B", 0xF70C: "C", 0xF70D: "D", 0xF70E: "E", 0xF718: "F", 0xF719: "G", 0xF71A: "H",  # down
    0xF713: "I", 0xF714: "J", 0xF715: "K", 0xF716: "L", 0xF717: "M", 0xF710: "N", 0xF701: "O", 0xF702: "P",  # left
    0xF703: "Q", 0xF704: "R", 0xF712: "S", 0xF711: "T",
    0xF88C: "a", 0xF88F: "b", 0xF892: "c", 0xF895: "d", 0xF898: "e",  # down-left, Mac
    0xF89A: "f", 0xF89E: "g",  # without descender, Mac
}
def build_synthetic_fonts():
    """Compiles synthetic.fea onto NotoSans-Subset.ttf's glyphs, replacing its layout tables, into SYNTHETIC; and
    synthetic-arabic.fea onto NotoSansArabic-Subset.ttf, replacing only its GSUB, into SYNTHETIC_ARABIC, and
    synthetic-myanmar.fea likewise onto MYANMAR into SYNTHETIC_MYANMAR; and makes THAI_PUA and the fonts of OLD_INDIC.
    Then builds the fonts of aat_fonts.py, variation_fonts.py, indic_fonts.py and use_fonts.py."""
    from fontTools.feaLib.builder import addOpenTypeFeatures
    from fontTools.ttLib import TTFont

    sys.path.insert(0, HERE)
    sys.dont_write_bytecode = True
    import aat_fonts
    import indic_fonts
    import use_fonts
    import variation_fonts
    aat_fonts.build(FONTS)
    variation_fonts.build(FONTS)
    indic_fonts.build(FONTS)
    use_fonts.build(FONTS)

    for source, fea, tables, target in (("NotoSans-Subset.ttf", "synthetic.fea", ("GSUB", "GPOS", "GDEF"), SYNTHETIC),
                                        ("NotoSansArabic-Subset.ttf", "synthetic-arabic.fea", ("GSUB",), SYNTHETIC_ARABIC),
                                        (MYANMAR, "synthetic-myanmar.fea", ("GSUB",), SYNTHETIC_MYANMAR)):
        font = TTFont(os.path.join(FONTS, source), recalcTimestamp=False)
        # Write context positioning without backtrack or lookahead as GPOS 7, not as chained GPOS 8.
        font.cfg["fontTools.otlLib.builder:WRITE_GPOS7"] = True
        for tag in tables:
            if tag in font:
                del font[tag]
        addOpenTypeFeatures(font, os.path.join(HERE, fea), tables=list(tables))
        font.save(os.path.join(FONTS, target))

    # NotoSansThai-Subset.ttf without GSUB, and with THAI_PUA_CHARACTERS.
    font = TTFont(os.path.join(FONTS, "NotoSansThai-Subset.ttf"), recalcTimestamp=False)
    del font["GSUB"]
    cmap = font.getBestCmap()
    for table in font["cmap"].tables:
        if table.isUnicode():
            table.cmap.update({u: cmap[ord(letter)] for u, letter in THAI_PUA_CHARACTERS.items()})
    font.save(os.path.join(FONTS, THAI_PUA))

    # The fonts of OLD_INDIC, subset to the characters of their texts to stay small.
    from fontTools import subset
    for source, new, old, target, texts in OLD_INDIC:
        font = TTFont(os.path.join(FONTS, source), recalcTimestamp=False)
        for tag in ("GSUB", "GPOS"):
            scripts = font[tag].table.ScriptList
            if any(record.ScriptTag == old for record in scripts.ScriptRecord):
                scripts.ScriptRecord = [record for record in scripts.ScriptRecord if record.ScriptTag != new]
            else:
                for record in scripts.ScriptRecord:
                    if record.ScriptTag == new:
                        record.ScriptTag = old
            scripts.ScriptRecord.sort(key=lambda record: record.ScriptTag)
            scripts.ScriptCount = len(scripts.ScriptRecord)
        options = subset.Options(layout_features=["*"], layout_scripts=["*"], hinting=False)
        subsetter = subset.Subsetter(options)
        subsetter.populate(unicodes={ord(c) for text in texts for c in text} | {0x20, 0x25CC})
        subsetter.subset(font)
        font.save(os.path.join(FONTS, target))


def without_tables(font_path, drop, out_path):
    """Copies an sfnt without the tables in `drop`, every other table's bytes unchanged (ShapingReferenceTests does the
    same in memory, so both shape the same font)."""
    import struct
    data = open(font_path, "rb").read()
    version, count = struct.unpack(">IH", data[:6])
    records = []
    for i in range(count):
        tag, checksum, offset, length = struct.unpack(">4sIII", data[12 + 16 * i:28 + 16 * i])
        if tag.decode("latin-1") not in drop:
            records.append((tag, checksum, data[offset:offset + length]))
    n = len(records)
    power = 1 << (n.bit_length() - 1)
    header = struct.pack(">IHHHH", version, n, power * 16, power.bit_length() - 1, n * 16 - power * 16)
    offset = 12 + 16 * n
    directory, body = b"", b""
    for tag, checksum, table in records:
        directory += struct.pack(">4sIII", tag, checksum, offset + len(body), len(table))
        body += table + b"\0" * (-len(table) % 4)
    with open(out_path, "wb") as f:
        f.write(header + directory + body)


def write(cases, font_dir, out_path):
    version = subprocess.run([HB_SHAPE, "--version"], check=True, capture_output=True, text=True).stdout.splitlines()[0]
    body = ["# Generated by make_shaping_reference.py with %s." % version,
            "# hb-shape --font-funcs=ot --shapers=ot --no-glyph-names --show-flags --output-format=json, per group."]
    for case in cases:
        font_path = os.path.join(font_dir, case["font"])
        stripped = None
        if case.get("drop"):
            stripped = tempfile.NamedTemporaryFile(suffix=os.path.splitext(font_path)[1], delete=False).name
            without_tables(font_path, case["drop"], stripped)
            font_path = stripped
        try:
            _, lines = shape_group(case, font_path)
        finally:
            if stripped:
                os.unlink(stripped)
        # Features with ranges depend on the text (UTF-16 offsets), so each text gets its own header when they do.
        ranged = "[" in case.get("features", "")
        last = None
        for text, glyphs in lines:
            h = header(case, case["font"], text)
            if h != last or ranged:
                body.append(h)
                last = h
            body.append("%s\t%s" % (escape(text), glyphs))
    data = ("\n".join(body) + "\n").encode("utf-8")
    with open(out_path, "wb") as f:
        with gzip.GzipFile(filename="", mode="wb", fileobj=f, mtime=0) as z:
            z.write(data)
    print("wrote %s (%d groups)" % (out_path, len(cases)))


LOCAL_EXAMPLE = [{"font": "/System/Library/Fonts/Supplemental/Arial.ttf", "script": "Latn", "texts": ["office"]}]


def main():
    if len(sys.argv) == 3:
        with open(sys.argv[1], encoding="utf-8") as f:
            cases = json.load(f)
        write(cases, "/", sys.argv[2])
        return
    build_synthetic_fonts()
    cases = _cases()
    _check_table_cases(cases, FONTS)
    write(cases, FONTS, os.path.join(HERE, "shaping-reference.txt.gz"))


if __name__ == "__main__":
    main()
