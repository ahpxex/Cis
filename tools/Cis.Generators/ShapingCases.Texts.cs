namespace Cis.Generators;

/// <summary>
/// The case groups of the shaping reference data (<see cref="ShapingReference"/>): which test font is shaped how, and
/// the texts. Each text table says what it reaches; the groups say which shaper, tables and features they take each
/// font through.
/// </summary>
internal static partial class ShapingCases
{
    private static readonly string[] s_latinWords =
    [
        "Hello, World!", "office affluent", "fi fl ffi ffl ff", "The quick brown fox jumps over the lazy dog.",
        "AVATAR Typography WAVE", "Tr Ty Te To LT", "1234567890", "1/2 3/4", "(a) [b] {c}", "na\u00EFve caf\u00E9 r\u00E9sum\u00E9",
        "\u00C6r\u00F8sk\u00F8bing \u0152uvre stra\u00DFe", "\"quoted\" 'single' \u00ABguillemets\u00BB", "a\u00ADb", "a\u200Bb", "a\u200Db", "a\u200Cb",
        "e\u0301", "a\u0308o\u0308u\u0308", "A\u030A", "n\u0303 N\u0303", "c\u0327", "i\u0300\u0301",
        "x\u0301", "\u0301abc", "\u2003em\u2002en\u2009thin\u200Ahair\u202Fnarrow\u2007fig\u2008punct\u205Fmath",
        "a\u2011b", "a\uFE00b", "\u00E9\uFE0F", "", " ", "  double  spaces  ", "tab\tseparated",
    ];

    // Marks: stacking and reordering by combining class, decomposition where the font lacks the precomposed character
    // (Latin Extended Additional and Greek Extended aren't in the subset), the CGJ that blocks reordering, and spaces of
    // every width (U+3000 and some others are missing, so their width falls back).
    private static readonly string[] s_markText =
    [
        "x\u0301 X\u0301 q\u0323\u0307 a\u0310\u0308", "\u1EAD \u1EC7 \u1EDD", "Ti\u1EBFng Vi\u1EC7t", "\u1E69 \u1E0B\u0323",
        "a\u0301\u0323 a\u0323\u0301 a\u034F\u0323\u0301", "\u03AC \u1F00 \u1FB6 \u1FB7", "\u0439 \u0451 \u0419\u0301",
        "e\u0328\u0301 o\u031B\u0300 u\u031B\u0309", "\u0301abc \u0301", "a\u20DD b\u20E3 1\u20E3", "i\u0307 I\u0307 \u0130",
        "a\u0300\u0300\u0300\u0300\u0300\u0300", "a\u1DC0 b\u1AB0 c\u0362d", "\u25CC\u0301 \u00A0\u0301",
        "a\u2000b\u2001c\u2002d\u2003e\u2004f\u2005g\u2006h\u2007i\u2008j\u2009k\u200Al\u202Fm\u205Fn\u3000o\u1680p",
        "\u2002\u0301 x\u200D\u0301 x\u200C\u0301 x\u2060\u0301", "fi\u0301 \uFB01\u0301",
    ];

    // For the synthetic font: every letter, the contexts its rules look for, ligatures with marks between their
    // components, and marks stacked on bases, ligatures and each other.
    private static readonly string[] s_syntheticText =
    [
        "abcdefghijklmnopqrstuvwxyz", "aab abc bcd cde ace bed", "eat bet tea net ten", "office affix fluffiest",
        "f\u0301i f\u0301f\u0301i fi\u0301 ffi\u0300\u0301\u0303", "xyz x\u0301yz xy\u0323z", "quiz wove zebra",
        "Wave AVATAR Type Yes", "nmnmuvw mnnuw", "a\u0301\u0300 e\u0303\u0301 o\u0323\u0323 i\u0301 u\u0323",
        "ab\u0301c a\u0301b", "abcdeabcde", "et tet e\u0301t", "noon onon", "g h gh hg gggg hhhh", "ff fff ffff",
        "f\u0301x\u0301 fx\u0301 f\u0301x x\u0301 fx\u0301\u0300 x\u0300\u0301 fx\u0323",
    ];

    // Hebrew: points and dagesh (composed into presentation forms only for fonts without mark positioning), shin and sin
    // dots, the patah/qamats + sheva/hiriq + meteg order HarfBuzz rearranges, cantillation, and punctuation.
    private static readonly string[] s_hebrewText =
    [
        "\u05E9\u05C1\u05B8\u05DC\u05D5\u05B9\u05DD", "\u05D1\u05BC\u05B0\u05E8\u05B5\u05D0\u05E9\u05C1\u05B4\u05D9\u05EA",
        "\u05D9\u05B4 \u05D0\u05B7 \u05D0\u05B8 \u05D5\u05B9 \u05F2\u05B7", "\u05D1\u05BF \u05DB\u05BF \u05E4\u05BF \u05E9\u05BC\u05C1 \u05E9\u05C2\u05BC",
        "\u05D0\u05BC \u05D1\u05BC \u05D7\u05BC \u05DE\u05BC \u05EA\u05BC \uFB2A\u05BC \uFB49\u05C2",
        "\u05D1\u05B7\u05B0\u05BD \u05D1\u05B8\u05B4\u05BD \u05D1\u05B7\u05B0\u05A5 \u05D1\u05B7\u05BD\u05B0",
        "\u05D1\u0591\u05B7 \u05D1\u05B7\u0591 \u05D0\u05BE\u05D1 \u05F3\u05F4 abc 123", "\u05D9\u05B4\u05E9\u05B0\u05C2\u05E8\u05B8\u05D0\u05B5\u05DC",
    ];

    // Hangul: syllables the font has and lacks, jamo that compose (<L,V>, <L,V,T>, <LV,T>) and don't (old jamo, a T that
    // doesn't combine), tone marks after a syllable and alone, and compatibility jamo.
    private static readonly string[] s_hangulText =
    [
        "\uAC00\uAC01 \uD55C\uAD6D\uC5B4", "\u1100\u1161 \u1100\u1161\u11A8 \u1100\u1161\u11C2", "\uAC00\u11A8 \uAC00\u11C3 \uAC01\u11A8",
        "\u1113\u1176\u11C3 \u1100\u1176 \uA960\u1161 \u1100\uD7B0\uD7CB", "\uB098 \uB098\u11A8 \u1102\u1161",
        "\uAC00\u302E \u1100\u1161\u302F \u302E \uAC00\u302E\u302F", "\u3131\u314F \u1100 \u1161 \u11A8", "\u115F\u1160 \u1100\u1160",
    ];

    // Arabic: joining across words, transparent marks and joiners; lam-alef and the other ligatures; marks in the order
    // UAX #53 gives modifier marks; shadda with a vowel and the three-component ligatures fallback shaping makes; tatweel,
    // digits, the signs that span numbers, Persian and Urdu letters, and Latin among it all.
    private static readonly string[] s_arabicText =
    [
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
    ];

    // Syriac: alaph after the letters that choose its fin2, fin3 and med2 forms, dalath and rish, the abbreviation mark
    // that stch stretches over a word, and vowels.
    private static readonly string[] s_syriacText =
    [
        "\u0710 \u0712\u0710 \u0715\u0710 \u072A\u0710 \u0718\u0710 \u0712\u0710\u0712 \u0715\u0710\u0712",
        "\u0722\u0718\u0717\u072A\u0710 \u0710\u0720\u0717\u0710 \u0712\u072B\u0721\u0710",
        "\u070F\u0712\u0713\u0714 \u070F\u0729\u0710 \u0712\u070F\u0712\u0712\u0712\u0712",
        "\u0712\u0730\u0710\u0733 \u0715\u0732\u072A\u0741 \u0710\u0308 \u0712\u0640\u0712",
        "\u0712\u0730\u0654 \u0710\u0732\u0654\u0308 \u0712\u0654\u0730\u0655",
    ];

    // Thai: SARA AM after tone and above-base vowel marks (decomposed, its NIKHAHIT moved before them), alone and after a
    // NIKHAHIT of its own, consonants with ascenders and with removable and strict descenders under marks of each kind,
    // PHINTHU among the below vowels, and words.
    private static readonly string[] s_thaiText =
    [
        "\u0E19\u0E49\u0E33", "\u0E14\u0E4B\u0E33", "\u0E01\u0E33", "\u0E1B\u0E31\u0E49\u0E33", "\u0E33", "\u0E01\u0E4D\u0E48\u0E33",
        "\u0E1B\u0E48 \u0E1B\u0E34\u0E49 \u0E1B\u0E31\u0E4C \u0E1F\u0E37\u0E48 \u0E1D\u0E4C",
        "\u0E0D\u0E38 \u0E10\u0E39 \u0E0E\u0E38 \u0E0F\u0E3A \u0E0D\u0E34\u0E49 \u0E01\u0E38\u0E48 \u0E01\u0E3A\u0E38",
        "\u0E01\u0E48 \u0E01\u0E34\u0E48 \u0E01\u0E47\u0E4C \u0E01\u0E4D\u0E4B", "\u0E2A\u0E27\u0E31\u0E2A\u0E14\u0E35\u0E04\u0E23\u0E31\u0E1A",
        "\u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22 \u0E51\u0E52\u0E53", "\u0E48\u0E33 \u0E38", "a\u0E33\u0E49",
    ];

    // Lao: SARA AM after tone and above-base marks, alone, and words.
    private static readonly string[] s_laoText =
    [
        "\u0E99\u0EC9\u0EB3", "\u0E81\u0EB3", "\u0E81\u0EB1\u0EC9\u0EB3", "\u0EB3", "\u0E81\u0EBB\u0EC8\u0EB3",
        "\u0EAA\u0EB0\u0E9A\u0EB2\u0E8D\u0E94\u0EB5", "\u0EAB\u0EBC\u0EB2\u0EA7 \u0E81\u0EB8\u0EC8 \u0E9B\u0EB4\u0EC9",
    ];

    // Khmer: COENG RO after the base and after other COENGs (moved to the start, what follows it taking cfar), pre-base
    // and split vowels (decomposed into U+17C1 and themselves), broken syllables (given dotted circles), ROBAT, the
    // Xgroup and Ygroup marks, joiners inside syllables, syllables longer than the 64 glyphs taken as one, and words.
    private static readonly string[] s_khmerText =
    [
        "\u1780\u17D2\u179A", "\u1784\u17D2\u179A\u17D2\u1782", "\u1784\u17D2\u1782\u17D2\u179A",
        "\u1780\u17D2\u1781\u17D2\u1782\u17D2\u179A", "\u1780\u17D2\u179A\u17C1 \u1780\u17D2\u179A\u17BE",
        "\u1780\u17C1 \u1780\u17BE \u1780\u17BF \u1780\u17C0 \u1780\u17C4 \u1780\u17C5 \u1780\u17C2\u17C6",
        "\u17C1 \u17D2\u1780 \u17B6\u17C6 \u17C7\u17C7 \u17CC\u17D2\u1780", "\u17BE",
        "\u1780\u17CC \u1780\u200D\u17CC \u1780\u17C6 \u1780\u17C7 \u1780\u17B7\u17C6\u17C7 \u1780\u17D2\u1781\u17C9",
        "\u1780\u200C\u17D2\u1781 \u1780\u17D2\u200D\u1781 \u1780\u200C\u17B7 \u1780\u17D2\u17A2",
        Repeat("\u1780", "\u17C7", 70), Repeat("\u1780", "\u17D2\u1781", 40, "\u17C1"),
        "\u1797\u17B6\u179F\u17B6\u1781\u17D2\u1798\u17C2\u179A \u179F\u17BD\u179F\u17D2\u178F\u17B8",
        "\u1780\u1798\u17D2\u1796\u17BB\u1787\u17B6 \u17E1\u17E2\u17E3 \u17D4 \u25CC\u17C1 \u00A0\u17B7",
    ];

    // Myanmar: kinzi (moved after the base), the medial RA and pre-base vowels (moved before it, in their order, each
    // with its variation selector), below vowels and the marks after them, the other medials, stacked consonants, broken
    // syllables, placeholders, joiners, Shan, and words.
    private static readonly string[] s_myanmarText =
    [
        "\u1004\u103A\u1039\u1000 \u1004\u103A\u1039\u1000\u103C\u1031", "\u1000\u103C \u1000\u1031 \u1000\u103C\u1031\u102C\u103A",
        "\u1000\u1031\u1031 \u1000\u1031\uFE00\u1031 \u1000\u103C\u1031\u1031\u102D", "\u1000\uFE00 \u1000\u1031\uFE00",
        "\u1000\u102F\u1036 \u1000\u102F\u1037 \u1000\u102F\u102D\u1037 \u1000\u1030\u1036\u1038",
        "\u1019\u1039\u1018 \u1000\u103B\u103D\u103E \u1000\u103E\u102F", "\u1031 \u103C\u1000 \u102D\u102F \u1039\u1000",
        "\u2022\u1031 \u00A0\u102D \u25CC\u103C \u104E\u1031", "\u1000\u200C\u103A \u1000\u200D\u1031 \u1000\u103A\u200D",
        "\u1075\u1087 \u1075\u1082\u1062\u1089 \u101B\u103A\u1039\u1000",
        "\u1019\u103C\u1014\u103A\u1019\u102C \u1019\u1004\u103A\u1039\u1002\u101C\u102C\u1015\u102B",
        "\u1041\u1042\u1043\u104A\u104B", Repeat("\u1000", "\u1036", 70),
    ];

    // The Indic scripts. Devanagari: left matras (moved past half forms, back to the base after a halant and ZWNJ but not
    // ZWJ, a halant after one staying), the reph (and none of a Ra without another consonant, before a ZWJ or with only a sign after it), the eyelash
    // Ra, nuktas and RRA (which doesn't decompose), syllable modifiers and vedic signs, broken syllables, vowel sequences
    // broken with a dotted circle (the three-character one too), syllables longer than the 64 glyphs taken as one, words.
    private static readonly string[] s_devanagariText =
    [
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
        "\u0967\u0968\u0969 \u0964 \u0915\u0964", Repeat("\u0915", "\u094D\u0915", 40, "\u093F"), Repeat("\u0915", "\u0901", 70),
    ];

    // Bengali: the reph after the below-base forms, Ya-phalaa (Ra, halant, Ya; with a ZWJ before or after the halant), a
    // post-base form before a below-base one (the base), below-base forms before the base, split matras (decomposed, and
    // not composed again), RRA and RHA (which don't decompose) and YYA (composed from YA and NUKTA), left matras at the
    // start of a word (taking init) and after a letter, KHANDA TA, broken syllables, vowel sequences, conjuncts, words.
    private static readonly string[] s_bengaliText =
    [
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
    ];

    // Gurmukhi: subjoined and post-base forms (a post-base form before a below-base one is the base), the reph's place
    // (before the below-base forms), BINDI before the matra II, ADDAK and TIPPI, nuktas (LLA and SHA, excluded from
    // composition), broken syllables, vowel sequences, words.
    private static readonly string[] s_gurmukhiText =
    [
        "\u0A15\u0A3F \u0A15\u0A4D\u0A30 \u0A15\u0A4D\u0A35 \u0A15\u0A4D\u0A2F \u0A15\u0A4D\u0A39 \u0A15\u0A4D\u0A30\u0A3F",
        "\u0A30\u0A4D\u0A15 \u0A30\u0A4D\u0A15\u0A3F", "\u0A71\u0A15 \u0A15\u0A70 \u0A15\u0A71\u0A47 \u0A15\u0A51",
        "\u0A15\u0A02\u0A40 \u0A15\u0A4D\u0A2F\u0A02\u0A40 \u0A15\u0A4D\u0A2F\u0A4D\u0A30",
        "\u0A5B \u0A15\u0A3C \u0A33 \u0A36 \u0A32\u0A3C",
        "\u0A3F \u0A4D \u0A05\u0A3E \u0A72\u0A3F \u0A73\u0A41 \u0A73\u0A4B",
        "\u0A2A\u0A70\u0A1C\u0A3E\u0A2C\u0A40 \u0A17\u0A41\u0A30\u0A2E\u0A41\u0A16\u0A40",
    ];

    // Oriya: the reph after the main consonant, split matras, conjuncts and post-base forms, broken syllables, vowel
    // sequences, words.
    private static readonly string[] s_oriyaText =
    [
        "\u0B30\u0B4D\u0B15 \u0B30\u0B4D\u0B15\u0B3F \u0B30\u0B4D\u0B15\u0B4D\u0B5F \u0B30\u0B4D\u0B15\u0B4D\u0B30",
        "\u0B15\u0B48 \u0B15\u0B4B \u0B15\u0B4C \u0B15\u0B47\u0B3E \u0B15\u0B47\u0B57 \u0B15\u0B47\u0B56",
        "\u0B15\u0B4D\u0B37 \u0B15\u0B4D\u0B30 \u0B15\u0B4D\u0B5F \u0B38\u0B4D\u0B24\u0B4D\u0B30 \u0B15\u0B4D\u0B30\u0B47",
        "\u0B47 \u0B4D\u0B15 \u0B05\u0B3E \u0B0F\u0B57 \u0B13\u0B57",
        "\u0B13\u0B21\u0B3C\u0B3F\u0B06 \u0B2D\u0B3E\u0B37\u0B3E",
    ];

    // Tamil: split matras (AU, which doesn't decompose), left matras (which go after what 'half' formed), conjuncts, SHRI,
    // the reph's place after the post-base forms, broken syllables, vowel sequences, words.
    private static readonly string[] s_tamilText =
    [
        "\u0B95\u0BCA \u0B95\u0BCB \u0B95\u0BCC \u0B95\u0BC6\u0BBE \u0B94 \u0B92\u0BD7",
        "\u0B95\u0BCD\u0BB7 \u0BB8\u0BCD\u0BB0\u0BC0 \u0B95\u0BCD\u0B95\u0BC8 \u0B95\u0BCD\u0BB7\u0BC6 \u0B9F\u0BBF \u0B9F\u0BC0",
        "\u0BB0\u0BCD\u0B95 \u0BB0\u0BCD\u0B95\u0BC6", "\u0BC6 \u0BCD \u0B85\u0BC6 \u0B92\u0BCC",
        "\u0BA4\u0BAE\u0BBF\u0BB4\u0BCD \u0BA8\u0BC6\u0BB1\u0BCD\u0BB1\u0BBF \u0BB8\u0BCD\u0BB0\u0BC0\u0BB2",
    ];

    // Telugu: the reph written explicitly (Ra, halant, ZWJ) and not, and moved after a halant and joiner before the base,
    // below-base forms after the base only, the split matra AI, broken syllables, vowel sequences, words.
    private static readonly string[] s_teluguText =
    [
        "\u0C30\u0C4D\u0C15 \u0C30\u0C4D\u200D\u0C15 \u0C30\u0C4D\u200D\u0C15\u0C3F \u0C30\u0C4D\u200D",
        "\u0C30\u0C4D\u200D\u0C15\u0C4D\u200D\u0C15 \u0C30\u0C4D\u200D\u0C15\u0C4D\u0C15",
        "\u0C15\u0C4D\u0C15 \u0C15\u0C4D\u0C37 \u0C38\u0C4D\u0C24\u0C4D\u0C30 \u0C15\u0C4D\u0C30\u0C41 \u0C15\u0C4D\u0C15\u0C4D",
        "\u0C15\u0C48 \u0C15\u0C46\u0C56 \u0C15\u0C3F\u0C55", "\u0C3F \u0C4D \u0C12\u0C55 \u0C12\u0C4C \u0C06\u0C46",
        "\u0C24\u0C46\u0C32\u0C41\u0C17\u0C41 \u0C2D\u0C3E\u0C37",
    ];

    // Kannada: Ra, halant, ZWJ (taken as Ra, ZWJ, halant), the reph after the post-base forms (or after a halant and joiner
    // before the base), below-base forms after the base only, split matras, two halants in a row, broken syllables, vowel
    // sequences, words.
    private static readonly string[] s_kannadaText =
    [
        "\u0CB0\u0CCD\u0C95 \u0CB0\u0CCD\u200D\u0C95 \u0CB0\u200D\u0CCD\u0C95 \u0CB0\u0CCD\u0C95\u0CBF",
        "\u0CB0\u0CCD\u0C95\u0CCD\u200D\u0C95 \u0CB0\u0CCD\u0C95\u0CCD\u0C95",
        "\u0C95\u0CC0 \u0C95\u0CC7 \u0C95\u0CC8 \u0C95\u0CCA \u0C95\u0CCB \u0C95\u0CBF\u0CD5 \u0C95\u0CC6\u0CC2",
        "\u0C9A\u0CCD\u0C9A\u0CCD \u0C95\u0CCD\u0C95\u0CCD\u0C95 \u0C95\u0CCD\u0CB7 \u0C95\u0CCD\u0CB0\u0CC6",
        "\u0CBF \u0CCD \u0C89\u0CBE \u0C8B\u0CBE \u0C92\u0CCC",
        "\u0C95\u0CA8\u0CCD\u0CA8\u0CA1 \u0CAD\u0CBE\u0CB7\u0CC6",
    ];

    // Malayalam: DOT REPH (a broken syllable of its own gets its dotted circle after it), the pre-base-reordering Ra,
    // split matras, chillus, below-base forms that didn't form, broken syllables, vowel sequences, words.
    private static readonly string[] s_malayalamText =
    [
        "\u0D4E\u0D15 \u0D4E\u0D15\u0D4D\u0D15 \u0D4E\u0D15\u0D3F \u0D4E \u0D4E\u0D4E",
        "\u0D15\u0D4D\u0D30 \u0D15\u0D4D\u0D30\u0D46 \u0D15\u0D4D\u0D30\u0D3F \u0D2A\u0D4D\u0D30\u0D47 \u0D15\u0D4D\u200D\u0D30",
        "\u0D15\u0D4A \u0D15\u0D4B \u0D15\u0D4C \u0D15\u0D46\u0D57 \u0D30\u0D4D\u0D15",
        "\u0D7A \u0D7B \u0D7C \u0D28\u0D4D\u200D \u0D15\u0D4D\u0D15 \u0D15\u0D4D\u0D37 \u0D2F\u0D4D\u0D2F",
        "\u0D15\u0D4D\u0D32 \u0D2A\u0D4D\u0D32 \u0D15\u0D4D\u0D35 \u0D15\u0D4D\u0D32\u0D46 \u0D38\u0D4D\u0D31\u0D4D\u0D31",
        "\u0D3F \u0D4D \u0D07\u0D57 \u0D12\u0D3E \u0D0E\u0D46",
        "\u0D2E\u0D32\u0D2F\u0D3E\u0D33\u0D02 \u0D15\u0D47\u0D30\u0D33\u0D02",
    ];

    // The Universal Shaping Engine. Newa: pre-base vowels moved to the start of the syllable, the reph (Ra and virama, with a
    // ZWJ and a ZWNJ after them, alone), moved before the first glyph after the base, half and post-base forms, signs,
    // broken syllables, words, digits and dandas, a syllable longer than 64 glyphs.
    private static readonly string[] s_newaText =
    [
        "\U0001140E\U00011436 \U0001140E\U00011442\U00011432\U00011436 \U00011433\U00011442\U0001141F\U00011442\U0001142C\U00011437",
        "\U0001142C\U00011442\U0001140E \U0001142C\U00011442\U0001140E\U00011436 \U0001142C\U00011442\U0001140E\U0001143E \U0001142C\U00011442\U0001140E\U00011444 \U00011422\U0001142C\U00011442\U00011429",
        "\U0001142C\U00011442 \U0001142C\U00011442\u200D\U0001140E \U0001142C\U00011442\u200C\U0001140E \U0001140E\U00011442\u200D\U00011432 \U0001140E\U00011442\u200C\U00011432",
        "\U0001140E\U00011442\U0001142B \U00011425\U00011442\U0001142C\U00011436 \U0001140E\U00011442\U0001142C \U00011433\U00011442\U00011430 \U0001142C\U00011442\U0001141F\U00011442\U00011430\U00011436",
        "\U0001140E\U00011443 \U0001140E\U00011435\U00011444 \U0001140E\U00011445 \U0001140E\U00011446\U00011436 \U0001142C\U00011442\U00011444 \U0001140E\U00011438\U00011440",
        "\U00011436 \U00011442\U0001140E \U00011400\U00011435 \u25CC\U00011436 \u00A0\U00011436 \U00011444\U00011444",
        "\U00011423\U0001143E\U00011425\U00011435\U0001142E \U00011428\U00011435\U00011432\U00011435",
        "\U00011451\U00011452\U00011453 \U0001144B \U0001140E\U0001144C", Repeat("\U0001140E", "\U00011442\U0001140E", 40, "\U00011436"),
    ];

    // Sinhala: the conjuncts a ZWJ makes (yansaya, rakaransaya, repaya, touching letters) and the explicit al-lakuna, the
    // kombuva and the split vowels with it, written whole and in pieces (which stay in pieces), after conjuncts, the
    // other vowel signs, broken syllables, vowel sequences broken with a dotted circle, words, Sinhala Lith digits.
    private static readonly string[] s_sinhalaText =
    [
        "\u0DA5 \u0D9A\u0DCA\u200D\u0DBA \u0D9A\u0DCA\u200D\u0DBB \u0DBB\u0DCA\u200D\u0D9A \u0D9A\u200D\u0DCA\u0D9A \u0D9A\u0DCA\u0D9A",
        "\u0D9A\u0DD9 \u0D9A\u0DDA \u0D9A\u0DDB \u0D9A\u0DDC \u0D9A\u0DDD \u0D9A\u0DDE",
        "\u0D9A\u0DD9\u0DCA \u0D9A\u0DD9\u0DCF \u0D9A\u0DD9\u0DCF\u0DCA \u0D9A\u0DD9\u0DDF",
        "\u0D9A\u0DCA\u200D\u0DBB\u0DD9 \u0D9A\u0DCA\u200D\u0DBA\u0DDA \u0DBB\u0DCA\u200D\u0D9A\u0DD9 \u0D9A\u0DCA\u0D9A\u0DD9",
        "\u0D9A\u0D82 \u0D9A\u0D83 \u0D9A\u0DD2 \u0D9A\u0DD3 \u0D9A\u0DD4 \u0D9A\u0DD6 \u0D9A\u0DD8 \u0DBB\u0DD4",
        "\u0DD9 \u0DCA \u0DCF\u0D82 \u25CC\u0DD9 \u00A0\u0DCA",
        "\u0D85\u0DCF \u0D8B\u0DDF \u0D8D\u0DD8 \u0D91\u0DCA \u0D94\u0DDF",
        "\u0DC3\u0DD2\u0D82\u0DC4\u0DBD \u0DC1\u0DCA\u200D\u0DBB\u0DD3 \u0DBD\u0D82\u0D9A\u0DCF",
        "\u0DE7\u0DE8 \u0DF4", Repeat("\u0D9A", "\u0DCA\u0D9A", 40, "\u0DD9"),
    ];

    // Mongolian, which the Universal Shaping Engine joins as Arabic: words, a letter alone and joined, free variation
    // selectors (which take the form of the letter before them), the vowel separator, NNBSP (whose suffix joins), the
    // joiners, Todo, Sibe, Manchu and Ali Gali letters, digits and punctuation.
    private static readonly string[] s_mongolianText =
    [
        "\u182E\u1823\u1829\u182D\u1823\u182F \u182A\u1822\u1834\u1822\u182D",
        "\u1820 \u1820\u1820 \u1820\u1820\u1820 \u1828\u1820 \u1820\u1828 \u1820\u1828\u1820",
        "\u1820\u180B \u1820\u180B\u1820 \u182D\u180C\u1820 \u1828\u180B\u1820\u180D \u1820\u1820\u180F",
        "\u1820\u180E\u1820 \u1828\u1820\u180E\u1820 \u1820\u202F\u1820\u1820 \u182E\u1820\u200D \u1820\u200C\u1820 \u200D\u1820\u200D",
        "\u1857\u1843 \u1863\u1820 \u1876\u1820 \u1887\u1882 \u1820\u18A9",
        "\u1811\u1812 \u1800\u1820 \u1802 \u1803 \u1820\u1806\u1820",
    ];

    // For the kern test fonts (aat_fonts.py): the pairs each subtable kerns, marks between them, the state machine's T
    // and vowels (with a hyphen it steps back over), the glyphs it raises and drops across the line, and pairs none kerns.
    private static readonly string[] s_kernText =
    [
        "AVA VAV", "Tote To Yo. LT LV", "P, P. K, Ka", "avav ff", "Wa, We. Wx", "T\u0301o A\u0301V a\u0323v",
        "T-o Te-a", "TTo", "T\u0301o V\u0323", "abcd bcd", "ab\u0301cdx a\u0301b\u0323c", "Tea Toe Tab", "r, r. ro", "x", "",
    ];

    // For the kerx test fonts: each subtable's pairs (Y and Q and F reach the overflowing and cut lookup values), the
    // vowel machine with its reset, the backwards machine, the glyphs raised across the line, marks the anchor subtables
    // attach (one after a comma that fails to become the mark), what the kern table would kern, and pairs mirrored.
    private static readonly string[] s_kerxText =
    [
        "AVA VAV", "Tote To Tea Te-a Tx", "Wa We Wo Yo", "Ya Y. Pa P. Po", "Ka Ko Xa Xo Qa Za Yx", "Fa Fo La Lo F, L,",
        "a\u0300 a\u0323 a\u0301 o\u0301", "a,\u0300 b\u0300\u0323", "A\u0300 A\u0323 a A\u0300", "i\u0323 i\u0300\u0323",
        "bcd abcde", "T\u0301o b\u0301c", "xy AV", "\u0323A \u0300a", "x", "",
        // The same pairs mirrored, for right-to-left runs, whose glyphs are kerned in visual order.
        "oT eT aW aY .Y aK oK oF ,F aL eToT dcb",
    ];

    // For the morx and mort test fonts (aat_fonts.py): each subtable's state machine (rearranging p..q, r and v
    // stretches, substituting f..g and a marked h at the end, forming ligatures of x y z, x y and s t u with marks
    // between, inserting around m..n, n, i and k, and endlessly at Z and R), the features' glyphs (a to e, o, j, n), the
    // directions W..L and K..E run in, and texts with and without the glyphs that start each subtable, under four glyphs (where HarfBuzz looks
    // for them glyph by glyph) and over (where it keeps a set of the text's glyphs).
    private static readonly string[] s_morxText =
    [
        "pabq pabcdr pr pabcdv qab", "fg fxg hx hfg fh g", "h", "xyz x\u0301yz xy. xy x stu xxyz", "mn m n mxn i k m",
        "abcde onj", "LW WL KE EK ik", "ab", "abc", "abcd", "abcde", "mab", "aaaam", "x\u0301y\u0323 b",
        "pq\u0301 st\u0300u", "kk", "Z", "aZ", "R", "fg", "x yz", "xy", "pawbcq", "ea", "sttu", "tu", "gyy", "y", "gRy", "",
    ];

    private static readonly string[] s_languageText =
    [
        "\u015E\u015F \u0162\u0163 \u0218\u0219 \u021A\u021B", "l\u00B7l L\u00B7L \u0140l", "\u0145\u0146 \u013B\u013C \u0136\u0137",
        "ga \u0261 \u0251", "fi ffi",
    ];

    private static readonly string[] s_cjkText =
    [
        "\u6C49\u5B57\u6392\u7248\u6D4B\u8BD5", "\u4E2D\u6587\u65E5\u672C\u8A9E\uD55C\uAD6D\uC5B4", "\u300C\u6C38\u56FD\u4F53\u300D\uFF0C\u3002\u3001",
        "\u6C49\u5B57 ABC 123", "\u65E5\u672C\u8A9E\u306E\u30C6\u30AD\u30B9\u30C8", "\uD55C\uAD6D\uC5B4",
    ];

    // For the trak test fonts (aat_fonts.py): graphemes of a letter and its marks, which advance by the tracking once,
    // one that starts with a mark, spaces, and graphemes that go on with characters other than marks (an emoji modifier,
    // a second regional indicator, a halfwidth sound mark), which the font lacks.
    private static readonly string[] s_trakText =
    [
        "Wave AVATAR", "áḅc á̀", "́ab", "Ṭo", "ab cd", "a\U0001F3FBb \U0001F1EF\U0001F1F5ﾞc",
    ];

    private static readonly string[] s_emojiText =
    [
        "\U0001F600\U0001F44D\U0001F3FD❤️\U0001F389\U0001F308\U0001F525✨", "\U0001F44D\U0001F3FD", "❤️",
        "❤︎", "\U0001F44D‍\U0001F525", "a\U0001F600b", "✨✨",
    ];

    /// <summary><paramref name="first"/>, then <paramref name="repeated"/> <paramref name="count"/> times, then <paramref name="last"/>.</summary>
    private static string Repeat(string first, string repeated, int count, string last = "") =>
        first + string.Concat(Enumerable.Repeat(repeated, count)) + last;
}
