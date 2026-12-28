from collections import defaultdict, Counter
from math import comb, sqrt, atan, pi, sin, cos
from statistics import fmean, median, stdev
from random import Random

from .data import match

# Increasing values are beneficial only for these outcomes.
HIGH = {'mission_completed','mission_progress_ratio','pred_accuracy'}
METRICS = sorted(HIGH | set('energy_wh learning_cost_wh pos_rmse_m vel_rmse_mps yaw_rmse_deg mean_xte_m final_dist_m collision_count p99_ms duration_s hold_position_ticks'.split()))


def quantile(x, p):
    y = sorted(x)
    k = (len(y)-1)*p
    i = int(k)
    return y[i] + (k-i)*(y[min(i+1,len(y)-1)]-y[i])


def signed_rank(d):
    """Exact two-sided conditional sign randomization with doubled midranks."""
    x = sorted((abs(v),v>0) for v in d if v)
    if len(x)>100:
        return None
    ways = Counter({0:1})
    pos = total = i = 0
    while i < len(x):
        j = i+1
        while j < len(x) and x[i][0]==x[j][0]:
            j += 1
        rank = i+1+j
        for _, positive in x[i:j]:
            ways.update({s+rank:n for s,n in ways.items()})
            pos += rank*positive
            total += rank
        i = j
    return min(1., 2*sum(n for s,n in ways.items() if s<=min(pos,total-pos))/2**len(x))


def t_pvalue(t, df):
    # Student density under x=sqrt(df)*tan(theta) is proportional to cos(theta)^(df-1).
    a = atan(abs(t)/sqrt(df))
    k = (df-1)%2
    area, full = (sin(a),1.) if k else (a, pi/2)
    for j in range(k+2,df,2):
        area = (sin(a)*cos(a)**(j-1)+(j-1)*area)/j
        full *= (j-1)/j
    return max(0.,1-area/full)


def paired(a,b,seed=42,binary=False):
    d = [y-x for x,y in zip(a,b,strict=True)]
    n = len(d)
    avg = fmean(d)
    sd = stdev(d) if n>1 else None
    rng = Random(seed)
    boot = [fmean(rng.choices(d,k=n)) for _ in range(2000)] if n>1 and sd else [avg]
    if binary:
        m = sum(v!=0 for v in d)
        k = min(d.count(1),d.count(-1))
        p = min(1.,2*sum(comb(m,i) for i in range(k+1))/2**m)
    else:
        p = signed_rank(d)
    return dict(n=n, baseline=fmean(a), candidate=fmean(b), delta=avg,
                median=median(d), sd=sd, p05=quantile(d,.05), p95=quantile(d,.95),
                ci=[quantile(boot,.025),quantile(boot,.975)] if n>1 else None,
                dz=avg/sd if sd else None, percent=100*avg/abs(fmean(a)) if abs(fmean(a))>1e-8 else None,
                p=p, test='McNemar' if binary else 'Wilcoxon',
                t_p=t_pvalue(avg*sqrt(n)/sd,n-1) if sd and not binary else None)


def compare(rows, axis, levels, seed=42, thresholds=None):
    pairs, gaps = match(rows,axis,levels)
    strata = defaultdict(list)
    for a,b in pairs:
        key = tuple(a.get(k) for k in ('family','scenario_id','learning_arm','adt_mode') if k!=axis)
        strata[key].append((a,b))
    results = []
    for key, runs in sorted(strata.items(),key=lambda x:str(x[0])):
        for m in METRICS:
            by_seed = defaultdict(list)
            for a,b in runs:
                if a.get(m) is not None and b.get(m) is not None:
                    by_seed[a['seed']].append((a[m],b[m]))
            if not by_seed:
                continue
            binary = m=='mission_completed'
            if binary and any(len(v)>1 for v in by_seed.values()):
                results.append(dict(group=key,metric=m,status='INVALID_COMPARISON',p=None))
                continue
            x,y = zip(*[(fmean(u),fmean(v)) for u,v in map(lambda z:zip(*z),by_seed.values())])
            s = paired(x,y,seed,binary)
            limit = (thresholds or {}).get('/'.join(str(k) for k in key[:2]),{}).get(m,0)
            results.append(dict(group=key, metric=m, missing=len(runs)-sum(map(len,by_seed.values())),
                                threshold=limit, **s))
    ordered = sorted([s for s in results if s['p'] is not None],key=lambda s:s['p'])
    prev = 0
    for i,s in enumerate(ordered):
        prev = max(prev,min(1.,s['p']*(len(ordered)-i)))
        s['holm'] = prev
    for s in results:
        if 'status' in s:
            continue
        sign = 1 if s['metric'] in HIGH else -1
        gain = s['delta']*sign
        s['breach'] = gain < -s['threshold']
        s['status'] = 'INSUFFICIENT_DATA' if s['n']<6 else 'INCONCLUSIVE'
        if s['n']>=6 and s.get('holm',1)<.05 and min(s['ci'])*max(s['ci'])>0 and abs(gain)>s['threshold']:
            s['status'] = 'IMPROVED' if gain>0 else 'DEGRADED'
    return results,gaps


def telemetry(samples):
    """Aligned SI observations only. Never interpolate missing samples."""
    def series(k):
        return [s[k] for s in samples] if samples and all(s.get(k) is not None for s in samples) else []
    out = {}
    x = series('crossTrackErrorM')
    if x:
        out.update(mean_xte_m=fmean(map(abs,x)), rms_xte_m=sqrt(fmean(v*v for v in x)), max_xte_m=max(map(abs,x)))
    e = series('energyStepWh')
    if e:
        out.update(net_wh=sum(e), consumed_wh=sum(max(0,v) for v in e))
    if series('estX') and series('estY'):
        from math import dist
        points = list(zip(series('estX'),series('estY')))
        length = sum(dist(a,b) for a,b in zip(points,points[1:]))
        out['horizontal_path_m'] = length
        if length and e:
            out['wh_per_m'] = out['consumed_wh']/length
    for horizon in sorted({str(s.get('horizon')) for s in samples if 'prediction' in s}):
        errors = [s['prediction']-s['truth'] for s in samples if str(s.get('horizon'))==horizon
                  and s.get('prediction') is not None and s.get('truth') is not None]
        if errors:
            out['prediction_'+horizon] = dict(n=len(errors),bias=fmean(errors),mae=fmean(map(abs,errors)),
                                               rmse=sqrt(fmean(v*v for v in errors)))
    return out
