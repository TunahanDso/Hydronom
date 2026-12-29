import argparse
import json
import sys
from pathlib import Path
from collections import Counter
from .data import load, match, MODES, ARMS, CONTEXT, VERSION
from .analysis import compare, telemetry
from .trace import matrix, trace
from .report import save
from .evidence import enrich, audit, AC20


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    if argv and argv[0] == "validate-missions":
        from .p05 import main as missions
        return missions(argv[1:])
    if argv and argv[0] in ('dataset','identify','learning'):
        from .learning_cli import main as learning
        return learning(argv)
    if argv and argv[0] in ('model','energy','experiment'):
        from .research_cli import main as research
        return research(argv)
    p = argparse.ArgumentParser()
    p.add_argument('command', choices='inspect validate analyze compare report regression'.split())
    p.add_argument('--input',type=Path,required=True)
    p.add_argument('--output',type=Path,default=Path('reports'))
    p.add_argument('--format',choices=['html','all'],default='all')
    p.add_argument('--axis',choices=['learning_arm','adt_mode'],default='learning_arm')
    p.add_argument('--baseline')
    p.add_argument('--candidate')
    p.add_argument('--decimal',choices=['.',','],default='.')
    p.add_argument('--seed',type=int,default=42)
    p.add_argument('--thresholds',type=Path)
    p.add_argument('--label',choices=['synthetic','simulation','replay','physical','unknown'],default='unknown')
    args = p.parse_args(argv)
    axis = 'git_commit_sha' if args.command=='regression' else args.axis
    defaults = ARMS if axis=='learning_arm' else MODES
    levels = (args.baseline or defaults[0],args.candidate or defaults[-1])
    if levels[0]==levels[1] or (axis=='git_commit_sha' and not (args.baseline and args.candidate)):
        p.error('two distinct baseline and candidate identifiers required')
    if args.input.resolve() in [args.output.resolve(),*args.output.resolve().parents] and args.input.is_dir():
        p.error('output must be outside input')
    rows,issues,inputs = load(args.input,args.decimal)
    if not inputs:
        p.error('no supported input')
    valid = [r for r in rows if not r['errors']]
    for r in valid:
        if r.get('samples'):
            computed = telemetry(r['samples'])
            r['computed'] = computed
            for k,v in computed.items():
                r.setdefault(k,v)
    for r in rows:
        source = r['source'].split('@',1)[-1].split(':')[0]
        enrich(r, inputs.get(source)==AC20)
    triples,gaps = match(valid)
    modes,mode_gaps = match(valid,'adt_mode',MODES)
    pairs,missing = match(valid,axis,levels)
    thresholds = json.loads(args.thresholds.read_text(encoding='utf-8-sig')) if args.thresholds else {}
    stats,_ = compare(valid,axis,levels,args.seed,thresholds)
    summary = dict(runs=len(rows),valid=len(valid),issues=len(issues),strategies=len(triples),modes=len(modes),
                   pairs=len(pairs),passed=sum(r.get('passed') is True for r in valid),
                   assessed=sum(r.get('passed') is not None for r in valid),
                   completed=sum(r.get('mission_completed') is True for r in valid),
                   missions=sum(r.get('mission_completed') is not None for r in valid),
                   terminal=dict(Counter(r.get('terminal_status') or 'unknown' for r in valid)))
    observed = {}
    for m in ['pos_rmse_m','mean_xte_m','distance_traveled_m','final_dist_m','energy_wh','decision_change_ticks','hold_position_ticks','mission_completed']:
        changes = [b[m]-a[m] for a,b in pairs if a.get(m)!=None and b.get(m)!=None]
        observed[m] = dict(lower=sum(x<0 for x in changes),equal=changes.count(0),higher=sum(x>0 for x in changes))
    contrasts = []
    for i,j in [(0,1),(0,2),(1,2)]:
        for mode in MODES:
            both = [(t[i],t[j]) for t in triples if t[i]['adt_mode']==mode and
                    all(t[k].get('pos_rmse_m') is not None for k in (i,j))]
            if both:
                diff = [b['pos_rmse_m']-a['pos_rmse_m'] for a,b in both]
                contrasts.append([ARMS[i],ARMS[j],mode,sum(x<0 for x in diff),diff.count(0),sum(x>0 for x in diff)])
    data = dict(schema='hydronom.lab.v1', summary=summary, issues=issues, inputs=inputs, rows=rows,
                contrasts=contrasts,
                missing=missing, strategy_gaps=gaps,mode_gaps=mode_gaps,statistics=stats,
                unavailable={k:sum(r.get(k) is None for r in valid) for k in CONTEXT+VERSION+['run_id']},
                observed=observed, matrix=matrix(valid), failures=[r['source'] for r in valid if r.get('passed') is False],
                traces=[dict(sources=[a['source'],b['source']],**trace(a,b)) for a,b in pairs if a.get('samples') and b.get('samples')],
                config=dict(axis=axis,levels=levels,seed=args.seed,thresholds=thresholds,decimal=args.decimal,label=args.label))
    audit(data)
    print(json.dumps(summary))
    if args.command not in ('inspect','validate'):
        save(data,args.output)
    elif issues:
        print(json.dumps(issues),file=sys.stderr)
    if issues or not valid or (args.command=='validate' and (gaps or mode_gaps)):
        return 2
    if args.command in ('compare','regression') and (missing or not stats):
        return 3
    if args.command=='regression' and any(s.get('breach') for s in stats):
        return 4
    return 0


if __name__=='__main__':
    sys.exit(main())
