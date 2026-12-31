"""P05: evidence-pinned, offline evaluation of the complete V2 stage B campaign."""
import csv
import gzip
import hashlib
import io
import json
import math
from collections import Counter, defaultdict
from itertools import combinations
from statistics import fmean
from pathlib import Path

from .data import ARMS, MODES
from .analysis import signed_rank
from .ledger import ledger

BASE = '44c663533402305c7f611c56434aad2d34491bf5'
ROOT = Path(__file__).resolve().parents[1]
PINS = {
    'LearningEnergyLedger.json': 'a04002093d75b9ae3f55d39c4ee4e526dca4708a6eccd521c53401afaafc5282',
    'campaign_summary.json': '16837e7b11775310ec1ba0f2686c85fc33e3f200e458b3401322778116fd9ffa',
    'campaign_runs.csv': '0d9438cea15fe7e40bb7aceff311660611b1f629cf2bd2d53e1f93d71d1ce615',
}
KEY = ('family','vehicle_id','profile_id','scenario_id','seed','adt_mode')
METRICS = ('mission_completed','mean_xte_m','duration_s','collisions','heldout_pos_rmse_m',
           'heldout_yaw_rmse_deg','energy_wh','allocated_wh','full_charge_wh')


def pinned(root):
    data = {}
    for name, expected in PINS.items():
        raw = (root/name).read_bytes().replace(b'\r\n', b'\n')
        if hashlib.sha256(raw).hexdigest()!=expected:
            raise ValueError('unexpected evidence version: '+name)
        data[name] = raw.decode('utf-8-sig')
    rows = list(csv.DictReader(io.StringIO(data['campaign_runs.csv'])))
    for r in rows:
        for k in ('seed','total_ticks','collisions'):
            r[k] = int(r[k])
        for k in ('energy_wh','learning_cost_wh','duration_s','mean_xte_m','heldout_pos_rmse_m','heldout_yaw_rmse_deg'):
            r[k] = float(r[k])
            if not math.isfinite(r[k]) or r[k]<0:
                raise ValueError(k)
        if r['mission_completed'] not in ('True','False') or r['energy_basis']!='separate':
            raise ValueError('invalid outcome or energy basis')
        r['mission_completed'] = r['mission_completed']=='True'
    return rows,json.loads(data['LearningEnergyLedger.json']),json.loads(data['campaign_summary.json'])


def match_runs(rows,book):
    lookup = {r['run_id']:r for r in rows}
    if len(lookup)!=len(rows):
        raise ValueError('duplicate run')
    groups = defaultdict(dict)
    for r in rows:
        key = tuple(r[k] for k in KEY)
        if r['learning_arm'] in groups[key]:
            raise ValueError('duplicate arm')
        groups[key][r['learning_arm']] = r
    if any(set(g)!=set(ARMS) for g in groups.values()):
        raise ValueError('incomplete triple')
    by_run = {m['run_id']:m for m in book['missions']}
    if set(by_run)!={r['run_id'] for r in rows if r['learning_arm']!='Fixed'}:
        raise ValueError('ledger coverage')
    costs = {s['TrainingSessionId']:s['LearningCostWh'] for s in book['sessions']}
    counts = Counter(r['training_session_id'] for r in rows if r['training_session_id'])
    if set(counts)!=set(costs):
        raise ValueError('session coverage')
    owners = {}
    for group in groups.values():
        for arm,r in group.items():
            sid = r['training_session_id']
            if arm=='Fixed':
                if sid or r['learning_cost_wh']:
                    raise ValueError('unexpected Fixed cost')
                share = 0.
            else:
                m = by_run[r['run_id']]
                owner = (arm,r['vehicle_id'],r['seed'],r['model_hash'])
                if owners.setdefault(sid,owner)!=owner or m['session_ids']!=[sid] or m['ModelHashSha256']!=r['model_hash']:
                    raise ValueError('session identity mismatch')
                if (not math.isclose(costs[sid],r['learning_cost_wh']) or
                    not math.isclose(m['energy_wh'],r['energy_wh']) or
                    not math.isclose(m['baseline_wh'],group['Fixed']['energy_wh'])):
                    raise ValueError('ledger mismatch')
                share = costs[sid]/counts[sid]
            r['allocated_wh'] = r['energy_wh']+share
            r['full_charge_wh'] = r['energy_wh']+r['learning_cost_wh']
    return list(groups.values())


def project(cost,saving,seconds):
    """Stationary repeated mission with one sunk cost. Never a measured payback."""
    possible = saving>1e-12
    return dict(status='INCONCLUSIVE',saving_wh=saving,
                projected_missions=math.ceil(cost/saving) if possible else None,
                projected_minutes=cost/saving*seconds/60 if possible else None,
                reason='conditional_reuse' if possible else 'no_observed_saving')


def contrasts(groups):
    output=[]
    for a,b in combinations(ARMS,2):
        for metric in METRICS:
            by_seed=defaultdict(list)
            for g in groups:
                by_seed[g[a]['seed']].append(g[b][metric]-g[a][metric])
            diffs=[fmean(v) for v in by_seed.values()]
            # Three distinct seed blocks. Range is descriptive, not a CI.
            output.append(dict(reference=a,candidate=b,metric=metric,delta=fmean(diffs),
                               seed_means=diffs,range=[min(diffs),max(diffs)],
                               exact_p=signed_rank(diffs),status='INCONCLUSIVE'))
    return output


def audit(root,rows,summary):
    schema=json.loads((ROOT/'schemas/ObservationDataset.json').read_text())
    missing={k:sum(k not in r for r in rows) for k in schema['required']}
    spec=summary['raw_ticks_archive']
    path=root/spec['file']
    checks=dict(csv_absent={k:n for k,n in missing.items() if n},required_tick_fields=
        schema['properties']['samples']['items']['required'],
        exporter_missing=['estimatedState.surge_mps','estimatedState.yaw_rad_s'],
        archive_sha256=spec['sha256'],archive_verified=False,usable_for_fit=False,
        declared_ticks=spec['total_tick_rows'],observed_ticks=None)
    telemetry=root/'telemetry_runs_v1.json'
    checks['telemetry_verified']=False
    if telemetry.is_file():
        raw=telemetry.read_bytes()
        # Git blob identity for this exact producer snapshot.
        oid=hashlib.sha1(b'blob %d\0'%len(raw)+raw).hexdigest()
        if oid!='727a5ae36638ccd5c250ea464edccf234d4a5378':
            raise ValueError('telemetry identity')
        runs=json.loads(raw)
        if Counter(r['run_id'] for r in runs)!=Counter(r['run_id'] for r in rows):
            raise ValueError('telemetry coverage')
        fields=Counter()
        for r in runs:
            for sample in r.get('samples') or []:
                fields.update(k for k in checks['required_tick_fields'] if sample.get(k) is None)
                for k in ('surge_mps','yaw_rad_s'):
                    if (sample.get('estimatedState') or {}).get(k) is None:
                        fields['estimatedState.'+k]+=1
        checks.update(telemetry_verified=True,telemetry_sample_gaps=dict(fields),
                      splits=dict(Counter(r.get('split') for r in runs)),
                      telemetry_missing={k:sum(k not in r for r in runs) for k in schema['required']})
    if not path.is_file():
        return checks
    if hashlib.sha256(path.read_bytes()).hexdigest()!=spec['sha256']:
        raise ValueError('raw archive digest')
    counts=Counter()
    missing_tick=Counter()
    last={}
    with gzip.open(path,'rt',encoding='utf-8-sig') as stream:
        for line in stream:
            s=json.loads(line)
            rid=s['run_id']
            if rid in last and (s['tick']!=last[rid][0]+1 or s['simTimeSec']<=last[rid][1]):
                raise ValueError('tick discontinuity')
            last[rid]=(s['tick'],s['simTimeSec'])
            counts[rid]+=1
            for k in checks['required_tick_fields']:
                if s.get(k) is None:
                    missing_tick[k]+=1
            for k in ('surge_mps','yaw_rad_s'):
                if (s.get('estimatedState') or {}).get(k) is None:
                    missing_tick['estimatedState.'+k]+=1
    if counts!={r['run_id']:r['total_ticks'] for r in rows}:
        raise ValueError('raw run counts')
    checks.update(archive_verified=True,observed_ticks=sum(counts.values()),missing_tick=dict(missing_tick))
    return checks


def analyze(root):
    rows,book,summary=pinned(root)
    groups=match_runs(rows,book)
    seeds=sorted({r['seed'] for r in rows})
    if len(groups)!=45 or seeds!=sorted(summary['metadata']['seeds']) or sum(r['total_ticks'] for r in rows)!=summary['raw_ticks_archive']['total_tick_rows']:
        raise ValueError('campaign completeness')
    summaries={}
    for arm in ARMS:
        part=[g[arm] for g in groups]
        summaries[arm]={k:math.fsum(r[k] for r in part) if k.endswith('_wh') or k=='mission_completed'
                        else fmean(r[k] for r in part) for k in METRICS}
    payback=[]
    for family in sorted({r['family'] for r in rows}):
        for mode in MODES:
            subset=[g for g in groups if g['Fixed']['family']==family and g['Fixed']['adt_mode']==mode]
            if sorted(g['Fixed']['seed'] for g in subset)!=seeds:
                raise ValueError('incomplete block')
            values=[g['Fixed']['energy_wh']-g['Active']['energy_wh'] for g in subset]
            payback.append(dict(family=family,mode=mode,seed_savings=values,
                **project(fmean(g['Active']['learning_cost_wh'] for g in subset),
                          fmean(values),fmean(g['Active']['duration_s'] for g in subset))))
    fixed=summaries['Fixed']['energy_wh']
    return dict(provenance='HYDRONOM_SIL',source=BASE,producer=summary['reproducibility']['gitCommitSha'],
                hashes=PINS,audit=audit(root,rows,summary),summaries=summaries,contrasts=contrasts(groups),
                active_percent={k:100*(summaries['Active'][k]/fixed-1) for k in ('energy_wh','allocated_wh','full_charge_wh')},
                ledger=ledger(book),payback=payback,overall_payback='INCONCLUSIVE',
                splits=dict(evaluation_seeds=seeds,producer_passive=[i+10000 for i in seeds],
                            producer_active=[i+20000 for i in seeds],training_records_verified=False,
                            fit_runs=[],evaluation_runs=[r['run_id'] for r in rows]),
                groups=groups)
