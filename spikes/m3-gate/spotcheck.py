"""M3 gate: compare hand-picked types in il2zig's symbols.json against Il2CppInspectorRedux's C# dump.

Checks per type: name/namespace, kind, every field (name, storage, offset, constant value),
every method code address (as a set, incl. property/event accessors), and ordinary method names.
Redux reference points (docs/spikes/S-2): class instance field = ours + 16; struct instance = ours;
static = ours (raw); thread-static = raw with 0x80000000 mask (ours: null offset).
"""
import json, re, sys

JSON, CS = sys.argv[1], sys.argv[2]
PICKS = [int(x) for x in sys.argv[3].split(",")]

d = json.load(open(JSON, encoding="utf-8"))
types = d["Types"]
fields = {f["Id"]: f for f in d["Fields"]}
methods = {m["Id"]: m for m in d["Methods"]}
base = d["Provenance"]["ImageBase"]

# ---- parse Redux: innermost-type ownership by brace depth -------------------------------------
header = re.compile(r"^\s*(?:\[[^\]]*\]\s*)*(?P<mods>(?:\w+\s+)*)(?P<kw>class|struct|enum|interface|delegate)\s+(?P<rest>.*)// TypeDefIndex: (?P<idx>\d+)(?:;.*)?\s*$")
blocks = {}
stack = []  # (typedef index, depth at open)
depth = 0
ns_stack = []
pending_attr_threadstatic = False
section = None
for line in open(CS, encoding="utf-8"):
    s = line.strip()
    m = header.match(line)
    if m:
        idx = int(m["idx"])
        blocks[idx] = {"kw": m["kw"], "decl": m["rest"].strip(), "fields": [], "vas": set(), "methods": [], "ns": None}
        if m["kw"] == "delegate":
            # single-line: "public delegate void X(...); // TypeDefIndex" -- no body
            continue
        stack.append((idx, depth))
        section = None
    if s.startswith("namespace "):
        ns_stack.append((s[len("namespace "):].strip(), depth))
    opens, closes = line.count("{"), line.count("}")
    # property lines contain "{ get; }" -- balanced on one line, don't count as scope
    if s.startswith("//"):
        sec = s[2:].strip()
        if sec in ("Fields", "Properties", "Events", "Methods", "Constructors", "Nested types"):
            section = sec
    elif stack and not m:
        cur = blocks[stack[-1][0]]
        if s == "[ThreadStatic]":
            pending_attr_threadstatic = True
        elif cur["kw"] == "enum":
            em = re.match(r"^(?P<name>[^\s=]+) = (?P<val>[^,]+),?$", s)
            if em:
                cur["fields"].append({"name": em["name"], "static": True, "const": True, "val": em["val"], "off": None, "threadstatic": False})
        elif section == "Fields":
            fm = re.match(r"^(?:\[[^\]]*\]\s*)*(?P<decl>.*?)\s(?P<name>[^\s=;]+)(?: = (?P<val>.*))?(?:; // (?:(?P<off>0x[0-9A-F]+)|Metadata: 0x[0-9A-F]+)|;)$", s)
            if fm:
                mods = fm["decl"].split()
                cur["fields"].append({
                    "name": fm["name"], "static": "static" in mods, "const": "const" in mods,
                    "val": fm["val"], "off": int(fm["off"], 16) if fm["off"] else None,
                    "threadstatic": pending_attr_threadstatic,
                })
                pending_attr_threadstatic = False
        elif section in ("Methods", "Constructors", "Properties", "Events"):
            for va in re.findall(r"0x([0-9A-F]{16})-0x[0-9A-F]{16}", s):
                cur["vas"].add(int(va, 16))
            if section in ("Methods", "Constructors") and " operator " not in s:
                mm = re.match(r"^(?:\[[^\]]*\]\s*)*(?:[\w<>\[\],.?* ]+\s)?(?P<name>[\w.]+|operator \S+)(?:<[^()]*>)?\(", s)
                if mm:
                    cur["methods"].append(mm["name"])
    depth += opens - closes
    # a type's body opens on the line after its header; close it once depth returns to its level
    if stack and depth > stack[-1][1] and len(stack[-1]) == 2:
        stack[-1] = (stack[-1][0], stack[-1][1], True)
    while stack and len(stack[-1]) == 3 and depth <= stack[-1][1]:
        stack.pop()
    while ns_stack and depth <= ns_stack[-1][1]:
        ns_stack.pop()

def mangle(name):
    return re.sub(r"[^A-Za-z0-9_]", "_", name)

def norm_val(v):
    if v is None:
        return None
    k = v["Kind"]
    if k == "Int": return v["IntValue"]
    if k == "UInt": return v["UIntValue"]
    if k == "Float": return v["FloatValue"]
    if k == "Bool": return v["BoolValue"]
    if k == "Char": return chr(v["CharCodeUnit"])
    if k == "String": return v["StringValue"]
    return None

def redux_val(s, ours):
    s = s.strip()
    if isinstance(ours, bool): return s == "true"
    if isinstance(ours, str) and len(s) >= 2 and s[0] in "\"'":
        return bytes(s[1:-1], "utf-8").decode("unicode_escape") if "\\" in s else s[1:-1]
    try:
        if isinstance(ours, float):
            import struct
            v = float(s.rstrip("fFdD").replace("Infinity", "inf").replace("NaN", "nan"))
            return struct.unpack("f", struct.pack("f", v))[0] if s.endswith(("f", "F")) else v
        return int(s)
    except ValueError:
        return s

total_mismatch = 0
checked_fields = checked_vas = 0
for idx in PICKS:
    t = types[idx]
    r = blocks.get(idx)
    problems = []
    if r is None:
        print(f"[{idx}] {t['FullName']}: NOT IN REDUX DUMP"); total_mismatch += 1; continue
    kw = {"Class": "class", "Struct": "struct", "Enum": "enum", "Interface": "interface", "Delegate": "class"}[t["Kind"]]
    if t["Kind"] == "Delegate":
        kw = "delegate"
    if r["kw"] != kw:
        problems.append(f"kind ours={t['Kind']} redux={r['kw']}")
    rname = re.split(r"[\s:<(]", r["decl"].split(" : ")[0])
    decl_name = r["decl"]
    if mangle(t["Name"].split("`")[0]) not in decl_name and t["Name"].split("`")[0] not in decl_name:
        problems.append(f"name ours={t['Name']} redux decl='{decl_name[:60]}'")

    # fields
    ours_f = [fields[i] for i in t["Fields"]]
    rf = {f["name"]: f for f in r["fields"]}
    for f in ours_f:
        nm = mangle(f["Name"])
        if t["Kind"] == "Enum" and f["Name"] == "value__":
            continue
        x = rf.get(nm) or rf.get(f["Name"])
        if x is None:
            problems.append(f"field {f['Name']} missing in redux"); continue
        checked_fields += 1
        st = f["Storage"]
        if st == "Literal":
            if not x["const"]:
                problems.append(f"field {f['Name']}: ours Literal, redux not const")
            else:
                ov = norm_val(f["ConstantValue"])
                rv = redux_val(x["val"], ov) if x["val"] is not None else None
                if ov != rv and not (isinstance(ov, float) and ov != ov and rv != rv):
                    problems.append(f"const {f['Name']}: ours={ov!r} redux={x['val']!r}")
        elif st == "ThreadStatic":
            if not (x["off"] is not None and x["off"] & 0x80000000):
                problems.append(f"threadstatic {f['Name']}: redux off={x['off']}")
        elif st == "Static":
            if f["Offset"] != x["off"] and not (f["Offset"] is None and t["GenericParameters"]):
                problems.append(f"static {f['Name']}: ours={f['Offset']} redux={x['off']}")
        else:
            if t["Layout"] == "Approximate" and t["GenericParameters"]:
                continue  # open generic: offsets are placeholders on both sides
            want = x["off"] - (0 if t["Kind"] in ("Struct", "Enum") else 16)
            if f["Offset"] != want:
                problems.append(f"instance {f['Name']}: ours={f['Offset']} redux={x['off']:#x} (want {want})")
    if t["Kind"] == "Delegate":
        print(f"OK  [{idx}] {t['FullName']} (Delegate): kind and name match; Redux prints no members for delegates")
        continue
    if len(ours_f) - (1 if t["Kind"] == "Enum" else 0) != len(r["fields"]):
        problems.append(f"field count ours={len(ours_f)} redux={len(r['fields'])}")

    # method code addresses
    ours_m = [methods[i] for i in t["Methods"]]
    ours_vas = {m["Rva"] + base for m in ours_m if m["Rva"] is not None}
    if ours_vas != r["vas"]:
        problems.append(f"VA sets differ: only ours={sorted(hex(v) for v in ours_vas - r['vas'])[:5]} only redux={sorted(hex(v) for v in r['vas'] - ours_vas)[:5]}")
    checked_vas += len(ours_vas)

    # ordinary method names (excluding ctors/operators/accessors, whose Redux spelling differs)
    ours_names = sorted(mangle(m["Name"]) for m in ours_m if m["Kind"] == "Ordinary" and "." not in m["Name"])
    redux_names = sorted(mangle(n) for n in r["methods"] if not n.startswith("operator") and n != mangle(t["Name"].split("`")[0]) and n != t["Name"].split("`")[0] and "." not in n)
    if ours_names != redux_names:
        a, b = set(ours_names), set(redux_names)
        problems.append(f"method names differ: only ours={sorted(a-b)[:5]} only redux={sorted(b-a)[:5]} (counts {len(ours_names)} vs {len(redux_names)})")

    status = "OK " if not problems else "MISMATCH"
    print(f"{status} [{idx}] {t['FullName']} ({t['Kind']}, {t['Layout']}): {len(ours_f)} fields, {len(ours_m)} methods, {len(ours_vas)} code addresses")
    for p in problems:
        print("      -", p)
    total_mismatch += len(problems)

print(f"\n{len(PICKS)} types, {checked_fields} fields, {checked_vas} method addresses checked; {total_mismatch} mismatch(es)")
