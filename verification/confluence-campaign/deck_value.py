"""What the charging deck gives the fleet: group D against group C, pair by pair, from the flight records.

  python deck_value.py <campaign folder> <out.json>

For every pair (weather, seed): people served, how long the aircraft searched, flew or stood, how long the boat worked for the aircraft, energy that reached the battery.
Gain is what the aircraft reports after take-off, so the take-off is already paid. A pair without a charge differs only by the requests themselves.
"""
import collections, concurrent.futures as cf, glob, gzip, json, os, re, sys

def flight(path):
    n, why, gain, given = collections.Counter(), collections.Counter(), 0.0, {}
    for line in open(path + '/events.jsonl', encoding='utf-8-sig'):
        e = json.loads(line); text = e['Text']
        if e['Kind'] == 'deck' and (m := re.search(r'([\d.]+) Wh over all', text)): given[0] = max(given.get(0, 0), float(m[1]))
        if not text.startswith('dock '): continue
        word = text.split(); n[word[1]] += 1
        if word[1] == 'Rejected': why[' '.join(w for w in word[2:] if '=' not in w)[:60] or '-'] += 1
        if m := re.search(r'gainedWh=(-?[\d.]+)', text): gain += float(m[1])
    air, boat = collections.Counter(), collections.Counter()
    for line in gzip.open(path + '/frames.jsonl.gz', 'rt', encoding='utf-8'):
        i = line.find('"T":'); t = float(line[i + 4:line.find(',', i)])
        if t % 4: continue
        for v in json.loads(line)['Vehicles']:
            d = v['Detail']
            if v['Id'] == 'cf-demirag': air['stands' if v['Position']['Z'] - (v['GroundZ'] or 0) < 2.5 or d['Activity'] == 'Ready' else 'search' if d['Activity'] in ('Search', 'LookCloser', 'Patrol', 'LookForPerson', 'Confirm') else 'other'] += 4
            if v['Id'] == 'cf-mavera' and 'enerji' in (d['TaskId'] or ''): boat['for the aircraft'] += 4
    e = json.load(open(path + '/evaluation.json', encoding='utf-8'))
    return os.path.basename(path), dict(served=e['Served'], result=e['Result'], states=n, rejected=why, gainWh=round(gain, 1), givenWh=given.get(0, 0), aircraftS=air, boatS=boat['for the aircraft'])

if __name__ == '__main__':
    root, out = sys.argv[1:3]
    runs = [p for g in 'CD' for p in sorted(glob.glob(f'{root}/{g}-*')) if os.path.isfile(p + '/evaluation.json')]
    with cf.ProcessPoolExecutor(4) as pool: r = dict(pool.map(flight, runs))
    rows = []
    for d in (k for k in r if k[0] == 'D'):
        c = 'C' + d[1:]
        if c in r: rows.append(dict(pair=d[2:], charges=r[d]['states']['Charging'], servedC=r[c]['served'], servedD=r[d]['served'], gainWh=r[d]['gainWh'], givenWh=r[d]['givenWh'], boatS=r[d]['boatS'],
                                    searchC=r[c]['aircraftS']['search'], searchD=r[d]['aircraftS']['search'], standsC=r[c]['aircraftS']['stands'], standsD=r[d]['aircraftS']['stands']))
    total, why = collections.Counter(), collections.Counter()
    for k, v in r.items():
        if k[0] == 'D': total.update(v['states']); why.update(v['rejected'])
    json.dump(dict(pairs=rows, states=total, rejected=dict(why.most_common())), open(out, 'w', encoding='utf-8'), indent=1)
    for name, part in (('charged', [x for x in rows if x['charges']]), ('not charged', [x for x in rows if not x['charges']])):
        m = lambda f: sum(f(x) for x in part) / max(1, len(part))
        print(f"{name}: {len(part)} pairs, served D-C {m(lambda x: x['servedD'] - x['servedC']):+.2f}, search C {m(lambda x: x['searchC']):.0f} s D {m(lambda x: x['searchD']):.0f} s, stands C {m(lambda x: x['standsC']):.0f} s D {m(lambda x: x['standsD']):.0f} s, gain {m(lambda x: x['gainWh']):.1f} Wh, boat {m(lambda x: x['boatS']):.0f} s")
    print(dict(total)); print(why.most_common(12))
