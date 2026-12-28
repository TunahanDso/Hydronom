"""Session accounting. Model identity never substitutes for a session ID."""
from collections import defaultdict
from math import ceil,fsum
from .registry import numeric,identity,digest
from .data import match

KINDS = ('one_time','online','retraining','shared','pretrained','in_mission')


def ledger(data):
    sessions,uses = {},defaultdict(set)
    for s in data['sessions']:
        key = identity(s['TrainingSessionId'])
        if s['kind'] not in KINDS or (key in sessions and s!=sessions[key]):
            raise ValueError('invalid or conflicting session')
        numeric(s['LearningCostWh'])
        sessions[key] = s
    seen,linked = set(),set()
    mission,baseline = [],[]
    for r in data['missions']:
        run = identity(r['run_id'])
        if run in seen:
            raise ValueError('duplicate run')
        seen.add(run)
        uses[digest(r['ModelHashSha256'])].add(run)
        mission.append(numeric(r['energy_wh']))
        if r.get('baseline_wh') is not None:
            baseline.append(numeric(r['baseline_wh']))
        ids = r['session_ids']
        if not isinstance(ids,list) or not ids:
            raise ValueError('session provenance required')
        for key in ids:
            if key not in sessions:
                raise ValueError('unknown training session')
            linked.add(key)
    if not seen or linked!=set(sessions):
        raise ValueError('empty or unallocated ledger')
    n = len(seen)
    cost = fsum(s['LearningCostWh'] for s in sessions.values())
    recurring = fsum(s['LearningCostWh'] for s in sessions.values() if s['kind'] in ('online','in_mission'))
    savings = fsum(baseline)-fsum(mission) if len(baseline)==n else None
    margin = (savings-recurring)/n if savings is not None else None
    return dict(missions=n,unique_sessions=len(linked),total_learning_wh=cost,
                reused_model_count=sum(len(v)>1 for v in uses.values()),
                amortized_learning_wh=cost/n,mission_wh=fsum(mission),net_mission_wh=fsum(mission)+cost,
                lifetime_benefit_wh=None if savings is None else savings-cost,
                break_even_missions=ceil((cost-recurring)/margin) if margin and margin>0 else None,
                break_even_status='unknown' if margin is None else 'no_savings' if margin<=0 else 'projected')


def pilot_energy(rows):
    pairs,gaps = match(rows,'learning_arm',('Fixed','Active'))
    if gaps or not pairs or any(r['errors'] for r in rows):
        raise ValueError('incomplete pilot')
    grouped = defaultdict(list)
    for _,r in pairs:
        grouped[r['model_hash']].append(r)
    if not all(len(g)==3 and len({x['adt_mode'] for x in g})==3 and
               len({(x['learning_cost_wh'],x['family'],x['seed']) for x in g})==1 for g in grouped.values()):
        raise ValueError('unsupported sharing assumption')
    baseline = fsum(a['energy_wh'] for a,b in pairs)
    energy = fsum(b['energy_wh'] for a,b in pairs)
    costs = [fsum(b['learning_cost_wh'] for a,b in pairs),
             fsum(g[0]['learning_cost_wh'] for g in grouped.values())]
    return dict(active_runs=len(pairs),prefix_groups=len(grouped),verified_sessions=None,
                verified_reuse=None,baseline_wh=baseline,mission_wh=energy,
                scenarios=[dict(assumption=name,learning_wh=c,amortized_wh=c/len(pairs),
                                net_wh=energy+c,lifetime_benefit_wh=baseline-energy-c,
                                break_even_status='no_savings' if energy>=baseline else 'unknown')
                           for name,c in zip(('independent_runs','shared_across_three_modes'),costs)])
