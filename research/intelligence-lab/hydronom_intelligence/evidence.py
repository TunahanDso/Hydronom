"""Evidence boundaries for AC20 and LongMissionAdaptivePerformanceTests."""
import re
from math import hypot, isfinite

AC20 = '4d81dd374c9ae7db02e418d524976e416e69e1d9adc0ae334d416a7faa24af24'
FIELDS = 'status wp dur path rem E netE coll xte ctrlRms unnecHold decChg eco replan predPosRMSE adapt'.split()


def long_line(line):
    match = re.search(r'\[([^|\]]+?)\s*\|\s*(Fixed|Passive|Active)\s*\]\s+(.+)', line)
    if not match:
        raise ValueError('expected long mission record')
    scenario, arm, tail = match.groups()
    tokens = tail.split()
    fields = dict(t.split('=',1) for t in tokens)
    if set(fields)!=set(FIELDS) or len(tokens)!=len(fields):
        raise ValueError('long mission fields')
    def numeric(k, unit=''):
        v = fields[k]
        if unit and not v.endswith(unit):
            raise ValueError('unit '+k)
        v = v.removesuffix(unit)
        if not re.fullmatch(r'\d+(?:[.,]\d+)?',v):
            raise ValueError(k)
        x = float(v.replace(',','.'))
        if not isfinite(x):
            raise ValueError(k)
        return x
    wp,total = map(int,fields['wp'].split('/'))
    energy,net = numeric('E','Wh'),numeric('netE','Wh')
    if fields['adapt'] not in ('True','False') or net<energy:
        raise ValueError('adapt or netE')
    return dict(scenario_id=scenario.strip(), learning_arm=arm, terminal_status=fields['status'],
                mission_completed=fields['status']=='MissionCompleted', waypoints_completed=wp,
                waypoints_total=total,duration_s=numeric('dur','s'),distance_traveled_m=numeric('path','m'),
                final_dist_m=numeric('rem','m'),energy_wh=energy,learning_cost_wh=round(net-energy,4),
                energy_basis='rounded netE minus E', collision_count=int(fields['coll']),
                mean_xte_m=numeric('xte','m'),control_variability_rms=numeric('ctrlRms'),
                unnecessary_hold_ticks=int(fields['unnecHold']),decision_change_ticks=int(fields['decChg']),
                eco_cruise_ticks=int(fields['eco']),replan_count=int(fields['replan']),
                pos_rmse_m=numeric('predPosRMSE','m'), adaptive_control_active=fields['adapt']=='True')


def enrich(r, ac20=False):
    status = r.get('terminal_status')
    r['terminal_known'] = status not in (None,'Unknown','unknown')
    r['outcome'] = ('completed' if r.get('mission_completed') is True else
                    'failed' if status=='MissionFailed' else
                    'short_incomplete' if status=='FixedTicksComplete' or
                    (ac20 and r.get('mission_completed') is False and not r['terminal_known']) else
                    status if r['terminal_known'] else 'unknown')
    e,l = r.get('energy_wh'),r.get('learning_cost_wh')
    r['total_cost_wh'] = e+l if None not in (e,l) and (ac20 or r.get('energy_basis') in
        ('rounded netE minus E','separate')) else None
    samples = r.get('samples') or []
    ticks = r.get('total_ticks') or (45 if ac20 else None)
    hold = r.get('hold_position_ticks')
    r['hold_ratio'] = hold/ticks if ticks and hold is not None and 0<=hold<=ticks else None
    r['hold_basis'] = 'planned' if ac20 and not r.get('total_ticks') else 'observed' if ticks else None
    r['idle_s'] = r['stalled'] = None
    r['zero_path'] = r.get('distance_traveled_m')==0
    if len(samples)<2 or not all(all(type(s.get(k)) in (int,float) for k in ('simTimeSec','estX','estY')) for s in samples):
        return
    idle = streak = longest = 0.
    for a,b in zip(samples,samples[1:]):
        dt = b['simTimeSec']-a['simTimeSec']
        if dt<=0:
            return
        still = hypot(b['estX']-a['estX'],b['estY']-a['estY']) <= .01*dt
        idle += dt if still else 0
        streak = streak+dt if still and a.get('motionExpected') is True else 0
        longest = max(longest,streak)
    r['idle_s'] = idle
    if all(type(s.get('motionExpected')) is bool for s in samples[:-1]):
        r['stalled'] = longest>=5


def audit(d):
    stats = d['statistics']
    tested = [s for s in stats if s.get('p') is not None]
    d['holm_family'] = dict(size=len(tested),alpha=.05,contrast=d['config']['levels'],
                            axis=d['config']['axis'],first_cutoff=.05/len(tested) if tested else None)
    for s in stats:
        n = s.get('n',0)
        s['best_possible_p'] = 2.**(1-n) if n else None
        s['reason'] = ('invalid' if not n else 'n<6' if n<6 else 'test unavailable' if 'holm' not in s
                       else 'Holm >= 0.05' if s['holm']>=.05 else 'CI includes zero' if s['ci'][0]<=0<=s['ci'][1]
                       else 'margin' if abs(s['delta'])<=s['threshold'] else 'directional')
    d['experiment_commits'] = sorted({r['git_commit_sha'] for r in d['rows'] if r.get('git_commit_sha')})
