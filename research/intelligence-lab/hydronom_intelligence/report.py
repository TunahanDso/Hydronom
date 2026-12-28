import csv
import json
import platform
import subprocess
from pathlib import Path

from hashlib import sha256


def enc(x):
    return json.dumps(x,indent=2,ensure_ascii=False,allow_nan=False)


def chart(d):
    bars = []
    for i,(metric,counts) in enumerate(d['observed'].items()):
        n = sum(counts.values())
        if not n:
            continue
        y = 35+i*35
        bars.append(f'<text x="4" y="{y+15}">{metric}</text>')
        x = 235
        for count,color in zip(counts.values(),['#37dbc8','#809abe','#ffae79']):
            w = count*385/n
            bars.append(f'<rect x="{x}" y="{y}" width="{w}" height="19" fill="{color}"/>')
            x += w
        bars.append(f'<text x="635" y="{y+15}">'+ ' / '.join(map(str,counts.values()))+'</text>')
    if not bars:
        return ''
    return ('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 830 330" fill="#d7eaff" font-family="monospace" font-size="15">'
            '<rect width="830" height="330" fill="#10233c"/><text x="235" y="21">Lower / Equal / Higher · paired counts</text>'
            + ''.join(bars)+'</svg>')


def save(d,out):
    out.mkdir(parents=True,exist_ok=True)
    s,c = d['summary'],d['config']
    title = ' → '.join(c['levels'])
    overview = f"{s['runs']} runs · {s['pairs']} pairs · checks {s['passed']}/{s['assessed']} · missions {s['completed']}/{s['missions']}"
    stats = d['statistics']
    fields = 'group metric n missing baseline candidate delta ci p holm reason status breach'.split()
    cells = [[r.get(k) for k in fields] for r in stats]
    with (out/'summary.csv').open('w',encoding='utf-8',newline='') as f:
        w = csv.writer(f)
        w.writerow(fields)
        w.writerows(cells)
    svg = chart(d)
    if svg:
        (out/'comparison.svg').write_text(svg,encoding='utf8')
    notes = f"Validation issues {len(d['issues'])}. Metadata fields with gaps {sum(v>0 for v in d['unavailable'].values())}. " + 'Equal values refer to recorded precision only. A threshold pass does not establish mission completion. Missing context weakens matching.'
    md = f"# {c['label']} | {title}\n\n{overview}\n\n{notes}\n\n" + enc(d['observed'])
    (out/'summary.md').write_text(md,encoding='utf8')
    (out/'analysis.json').write_text(enc(d),encoding='utf8')
    try:
        commit = subprocess.check_output(['git','rev-parse','HEAD'],cwd=Path(__file__).parent,stderr=subprocess.DEVNULL,text=True).strip()
    except (OSError,subprocess.CalledProcessError):
        commit = None
    manifest = dict(schema=d['schema'],python=platform.python_version(),dependencies='stdlib',commit=commit,
                    code={p.name:sha256(p.read_bytes()).hexdigest() for p in sorted(Path(__file__).parent.glob('*.py'))},
                    inputs=d['inputs'],config=c,metrics=sorted({r['metric'] for r in stats}),exclusions=d['issues'],
                    unmatched=d['missing'])
    from .dashboard import render
    manifest.update(analysis_commit=commit,experiment_commits=d['experiment_commits'],
                    experiment_commit_missing=sum(not r.get('git_commit_sha') for r in d['rows']),
                    holm_family=d['holm_family'])
    (out/'report.html').write_text(render(d,manifest),encoding='utf8')
    names = ['report.html','analysis.json','summary.csv','summary.md'] + (['comparison.svg'] if svg else [])
    manifest['outputs'] = {name:sha256((out/name).read_bytes()).hexdigest() for name in names}
    (out/'manifest.json').write_text(enc(manifest),encoding='utf8')
