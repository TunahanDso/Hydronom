"""Prospective continuous paired endpoint planning; unchanged Holm threshold."""
from statistics import NormalDist,stdev
from math import ceil,sqrt,log2
from .registry import numeric,identity
from .data import match


def plan(d,rows=None):
    alpha,power,effect = (numeric(d[k]) for k in ('alpha','power','mde'))
    m = d['family_size']
    primary,secondary = d['primary'],d['secondary']
    if not 0<alpha<1 or not .5<power<1 or not effect or type(m)!=int or m<1:
        raise ValueError('invalid plan')
    if not primary or len(set(map(identity,primary+secondary)))!=len(primary+secondary) or m<len(primary+secondary):
        raise ValueError('predeclare distinct endpoints and family')
    pilot = {}
    if rows is not None:
        if any(r['errors'] for r in rows):
            raise ValueError('invalid pilot')
        pairs,gaps = match(rows,'learning_arm',('Fixed','Active'))
        if gaps or not pairs:
            raise ValueError('unmatched pilot')
        for a,b in pairs:
            key = '/'.join((a['family'],a['adt_mode']))
            cell = pilot.setdefault(key,{})
            if a['seed'] in cell:
                raise ValueError('repeated pilot seed')
            cell[a['seed']] = b[primary[0]]-a[primary[0]]
        pilot = {k:stdev(v.values()) for k,v in pilot.items()}
    sd = numeric(d['paired_sd']) if 'paired_sd' in d else max(pilot.values())
    if not sd:
        raise ValueError('zero variance: specify prospective paired_sd')
    normal = NormalDist()
    z = normal.inv_cdf(1-alpha/(2*m))
    floor = int(log2(2*m/alpha))+1
    target = max(floor,ceil(((z+normal.inv_cdf(power))*sd/effect)**2))
    results = []
    for n in (10,20,30,50,100):
        mu = effect*sqrt(n)/sd
        results.append(dict(seeds=n,runs=n*45,exact_resolution_possible=n>=floor,
                            normal_power=normal.cdf(mu-z)+normal.cdf(-mu-z),
                            detectable_effect=(z+normal.inv_cdf(power))*sd/sqrt(n),
                            projected_cost=n*45*numeric(d.get('cost_per_run',1))))
    return dict(plan=d,paired_sd=sd,pilot_sd=pilot,endpoint=primary[0],minimum_exact_seeds=floor,
                approximate_required_seeds=target,campaigns=results,method='paired normal approximation, not signed-rank power')
