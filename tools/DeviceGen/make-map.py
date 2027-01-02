#!/usr/bin/env python3
"""Condense a CIP probe sweep (tools/CipProbeSweep) into a device map for OpenVP.

  make-map.py <run folder> <out.map> [events.json]

Reads joinmap.json, and for the events raw/feedback.json or an events.json made from it. The format is described in
src/OpenVP.SimplSharp/MappedDevice.cs (DeviceMap). A sweep with -Sample tests the first ports and the last of a set: the
ones between are filled in only where the last one is exactly where the first two say it should be.
"""
import collections, json, os, re, sys

KIND = {'digital': 'd', 'analog': 'a', 'serial': 's'}
SKIP = re.compile(r'^(ComPorts|IROutputPorts)\[\d+\]\.')   # OpenVP has its own COM and IR ports

def events_of(run, given, cls):
    if given: return {p: [tuple(x) for x in v] for p, v in json.load(open(given)).get(cls, {}).items()}
    f = os.path.join(run, 'raw', 'feedback.json')
    if not os.path.exists(f): return {}
    seen = {}
    for b in json.load(open(f, encoding='utf-8-sig')):
        last = None
        for l in b['printed']:
            m = re.match(r'EVENT (\S+) ?(.*)$', l)
            if m: last = (m[1], re.sub(r'UserSpecifiedObject=\S*|\(no feedback changed\)', '', m[2]).strip()); continue
            m = re.match(r'\s+(\S+): ', l)
            if m and last: seen.setdefault(m[1], collections.Counter())[last] += 1
    return {p: [(e, a, n) for (e, a), n in c.most_common(4)] for p, c in seen.items()}

def split(join):
    comp, _, tail = join.rpartition('.')
    return [int(c[1:], 16) for c in comp.split('.')] if comp else [], tail[0], int(tail[1:])

def joined(comp, k, n): return ''.join(f'c{c:02X}.' for c in comp) + f'{k}{n}'

def fill(rows):
    """rows: path -> (join, rest). Add what -Sample left out, one index at a time. Returns how many, and what didn't fit."""
    added, odd = 0, set()
    for level in range(3):
        groups = collections.defaultdict(dict)
        for path, (join, rest) in rows.items():
            idx = [m for m in re.finditer(r'\[(\d+)\]', path)]
            if len(idx) > level:
                m = idx[level]; groups[(path[:m.start()], path[m.end():])][int(m[1])] = (join, rest)
        size = collections.defaultdict(int)
        for (head, _), g in groups.items(): size[head] = max(size[head], max(g))
        for (head, tail), g in groups.items():
            top = size[head]
            if top <= 3 or len(g) >= top or not {1, top} <= set(g): continue
            a, z = split(g[1][0]), split(g[top][0])
            if 2 in g: b = split(g[2][0])
            else:   # the processor dropped an update while port 2 was tested: the first and the last still fix the step
                gap = [(y - x) / (top - 1) for x, y in zip(a[0] + [a[2]], z[0] + [z[2]])]
                if len(a[0]) != len(z[0]) or any(d != int(d) for d in gap): odd.add(head + '[]' + tail); continue
                b = ([x + int(d) for x, d in zip(a[0], gap)], a[1], a[2] + int(gap[-1]))
            if a[1] != b[1] or len(a[0]) != len(b[0]): odd.add(head + '[]' + tail); continue
            at = lambda i: ([x + (y - x) * (i - 1) for x, y in zip(a[0], b[0])], a[1], a[2] + (b[2] - a[2]) * (i - 1))
            if at(top) != z or any(at(i) != split(g[i][0]) for i in g): odd.add(head + '[]' + tail); continue
            for i in range(2, top):
                if i not in g: rows[f'{head}[{i}]{tail}'] = (joined(*at(i)), g[1][1]); added += 1
    return added, sorted(odd)

# Seen too few times to outvote the late prints: the same property's event on the other AirMedia model, which saw it cleanly.
SETTLED = {('Am3200', 'AirMedia.CanvasOptionsFeedback'): ('AirMedia', 'AirMediaChange', 291, 0),
           ('DmRmc4kzScalerC', 'Scaler.ColorSpaceModeFeedback'): ('Scaler', 'OutputChange', 14, 0),
           ('Am3100', 'HdmiOut.ConnectedDevice.Manufacturer'): ('HdmiOut.ConnectedDevice', 'DeviceInformationChange', 1, 0)}
# Models that share their classes: an event the sweep of one missed is taken from the other.
SIBLING = {'Am3200': ['Am3100'], 'Am3100': ['Am3200'], 'HdMd4x24kzE': ['HdMd4x44kzE', 'HdMd8x84kzE'], 'HdMd4x44kzE': ['HdMd8x84kzE', 'HdMd4x24kzE'],
           'HdMd8x84kzE': ['HdMd4x44kzE', 'HdMd4x24kzE'], 'DmNax4Zsp': ['DmNax8Zsa'], 'DmNaxAudIoCommercial': ['DmNax8Zsa']}
# Missed in both sweeps: the number the SDK publishes under the property's name. Not observed.
NAMED = {'AirMedia.Administration.InfrastructureModeEnabledFeedback': ('AirMedia', 'AirMediaChange', 287, 0),
         'AirMedia.DisplayControl.LoginCodeDisplayDisableFeedback': ('AirMedia', 'AirMediaChange', 179, 0),
         'AirMedia.ForceSecureLandingPageDisabledFeedback': ('AirMedia', 'AirMediaChange', 297, 0),
         'AirMedia.RebootRequiredFeedback': ('AirMedia', 'AirMediaChange', 279, 0),
         'HdmiIn.VideoAttributes.HdcpActiveFeedback': ('HdmiIn.VideoAttributes', 'AttributeChange', 8, 0)}

def stream(part, **ids): return {f'{part}.{k}': (part, 'OutputStreamChange', v, 0) for k, v in ids.items()}

NAMED_FOR = {'HdWp4k401C': {**stream('Outputs.HDBTOut', DisabledByHdcpFeedback=2, OutputEnabledFeedback=16, TransmittingFeedback=14),
                            **stream('Outputs.HdmiOut', OutputDisabledFeedback=17, VideoOutputTimeoutDisabledFeedback=21),
                            'Outputs.HdmiOut.VideoAttributes.InterlacedFeedback': ('Outputs.HdmiOut.VideoAttributes', 'AttributeChange', 1, 0),
                            'TextProperties.DisableFeedback': ('TextProperties', 'OverlayPropertiesChange', 2, 0)},
             'DmTx4kz302C': {**stream('DmOutput', HotplugDetectedFeedback=22), 'UsbPort.DeviceDetectedFeedback': ('UsbPort', 'UsbHidChange', 2, 0)},
             'DmRmc4kzScalerC': {**stream('HdmiOutput', DisabledFeedback=32), 'HdmiIn.SourcePriorityFeedback': ('HdmiIn', 'InputStreamChange', 29, 0),
                                 'DmInput.VideoAttributes.HdcpActiveFeedback': ('DmInput.VideoAttributes', 'AttributeChange', 8, 0)},
             'CenOdtCPoe': {'OrWhenVacatedFeedback': ('Device', 'CenOccupancySensorChange', 16, 0),
                            'RoomIsDarkFeedback': ('Device', 'BaseEvent', 30, 0),
                            'RawOccupancyDetectedByUltrasonicSensorFeedback': ('Device', 'BaseEvent', 6, 0)},
             'CrestronConnectedDisplayV2': {'Power.PowerOffFeedback': ('Device', 'BaseEvent', 3, 0)}}

def assign(seen, back):
    """Which event tells of which feedback. A processor prints now and then an event late, under the next property tested, so the
    counts are pooled over the ports of a set, and an event another property has a better claim to gives way to one that is its own."""
    plain = lambda p: re.sub(r'\[\d+\]', '[]', p)
    pool = collections.defaultdict(collections.Counter)
    for p, l in seen.items():
        p = re.sub(r'^Device\.', '', p); idx = re.findall(r'\[(\d+)\]', p)
        if p not in back: continue
        for e, args, n in l:
            i = re.search(r'EventId=(\d+)', args); x = re.search(r'Index=(\d+)', args); part, _, name = e.rpartition('.')
            if not i: continue
            x = int(x[1]) if x else 0; eidx = re.findall(r'\[(\d+)\]', part)
            if eidx != idx[:len(eidx)]: continue     # another port's event: late
            pool[plain(p)][plain(part), name, int(i[1]), 'port' if idx and x == int(idx[-1]) else x] += n
    best = {}                                        # event -> the property seen with it most
    for p, c in pool.items():
        for e, n in c.items():
            if n > best.get(e, (0, ''))[0]: best[e] = (n, p)
    pick = {}
    for p, c in pool.items():
        top, n = c.most_common(1)[0]
        own = [e for e, k in c.most_common() if best[e][1] == p and k * 2 >= n]
        pick[p] = own[0] if best[top][1] != p and own else top
    shared = collections.defaultdict(list)
    for p, e in pick.items(): shared[e].append(p)
    for e, l in shared.items():
        if len(l) > 1: print('  shared', e[1:], *(f'{p}({pool[p][e]}/{sum(pool[p].values())})' for p in l))
    ev = {}
    for p in back:
        e = pick.get(plain(p))
        if not e: continue
        it = iter(re.findall(r'\[(\d+)\]', p)); part = re.sub(r'\[\]', lambda _: f'[{next(it)}]', e[0])
        ev[p] = (part, e[1], e[2], int(re.findall(r'\[(\d+)\]', p)[-1]) if e[3] == 'port' else e[3])
    return ev

def routes(m):
    """A switcher's inputs and outputs by the number a video route uses, with the inputs -Sample left out."""
    ins, outs = {}, {}
    for t in m['toDevice']:
        j = re.fullmatch(r'a(\d+)', t['join'])
        if not t['property'].endswith('.VideoOut') or not j: continue
        outs[t['property'][:-len('.VideoOut')]] = int(j[1])
        for v in t['values']:
            if v.get('set') and '[' in v['set'] and str(v['wire']).isdigit(): ins[v['set']] = int(v['wire'])
    for r in m.get('fromDeviceRoutes') or ():
        for v in r['values']:
            if '[' in v['reads']: ins.setdefault(v['reads'], v['sent'])
    sets = collections.defaultdict(dict)
    for p, n in ins.items(): sets[p[:p.index('[')]][int(re.search(r'\[(\d+)\]$', p)[1])] = n
    for name, d in sets.items():
        if len({n - i for i, n in d.items()}) == 1:
            for i in range(1, max(d) + 1): ins.setdefault(f'{name}[{i}]', i + d[max(d)] - max(d))
    return ins, outs

def main(run, out, given=None):
    m = json.load(open(os.path.join(run, 'joinmap.json'), encoding='utf-8-sig')); cls = m['device']['class']
    sent, back = {}, {}
    only_off = {t['join'] for t in m['toDevice'] if [(v.get('set'), str(v['wire'])) for v in t['values']] == [(None, 'false')]}
    per_window = collections.defaultdict(dict)    # SetVideoSource(index, enum): the numbers of the enum, whichever index they were tried on
    for t in m['toDevice']:
        if t['property'].endswith('(index, enum)'):
            for v in t['values']: per_window[t['property']][v['set'].split(', ')[1]] = v['wire']
    for t in m['toDevice']:
        p = t['property']
        if SKIP.match(p) or not re.fullmatch(r'(c[0-9A-F]{2}\.)*[das]\d+', t['join']): continue
        vals = [v for v in t['values'] if v.get('set') is not None]
        names = {v['set']: v['wire'] for v in vals if t['kind'] == 'analog' and not re.fullmatch(r'\d+', v['set']) and ',' not in v['set'] and v['set'] != 'none' and '[' not in v['set']}
        mode = 'call' if not vals else 'set'
        if p in per_window:
            for v in t['values']: sent[p[:-len('(index, enum)')] + f"({v['set'].split(', ')[0]})"] = (t['join'], 'set\t' + '|'.join(f'{k}={w}' for k, w in per_window[p].items()))
            continue
        if mode == 'call' and t['join'] in only_off: mode = 'on' if str(vals or t['values'][0]['wire']) == 'true' else 'off'   # a relay: one call closes, another opens
        if p not in sent: sent[p] = (t['join'], mode + ('\t' + '|'.join(f'{k}={w}' for k, w in names.items()) if names else ''))
    for f in m['fromDevice']:
        for p in f['properties']:
            p = re.sub(r'^Device\.', '', p)
            if not SKIP.match(p): back.setdefault(p, (f['join'], ''))
    sent = {re.sub(r'^Device\.', '', p): v for p, v in sent.items()}
    for p, (join, _) in sent.items():   # a relay reports its state on the join that sets it (seen on relay 1)
        if re.fullmatch(r'RelayPorts\[\d+\]\.State', p) and back.get('RelayPorts[1].State', ('',))[0] == sent['RelayPorts[1].State'][0]: back.setdefault(p, (join, ''))
    a1, o1 = fill(sent); a2, o2 = fill(back)
    ev = assign(events_of(run, given, cls), back)
    for other in SIBLING.get(cls, ()):
        f = os.path.join(os.path.dirname(out), other + '.map')
        for l in open(f) if os.path.exists(f) else ():
            c = l.rstrip('\n').split('\t')
            if c[0] == 'E' and c[1] in back and c[1] not in ev: ev[c[1]] = (c[2], c[3], int(c[4]), int(c[5]))
    ev.update({p: e for p, e in {**NAMED, **NAMED_FOR.get(cls, {})}.items() if p in back and p not in ev})
    ev.update({p: e for (c, p), e in SETTLED.items() if c == cls and p in back})
    ins, outs = routes(m)
    for p, n in outs.items():   # seen for these joins in every switcher's sweep, as an event in which no feedback changed
        if p + '.VideoOutFeedback' in back and p + '.VideoOutFeedback' not in ev: ev[p + '.VideoOutFeedback'] = ('Device', 'DMSystemChange', 186, n)
    ports = collections.Counter()                 # OpenVP's own ports: only how many
    for n, i in re.findall(r'\b(ComPorts|IROutputPorts)\[(\d+)\]', open(os.path.join(run, 'raw', 'pslist.txt'), encoding='utf-8-sig').read()): ports[n] = max(ports[n], int(i))
    with open(out, 'w', newline='\n') as o:
        o.write(f"# {cls}: joins as a {re.sub(r'^.*: ', '', m['processor']) if isinstance(m['processor'], str) else 'processor'} uses them. Made by tools/DeviceGen/make-map.py from {os.path.basename(os.path.normpath(run))}.\n")
        for p in sorted(sent): o.write(f'T\t{p}\t{sent[p][0]}\t{sent[p][1]}\n')
        for p in sorted(back): o.write(f'F\t{p}\t{back[p][0]}\n')
        for n in sorted(ports): o.write(f'C\t{n}\t{ports[n]}\n')
        for k, d in (('I', ins), ('O', outs)):
            for p in sorted(d, key=d.get): o.write(f'{k}\t{p}\t{d[p]}\n')
        for p in sorted(ev):
            if p in back: o.write('E\t%s\t%s\t%s\t%d\t%d\n' % ((p,) + ev[p]))
    print(f"{cls}: {len(sent)} sent, {len(back)} reported, {sum(1 for p in ev if p in back)} events; filled in {a1}+{a2}; not filled {(o1 + o2)[:12]}{len(o1 + o2)}")

main(*sys.argv[1:])
