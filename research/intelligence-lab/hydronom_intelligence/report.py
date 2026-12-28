import csv
import json
import platform
import subprocess
from pathlib import Path
from html import escape
from hashlib import sha256


def enc(x):
    return json.dumps(x,indent=2,ensure_ascii=False,allow_nan=False)


def h(x):
    return escape(str(x))


def table(headers,rows):
    head = ''.join('<th>'+h(v)+'</th>' for v in headers)
    body = ''.join('<tr>'+''.join('<td>'+h(f'{v:.5g}' if isinstance(v,float) else '—' if v is None else v)+'</td>' for v in row)+'</tr>' for row in rows)
    return '<div><table><thead><tr>'+head+'</tr></thead><tbody>'+body+'</tbody></table></div>'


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
    fields = 'group metric n missing baseline candidate delta ci holm status breach'.split()
    cells = [[r.get(k) for k in fields] for r in stats]
    with (out/'summary.csv').open('w',encoding='utf-8',newline='') as f:
        w = csv.writer(f)
        w.writerow(fields)
        w.writerows(cells)
    svg = chart(d)
    if svg:
        (out/'comparison.svg').write_text(svg,encoding='utf8')
    notes = 'Equal values refer to recorded precision only. A threshold pass does not establish mission completion. Missing context weakens matching.'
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
    html = f"""<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
<title>Hydronom · {h(title)}</title><style>
body{{margin:4vw auto;padding:0 5vw;max-width:1100px;background:#081525;color:#d9ebff;font:16px/1.6 system-ui}}
h1{{font-size:clamp(28px,5vw,54px);margin:8px 0}}h2,b{{color:#4ce4cd}}h2{{margin-top:32px;font-size:20px}}
section,div,pre,details{{overflow:auto;background:#10233c;padding:16px;border-radius:9px;margin:12px 0}}
table{{width:100%;font:14px monospace;border-collapse:collapse}}td,th{{text-align:left;padding:10px;border-bottom:1px solid #2b4565;white-space:nowrap}}
th{{color:#81d2ff}}svg{{width:100%}}summary{{cursor:pointer}}pre{{white-space:pre-wrap;overflow-wrap:anywhere}}</style>
<b>HYDRONOM / INTELLIGENCE LAB &nbsp; · &nbsp; {h(c['label'].upper())}</b><h1>{h(title)}</h1>
<section>{overview}<br>{notes}</section>
<h2>Experiment inventory & data quality</h2>
{s['strategies']} strategy triples · {s['modes']} mode triples · {s['issues']} issues · {len(d['missing'])} incomplete comparisons
<p>Unavailable fields (runs): {h({k:v for k,v in d['unavailable'].items() if v})}</p>
<h2>Mission, prediction and energy</h2>{svg or 'No paired observations'}
<p>Lengths show proportions within each metric. Lower distance or energy can accompany a stalled mission. No trajectory equivalence follows from equal summaries.</p>
<h2>Position prediction RMSE · complete triples</h2>
{table(['Baseline','Candidate','Mode','Lower','Equal','Higher'],d['contrasts'])}
<p>Counts use the recorded precision. A seed may recur across modes. Avoid pooling modes as independent tests.</p>
<h2>Vehicle comparison & statistical confidence</h2>
<p>Candidate minus baseline. Units follow field names. Seed-level percentile intervals (95%), Holm-adjusted p. Breach denotes an adverse estimate beyond the configured margin, independent of significance.</p>
{table(fields,cells)}
<h2>Failure analysis</h2>{table(['Source','Family','Seed','Strategy','ADT'],[[r.get(k) for k in ('source','family','seed','learning_arm','adt_mode')] for r in d['rows'] if r.get('passed') is False])}
<h2>Decision traces & generalization</h2>{len(d['traces'])} trace pairs · {len(d['matrix'])} conditions. No causal or unseen-condition claim.
<h2>Regression summary</h2>{str(sum(bool(r.get('breach')) for r in stats))+' adverse estimates' if c['axis']=='git_commit_sha' else 'No version comparison requested.'}"""
    for name,detail in [('Quality exclusions',d['issues']),('Incomplete pairs',d['missing']),('Terminal states',s['terminal']),('Decision traces',d['traces']),('Condition matrix',d['matrix']),('Reproducibility',manifest)]:
        html += '<details><summary>'+name+'</summary><pre>'+h(enc(detail))+'</pre></details>'
    (out/'report.html').write_text(html+'</html>',encoding='utf8')
    names = ['report.html','analysis.json','summary.csv','summary.md'] + (['comparison.svg'] if svg else [])
    manifest['outputs'] = {name:sha256((out/name).read_bytes()).hexdigest() for name in names}
    (out/'manifest.json').write_text(enc(manifest),encoding='utf8')
