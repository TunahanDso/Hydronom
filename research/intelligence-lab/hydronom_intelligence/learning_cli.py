import argparse
import csv
import io
import sys
import sqlite3
from pathlib import Path
from .validation import *
from .identification import actuator

CSV_SHA='0d9438cea15fe7e40bb7aceff311660611b1f629cf2bd2d53e1f93d71d1ce615'


def sil(raw):
    if hashlib.sha256(raw).hexdigest()!=CSV_SHA:
        raise ValueError('not the pinned SIL campaign')
    rows=list(csv.DictReader(io.StringIO(raw.decode('utf-8-sig'))))
    if len({r['run_id'] for r in rows})!=len(rows):
        raise ValueError('duplicate SIL run')
    arms={}
    for arm in ('Fixed','Passive','Active'):
        group=[r for r in rows if r['learning_arm']==arm]
        arms[arm]=dict(count=len(group),completed=sum(r['mission_completed']=='True' for r in group),
                       mean_heldout_position_rmse_m=float(np.mean([float(r['heldout_pos_rmse_m']) for r in group])))
    return dict(provenance='HYDRONOM_SIL',runs=len(rows),ticks=sum(int(r['total_ticks']) for r in rows),
                sha256=CSV_SHA,arms=arms,split_verified=False,eligible_for_fit=False)


def run(argv):
    p=argparse.ArgumentParser()
    p.add_argument('action',choices={'dataset':['inspect','validate','reference'],
                  'identify':['fit','evaluate','compare','observability'],
                  'learning':['replay','benchmark','export']}[argv[0]])
    p.add_argument('--input',type=Path)
    p.add_argument('--test',type=Path)
    p.add_argument('--output',type=Path)
    p.add_argument('--method',choices=METHODS+('integral',))
    p.add_argument('--axis',choices=['surge','yaw','actuator'],default='surge')
    p.add_argument('--db',type=Path)
    p.add_argument('--session')
    p.add_argument('--seeds',type=int,default=10)
    p.add_argument('--onset',type=int)
    p.add_argument('--seed',type=int,default=0)
    p.add_argument('--split',choices=['train','test'],default='train')
    args=p.parse_args(argv[1:])
    action=args.action
    if args.method is None:
        args.method='forgetting' if action=='replay' else 'ols'
    if action=='reference':
        return args,reference(args.seed,split=args.split)
    if action=='benchmark':
        return args,benchmark(args.seeds)
    if not args.input:
        p.error('input required')
    raw=args.input.read_bytes()
    if action=='inspect' and args.input.suffix=='.csv':
        return args,sil(raw)
    d=json.loads(raw.decode('utf-8-sig'))
    axis=args.axis
    t,v,u,sd=prepare(d,axis)
    if action in ('inspect','validate'):
        return args,dict(samples=len(t),hz=1/d['dt'],provenance=d['provenance'],
                         median_abs_increment=float(np.median(abs(np.diff(v)))),
                         sha256=hashlib.sha256(raw).hexdigest())
    if d.get('split')!='train':
        raise ValueError('expected training split')
    if axis=='actuator':
        if action!='fit':
            p.error('only actuator fit is supported')
        return args,actuator(d)
    if action in ('fit','observability'):
        m=train(d,args.method,axis)
        return args,m.serialize() if action=='fit' else m.diagnostics
    if action=='replay':
        if axis!='surge':
            p.error('surge replay only')
        return args,replay(d,args.method,args.onset)
    if not args.test:
        p.error('independent test required')
    b=json.loads(args.test.read_text(encoding='utf-8-sig'))
    if action=='export':
        if not args.session or not args.db or axis!='surge':
            p.error('export requires session, db and surge')
        return args,export(d,b,args.method,args.db,args.session)
    if action=='compare':
        return args,{k:evaluate(d,b,k,axis) for k in METHODS if axis=='surge' or k!='fixed'}
    return args,evaluate(d,b,args.method,axis)


def main(argv):
    try:
        args,result=run(argv)
        text=json.dumps(result,allow_nan=False)
        if args.output:
            args.output.write_text(text,encoding='utf8')
        else:
            print(text)
        return 0
    except (ValueError,TypeError,KeyError,OSError,OverflowError,sqlite3.Error,np.linalg.LinAlgError) as e:
        print(str(e),file=sys.stderr)
        return 2
