"""Scientific recommendations only. Never invokes Runtime."""
from statistics import fmean
from .registry import numeric, identity, digest

METRICS = ('prediction_rmse','completion_rate','tracking_rmse','mission_wh','learning_wh',
           'instability','failure_rate','generalization_gap','uncertainty','latency_ms')


def compare_models(d):
    a,b = d['current'],d['candidate']
    diff,missing = {},[]
    for k in METRICS:
        if a.get(k) is None or b.get(k) is None:
            missing.append(k)
            continue
        x,y = numeric(a[k]),numeric(b[k])
        if k.endswith('_rate') and max(x,y)>1:
            raise ValueError('invalid rate')
        diff[k] = y-x
    return dict(MetricDiff=diff,missing=missing)


def validate(d):
    result = compare_models(d)
    runs = d.get('ValidationRunIds',[])
    hashes = [digest(d[k]) for k in ('BaseModelHashSha256','CandidateModelHashSha256')]
    if hashes[0]==hashes[1]:
        raise ValueError('same model')
    if not isinstance(runs,list) or len(set(map(identity,runs)))!=len(runs):
        raise ValueError('invalid validation IDs')
    losses,gains = [],[]
    for k,v in result['MetricDiff'].items():
        delta = v if k=='completion_rate' else -v
        margin = numeric(d.get('margins',{}).get(k,0))
        if delta < -margin:
            losses.append(k)
        if delta > margin:
            gains.append(k)
    if d.get('compatible') is False or d.get('critical_failure') is True or losses:
        decision = 'RECOMMEND_ROLLBACK' if d.get('deployed') is True else 'REJECT_CANDIDATE'
    elif (result['missing'] or not runs or d.get('compatible') is not True or
          d.get('critical_failure') is not False or d.get('independent_validation') is not True):
        decision = 'REQUIRE_MORE_DATA'
    elif gains and not d.get('deployed'):
        decision = 'RECOMMEND_PROMOTION'
    else:
        decision = 'RETAIN_CURRENT'
    return dict(result,BaseModelHashSha256=hashes[0],CandidateModelHashSha256=hashes[1],
                ValidationRunIds=runs,Decision=decision,losses=losses,gains=gains,offline_only=True)


def compatibility(d):
    a,b = d['source'],d['target']
    missing,bad = [],[]
    for k in ('family','mass_kg','inertia_kg_m2','dimensions_m','actuator_layout',
              'sensor_configuration','propulsion','medium','units'):
        x,y = a.get(k),b.get(k)
        if x in (None,'',[],{}) or y in (None,'',[],{}):
            missing.append(k)
            continue
        for value in (x,y):
            if k=='mass_kg':
                if numeric(value)<=0:
                    raise ValueError(k)
            elif k in ('inertia_kg_m2','dimensions_m'):
                size = 9 if k=='inertia_kg_m2' else 3
                if not isinstance(value,list) or len(value)!=size:
                    raise ValueError(k)
                for i,v in enumerate(value):
                    numeric(v,float('-inf'))
                    if (size==3 or i in (0,4,8)) and v<=0:
                        raise ValueError(k)
            else:
                identity(value)
        if x!=y:
            bad.append(k)
    envelope,conditions = a.get('OperatingEnvelope') or {},b.get('conditions') or {}
    if not envelope or not conditions:
        missing.append('OperatingEnvelope')
    for k in sorted(set(envelope)|set(conditions)):
        if k not in envelope or k not in conditions:
            missing.append(k)
            continue
        lo,hi = [numeric(x,float('-inf')) for x in envelope[k]]
        if not lo<=numeric(conditions[k],float('-inf'))<=hi:
            bad.append(k)
    return dict(status='INCOMPATIBLE' if bad else 'UNVERIFIED' if missing else 'PROFILE_MATCH_ONLY',
                missing=missing,mismatches=bad,automatic_acceptance=False)


def drift(d):
    w,n = d['window'],d['persistence']
    if type(w)!=int or type(n)!=int or w<1 or n<2:
        raise ValueError('invalid window or persistence')
    xs = d['samples']
    times = [numeric(s['time_s']) for s in xs]
    if any(y<=x for x,y in zip(times,times[1:])) or len(xs)<w:
        raise ValueError('ordered full window required')
    limit = fmean(numeric(x) for x in d['baseline_errors'])+numeric(d['margin'])
    streak,alarms,means,transient = 0,[],[],0
    for i in range(w,len(xs)+1,w):
        avg = fmean(numeric(s['error']) for s in xs[i-w:i])
        means.append(avg)
        if avg>limit:
            streak+=1
            if streak==n:
                alarms.append(times[i-1])
        else:
            transient += int(0<streak<n)
            streak=0
    onset = d.get('onset_s')
    if onset is not None:
        numeric(onset)
    clean = d.get('known_clean') is True
    if clean and onset is not None:
        raise ValueError('conflicting labels')
    fp = len(alarms) if clean else None if onset is None else sum(t<onset for t in alarms)
    delay = next((t-onset for t in alarms if t>=onset),None) if onset is not None else None
    return dict(limit=limit,means=means,alarms_s=alarms,false_positives=fp,detection_delay_s=delay,
                transient_episodes=transient,unscored_tail=len(xs)%w,persistent_now=streak>=n,
                pending=0<streak<n,contexts=[s.get('conditions') for s in xs],cause='unverified')
