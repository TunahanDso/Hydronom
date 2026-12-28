from collections import defaultdict
from statistics import fmean

STAGES = 'observation estimatedState activeTwinModelHash prediction candidates selectedDecision motionTarget hydroLinkCommand virtualOutput subsequentState missionOutcome'.split()


def trace(a,b):
    def index(run):
        frames = run.get('samples') or []
        idx = {(s['tick'],s['correlationId']):s for s in frames
               if s.get('tick') is not None and s.get('correlationId')}
        if len(idx)!=len(frames):
            return {}
        return idx
    x,y = index(a),index(b)
    common = sorted(x.keys() & y.keys())
    result = dict(overlap=len(common), stages={}, transitions={}, causal_proof=False)
    for k in STAGES:
        values = [x[t][k]!=y[t][k] for t in common if x[t].get(k) is not None and y[t].get(k) is not None]
        if values:
            result['stages'][k] = dict(observed=len(values),changed=sum(values))
    for left,right in [('activeTwinModelHash','selectedDecision'),('selectedDecision','hydroLinkCommand'),
                       ('hydroLinkCommand','virtualOutput'),('virtualOutput','subsequentState')]:
        result['transitions'][left+'->'+right] = [t for t in common
            if all(r[t].get(k) is not None for k in [left,right] for r in (x,y))
            and x[t][left]!=y[t][left] and x[t][right]==y[t][right]]
    return result


def matrix(rows):
    cells = defaultdict(list)
    for r in rows:
        if r['errors']:
            continue
        key = tuple(r.get(k) for k in ('family','scenario_id','learning_arm','adt_mode','split','environment',
                                      'env_wind_north_mps','env_current_east_mps','env_current_north_mps'))
        cells[key].append(r)
    result = []
    for key,group in cells.items():
        metrics = {}
        for m in ['pos_rmse_m','mean_xte_m','energy_wh','mission_completed']:
            values = [r[m] for r in group if r.get(m) is not None]
            if values:
                metrics[m] = dict(mean=fmean(values),n=len(values))
        result.append(dict(condition=key,n=len(group),metrics=metrics))
    return result


def design(profile, conditions):
    """Capabilities are explicit per profile, never inferred from a family name."""
    applicable = set(profile['dimensions'])
    for c in conditions:
        if c['split'] not in ('training','validation','unseen'):
            raise ValueError('unknown split')
        yield dict(c, unsupported=sorted(set(c['factors'])-applicable))
