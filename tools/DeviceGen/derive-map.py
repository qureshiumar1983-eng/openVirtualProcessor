#!/usr/bin/env python3
"""Make the map of a model that was not swept from the map of a sibling that was. Say so where the model is documented.

  derive-map.py <from.map> <Class> <out.map> --outputs N     an HD-MD matrix with fewer outputs
  derive-map.py <from.map> <Class> <out.map> --drop REGEX    a model without some of the parts

The rule for outputs was checked on the models that were swept: HD-MD4X4 derived this way from HD-MD8X8 is the HD-MD4X4 of the sweep.
"""
import re, sys
src, cls, out, how, arg = sys.argv[1:]
rows = [l.rstrip('\n').split('\t') for l in open(src) if l[0] != '#']; keep = []
was = max((int(r[2]) for r in rows if r[0] == 'O'), default=0)
for r in rows:
    if how == '--drop':
        if re.search(arg, r[1]): continue
        if r[:2] == ['C', 'IROutputPorts'] and cls == 'DmRmcScalerC': r[2] = '1'
    else:
        n = int(arg); m = re.search(r'(?:^|\.)HdmiOutputs\[(\d+)\]', r[1])
        if m and int(m[1]) > n: continue
        a = re.match(r'AuxiliaryOutputs\[(\d+)\]', r[1])   # their components follow those of the outputs
        if a and r[0] in 'TF' and r[2].startswith('c02.'): r[2] = re.sub(r'^c02\.c([0-9A-F]{2})', lambda m: f'c02.c{int(m[1], 16) - was + n:02X}', r[2])
    keep.append(r)
with open(out, 'w', newline='\n') as o:
    o.write(f'# {cls}: NOT swept. Made by tools/DeviceGen/derive-map.py from {src.split("/")[-1]} ({how} {arg}).\n')
    for r in keep: o.write('\t'.join(r) + '\n')
print(cls, len(keep), 'lines')
