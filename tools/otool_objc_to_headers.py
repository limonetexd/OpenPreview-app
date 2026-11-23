#!/usr/bin/env python3
"""Turn `otool -oV <x86_64 Mach-O>` output into compact per-class interface listings.

Usage: otool_objc_to_headers.py <otool-oV.txt> <out.txt> <out.json>
Only reads text; never executes the target.
"""
import json
import re
import sys

src, out_txt, out_json = sys.argv[1:4]
lines = open(src, encoding="utf-8", errors="replace").read().splitlines()

classes, cats = {}, []
addr_to_name, cur_addr = {}, None
cur = None          # current record (class or category)
section = None      # which list we are inside
meta = False        # inside a metaclass (class methods)

def rec_for_name(name, kind):
    global cur
    if kind == "class":
        cur = classes.setdefault(name, {"name": name, "super": None, "protocols": [],
                                        "ivars": [], "props": [], "imethods": [], "cmethods": []})
    else:
        cur = {"name": name, "cls": None, "protocols": [], "props": [], "imethods": [], "cmethods": []}
        cats.append(cur)

mode = None
pending_super = None
for ln in lines:
    if ln.startswith("Contents of"):
        mode = "class" if "classlist" in ln else "cat" if "catlist" in ln else None
        cur, meta, section = None, False, None
        continue
    if mode is None:
        continue
    s = ln.strip()
    indent = len(ln) - len(ln.lstrip())
    if mode == "class" and re.match(r"^[0-9a-f]{16} 0x", ln):
        meta, pending_super, cur = False, None, None
        cur_addr = ln.split()[1]
        continue
    if mode == "class" and s.startswith("superclass") and indent == 4:
        m = re.search(r"_OBJC_CLASS_\$_(\S+)", s)
        if cur is None:
            pending_super = m.group(1) if m else ("@" + s.split()[1])
        continue
    if mode == "class" and s.startswith("Meta Class"):
        meta = True
        continue
    if mode == "cat" and re.match(r"^[0-9a-f]{16} 0x", ln):
        cur = None
        continue
    if s.startswith("name ") and section is None or (s.startswith("name ") and indent == 8 and mode == "class") or (mode == "cat" and s.startswith("name ") and indent == 4):
        nm = s.split()[-1]
        if mode == "class" and indent == 8:
            if not meta:
                rec_for_name(nm, "class")
                addr_to_name[cur_addr] = nm
                if pending_super:
                    cur["super"] = pending_super
            section = None
            continue
        if mode == "cat" and indent == 4:
            rec_for_name(nm, "cat")
            continue
    if mode == "cat" and s.startswith("cls ") and cur is not None and cur.get("cls") is None:
        m = re.search(r"_OBJC_CLASS_\$_(\S+)", s)
        cur["cls"] = m.group(1) if m else s.split()[-1]
        continue
    if s.startswith(("baseMethods", "instanceMethods", "classMethods")):
        section = "cmethods" if (meta or s.startswith("classMethods")) else "imethods"
        continue
    if s.startswith(("ivars", "Ivars")):
        section = "ivars"; continue
    if s.startswith(("baseProtocols", "protocols ")):
        section = "protocols"; continue
    if s.startswith(("baseProperties", "instanceProperties")):
        section = "props"; continue
    if cur is None or section is None:
        continue
    if section in ("imethods", "cmethods") and s.startswith("name ") and indent >= 8:
        sel = s.split(maxsplit=2)[-1]
        if (mode == "class" and indent == 12) or (mode == "cat" and indent == 8):
            cur[section].append(sel)
    elif section == "ivars" and s.startswith("name ") and "ivars" in cur:
        cur["ivars"].append(s.split()[-1])
    elif section == "ivars" and s.startswith("type ") and "ivars" in cur and cur["ivars"]:
        cur["ivars"][-1] += " : " + s.split(maxsplit=2)[-1]
    elif section == "props" and s.startswith("name "):
        cur["props"].append(s.split()[-1])
    elif section == "protocols" and s.startswith("name ") and indent <= 20:
        p = s.split()[-1]
        if p not in cur["protocols"]:
            cur["protocols"].append(p)

for c in classes.values():
    if c["super"] and c["super"].startswith("@"):
        c["super"] = addr_to_name.get(c["super"][1:], c["super"])
    for k in ("imethods", "cmethods", "props", "ivars"):
        c[k] = list(dict.fromkeys(c[k]))

with open(out_txt, "w") as f:
    for c in sorted(classes.values(), key=lambda c: c["name"]):
        f.write(f"@interface {c['name']} : {c['super']}"
                + (f" <{', '.join(c['protocols'])}>" if c["protocols"] else "") + "\n")
        for i in c["ivars"]:
            f.write(f"  ivar {i}\n")
        for p in c["props"]:
            f.write(f"  @property {p}\n")
        for m in c["cmethods"]:
            f.write(f"  + {m}\n")
        for m in c["imethods"]:
            f.write(f"  - {m}\n")
        f.write("@end\n\n")
    for c in cats:
        f.write(f"@interface {c.get('cls')} ({c['name']})\n")
        for m in c["cmethods"]:
            f.write(f"  + {m}\n")
        for m in c["imethods"]:
            f.write(f"  - {m}\n")
        f.write("@end\n\n")
json.dump({"classes": classes, "categories": cats}, open(out_json, "w"), indent=1)
print(len(classes), "classes", len(cats), "categories",
      sum(len(c["imethods"]) + len(c["cmethods"]) for c in classes.values()), "class methods")
