"""Generates SyllableMachines.g.cs, the state machines that split text into syllables for the syllabic shapers.

Run from the repository root with the src directory of an unpacked HarfBuzz source of the version named below:

    python3 -I src/Cis.Text/Shaping/make_syllable_machines.py /path/to/harfbuzz/src

HarfBuzz writes each machine as a Ragel scanner (hb-ot-shaper-*-machine.rl) and ships the C that Ragel compiles it
to (hb-ot-shaper-*-machine.hh). This reads the compiled tables from the .hh, so no Ragel is needed, and the scanner's
actions too: they are checked against the few kinds of action Ragel's scanners use (see SyllableMachine), and any
other stops the script. The tables are copied as they are; SyllableMachine runs them as Ragel's table-driven C does.
"""

import os
import re
import sys

VERSION = "14.6.0"
HERE = os.path.dirname(os.path.abspath(__file__))
OUTPUT = os.path.join(HERE, "SyllableMachines.g.cs")

# The machines the shapers use, by HarfBuzz's name, with the C# name of the machine.
MACHINES = [("khmer", "Khmer"), ("myanmar", "Myanmar")]

# The kinds of action, as SyllableMachine.ActionKind numbers them.
TOKEN_END, TOKEN_END_ACT, FOUND_BEFORE, FOUND_THROUGH, FOUND_AT_TOKEN_END, FOUND_BY_ACT = range(1, 7)
BROKEN = 0x10


def table(text, machine, name):
    match = re.search(r"static const (?:unsigned )?(char|short) _%s_syllable_machine_%s\[\] = \{(.*?)\};" % (machine, name),
                      text, re.S)
    if not match:
        raise SystemExit("%s: no table %s" % (machine, name))
    values = [int(v.rstrip("u")) for v in match.group(2).replace("\n", " ").split(",") if v.strip()]
    limit = 0x7FFF if match.group(1) == "short" else 0xFF
    if any(v < 0 or v > limit for v in values):
        raise SystemExit("%s: %s has values out of range" % (machine, name))
    return values


def constant(text, machine, name):
    return int(re.search(r"static const int %s_syllable_machine_%s = (\d+);" % (machine, name), text).group(1))


def syllable_types(text, machine):
    body = re.search(r"enum %s_syllable_type_t \{(.*?)\};" % machine, text, re.S).group(1)
    return [t.strip() for t in body.split(",") if t.strip()]


def found(statement, types):
    """The syllable type a found_syllable statement records, with the broken flag if it sets it."""
    match = re.fullmatch(r"found_syllable \((\w+)\);( buffer->scratch_flags \|= HB_BUFFER_SCRATCH_FLAG_HAS_BROKEN_SYLLABLE;)?",
                         statement)
    if not match:
        raise SystemExit("unknown statement: " + statement)
    return types.index(match.group(1)) | (BROKEN if match.group(2) else 0)


def state_actions(text, machine, name, statement):
    """The actions run on entering or leaving a state, which must all be the one statement Ragel's scanners use."""
    match = re.search(r"switch \( _%s_syllable_machine_%s\[cs\] \) \{(.*?)\n\t\}" % (machine, name), text, re.S)
    cases = re.findall(r"case (\d+):\s*\{(.*?)\}\s*break;", re.sub(r"#line[^\n]*\n", "", match.group(1)), re.S)
    if len(cases) != 1 or cases[0][1].strip() != statement:
        raise SystemExit("%s: unexpected %s" % (machine, name))
    values = table(text, machine, name)
    if any(v not in (0, int(cases[0][0])) for v in values):
        raise SystemExit("%s: %s names an action it hasn't" % (machine, name))
    return [1 if v else 0 for v in values]


def cases(body):
    """The (number, code) of each "case N: {code} break;" of a switch body, matching braces."""
    result = []
    i = 0
    while i < len(body):
        m = re.compile(r"\s*case (\d+): ").match(body, i)
        if not m:
            raise SystemExit("unexpected code: " + body[i:i + 60])
        number = int(m.group(1))
        i = m.end()
        if body[i] != "{":
            raise SystemExit("unexpected code: " + body[i:i + 60])
        depth = 0
        start = i
        while True:
            depth += {"{": 1, "}": -1}.get(body[i], 0)
            i += 1
            if depth == 0:
                break
        code = body[start:i]
        # A case may run two blocks: an action and the act it sets.
        m = re.compile(r" ?(\{act = \d+;\})").match(body, i)
        if m:
            code += m.group(1)
            i = m.end()
        m = re.compile(r" break;").match(body, i)
        if not m:
            raise SystemExit("unexpected code: " + body[i:i + 60])
        i = m.end()
        result.append((number, code))
        while i < len(body) and body[i] == " ":
            i += 1
    return result


def actions(text, machine, types):
    """Each transition action, as kind | argument << 8; and each act's syllable type (0xFF where none)."""
    match = re.search(r"switch \( _%s_syllable_machine_trans_actions\[_trans\] \) \{(.*)\n\t\}\n\n_again:" % machine, text, re.S)
    body = re.sub(r"#line[^\n]*", "", match.group(1))
    body = re.sub(r"\s+", " ", body).strip()
    used = set(table(text, machine, "trans_actions"))
    # Ragel numbers the state actions with the rest; those numbers stay unused here.
    result = [None if a in used else 0 for a in range(max(used) + 1)]
    result[0] = 0
    acts = {}
    for number, code in cases(body):
        m = re.fullmatch(r"\{te = p\+1;\}", code)
        if m:
            result[number] = TOKEN_END
            continue
        m = re.fullmatch(r"\{te = p\+1;\}\{act = (\d+);\}", code)
        if m:
            result[number] = TOKEN_END_ACT | int(m.group(1)) << 8
            continue
        m = re.fullmatch(r"\{te = p;p--;\{ (.*) \}\}", code)
        if m:
            result[number] = FOUND_BEFORE | found(m.group(1), types) << 8
            continue
        m = re.fullmatch(r"\{te = p\+1;\{ (.*) \}\}", code)
        if m:
            result[number] = FOUND_THROUGH | found(m.group(1), types) << 8
            continue
        m = re.fullmatch(r"\{\{p = \(\(te\)\)-1;\}\{ (.*) \}\}", code)
        if m:
            result[number] = FOUND_AT_TOKEN_END | found(m.group(1), types) << 8
            continue
        m = re.fullmatch(r"\{ switch\( act \) \{ (.*) \} \}", code)
        if m:
            for act, statement in cases(m.group(1)):
                inner = re.fullmatch(r"\{\{p = \(\(te\)\)-1;\} (.*) \}", statement)
                if not inner:
                    raise SystemExit("%s: unknown act %s: %s" % (machine, act, statement))
                acts[act] = found(inner.group(1), types)
            result[number] = FOUND_BY_ACT
            continue
        raise SystemExit("%s: unknown action %d: %s" % (machine, number, code))
    if None in result:
        raise SystemExit("%s: actions missing" % machine)
    act_table = [acts.get(a, 0xFF) for a in range(max(acts) + 1)] if acts else []
    for value in result:
        if value & 0xFF == TOKEN_END_ACT and value >> 8 not in acts:
            raise SystemExit("%s: act %d is set but never found" % (machine, value >> 8))
    return result, act_table


def rows(values, per_row=24):
    lines = []
    for i in range(0, len(values), per_row):
        lines.append("        " + ", ".join(str(v) for v in values[i:i + per_row]) + ",")
    return "\n".join(lines)


def pascal(name):
    return "".join(part[:1].upper() + part[1:] for part in name.split("_"))


def machine_code(text, machine, name):
    types = syllable_types(text, machine)
    trans_actions, acts = actions(text, machine, types)
    to_state = state_actions(text, machine, "to_state_actions", "ts = 0;")
    from_state = state_actions(text, machine, "from_state_actions", "ts = p;")
    start = constant(text, machine, "start")
    if constant(text, machine, "en_main") != start:
        raise SystemExit("%s: the main machine doesn't start at the start state" % machine)

    enum_members = "\n".join("    %s = %d," % (pascal(t[len(machine) + 1:]), i) for i, t in enumerate(types))
    spans = [
        ("TransKeys", "byte", table(text, machine, "trans_keys"),
         "The lowest and highest category each state has transitions for."),
        ("KeySpans", "byte", table(text, machine, "key_spans"), "How many categories each state's keys span."),
        ("IndexOffsets", "short", table(text, machine, "index_offsets"), "Where each state's transitions start in the indices."),
        ("Indices", "byte", table(text, machine, "indicies"),
         "Each state's transition for each category of its span, then for any other."),
        ("TransTargets", "byte", table(text, machine, "trans_targs"), "The state each transition goes to."),
        ("TransActions", "byte", table(text, machine, "trans_actions"), "The action each transition runs."),
        ("Actions", "ushort", trans_actions,
         "What each action does: its kind, and the syllable type (with the broken flag) or act number above it."),
        ("Acts", "byte", acts, "The syllable type (with the broken flag) each act number finds, 0xFF for none."),
        ("ToStateActions", "byte", to_state, "Whether entering each state clears the token start."),
        ("FromStateActions", "byte", from_state, "Whether leaving each state starts a token."),
        ("EofTransitions", "short", table(text, machine, "eof_trans"), "The transition each state takes at the end, plus 1; 0 for none."),
    ]
    properties = "\n\n".join(
        "    /// <summary>%s</summary>\n    private static ReadOnlySpan<%s> %s%s =>\n    [\n%s\n    ];" % (doc, kind, name, field, rows(values))
        for field, kind, values, doc in spans)
    arguments = ", ".join("%s%s" % (name, field) for field, _, _, _ in spans)
    return enum_members, f"""    /// <summary>HarfBuzz's <c>{machine}_syllable_machine</c>; it finds <see cref="{name}SyllableType"/>s.</summary>
    public static SyllableMachine {name} => new({arguments}, {start});

{properties}"""


def main():
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    src = sys.argv[1]
    with open(os.path.join(src, "hb-version.h"), encoding="utf-8") as f:
        version = re.search(r'#define HB_VERSION_STRING "([^"]+)"', f.read()).group(1)
    if version != VERSION:
        raise SystemExit("HarfBuzz %s, not %s" % (version, VERSION))

    enums = []
    machines = []
    for machine, name in MACHINES:
        with open(os.path.join(src, "hb-ot-shaper-%s-machine.hh" % machine), encoding="utf-8") as f:
            text = f.read()
        enum_members, code = machine_code(text, machine, name)
        enums.append(f"""/// <summary>The kinds of syllable <see cref="SyllableMachines.{name}"/> finds (HarfBuzz's <c>{machine}_syllable_type_t</c>).</summary>
internal enum {name}SyllableType : byte
{{
{enum_members}
}}""")
        machines.append(code)

    nl = "\n\n"
    text = f"""// <auto-generated>
// Generated by make_syllable_machines.py from the Ragel machines of HarfBuzz {VERSION} (hb-ot-shaper-*-machine.hh). Do not edit.
// HarfBuzz: see HARFBUZZ-LICENSE.
// </auto-generated>

namespace Cis.Text;

{nl.join(enums)}

/// <summary>The syllable machines of the syllabic shapers, as HarfBuzz's Ragel compiles them.</summary>
internal static class SyllableMachines
{{
{nl.join(machines)}
}}
"""
    with open(OUTPUT, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    print("%d machines" % len(MACHINES))
    return 0


if __name__ == "__main__":
    sys.exit(main())
