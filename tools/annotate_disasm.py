#!/usr/bin/env python3
"""Annotate `otool -tV` x86_64 output with selector names, cfstrings and double constants.

Usage: annotate_disasm.py <thin-macho> <otool-tV.txt> <otool-oV.txt> <out.txt>
Reads files only; never runs the target.
"""
import re
import struct
import subprocess
import sys

binpath, disasm, objc, out = sys.argv[1:5]
data = open(binpath, "rb").read()

# Segment and section map for vmaddr -> file offset.
segs = []
for blk in subprocess.run(["otool", "-l", binpath], capture_output=True, text=True).stdout.split("Load command"):
    if "cmd LC_SEGMENT_64" in blk:
        g = lambda k: int(re.search(rf"\b{k} (0x[0-9a-f]+|\d+)", blk).group(1), 0)
        segs.append((g("vmaddr"), g("vmsize"), g("fileoff")))

def foff(va):
    for v, s, f in segs:
        if v <= va < v + s:
            return f + va - v
    return None

def cstr(va):
    o = foff(va)
    if o is None:
        return None
    end = data.find(b"\0", o)
    return data[o:end].decode("utf-8", "replace")

def q(va):
    o = foff(va)
    return struct.unpack_from("<Q", data, o)[0] if o is not None and o + 8 <= len(data) else None

# Selector refs from otool -oV.
selrefs = {}
mode = None
_sec = subprocess.run(["otool", "-l", binpath], capture_output=True, text=True).stdout
_m = re.search(r"sectname __objc_selrefs\n\s+segname \S+\n\s+addr (0x[0-9a-f]+)", _sec)
sel_base = int(_m.group(1), 16)
sel_i = 0
for ln in open(objc, errors="replace"):
    if ln.startswith("Contents of"):
        mode = "sel" if "__objc_selrefs" in ln else None
        continue
    if mode == "sel":
        m = re.match(r"\s*(?:0x)?([0-9a-f]+)\s+(?:__TEXT:__objc_methname:)?(.+)$", ln.strip())
        if m:
            selrefs[sel_base + 8 * sel_i] = m.group(2).strip()
            sel_i += 1

def describe(va):
    if va in selrefs:
        return "sel " + selrefs[va]
    # CFString: {isa, flags, char*, len}
    p = q(va + 16) if q(va) is not None else None
    if p is not None and not (p >> 63):
        p &= 0xFFFFFFFFF  # chained-fixup rebase: low 36 bits hold the target
        if p < 0x100000000:
            p += 0x100000000
    s = None
    if p and foff(p) is not None:
        s = cstr(p)
        if s and len(s) < 200 and s.isprintable():
            ln = q(va + 24)
            if ln == len(s.encode()):
                return f'@"{s}"'
    return None

lines = open(disasm, errors="replace").read().splitlines()
addr_re = re.compile(r"^([0-9a-f]{16})\s+(\S+)\s+(.*)$")
with open(out, "w") as f:
    parsed = [addr_re.match(l) for l in lines]
    for i, l in enumerate(lines):
        m = parsed[i]
        note = ""
        if m:
            nxt = next((parsed[j] for j in range(i + 1, min(i + 4, len(lines))) if parsed[j]), None)
            r = re.search(r"(-?0x[0-9a-f]+)\(%rip\)", m.group(3))
            if r and nxt:
                target = int(nxt.group(1), 16) + int(r.group(1), 16)
                op = m.group(2)
                if op.startswith(("movsd", "addsd", "mulsd", "subsd", "divsd", "ucomisd", "comisd", "maxsd", "minsd", "movapd", "movq")) and "xmm" in m.group(3):
                    v = q(target)
                    if v is not None:
                        note = f"  ;; double {struct.unpack('<d', struct.pack('<Q', v))[0]!r}"
                else:
                    d = describe(target)
                    if d is None and op.startswith("lea"):
                        d = describe(target)
                    if d:
                        note = f"  ;; {d}"
        f.write(l + note + "\n")
print("selrefs", len(selrefs))
