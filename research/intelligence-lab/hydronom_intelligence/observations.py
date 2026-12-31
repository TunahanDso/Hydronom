"""Uniform SI, body-axis observations. Force at k drives interval [k,k+1)."""
import math
import numpy as np

PROVENANCE = ('ANALYTICAL_REFERENCE','SYNTHETIC','HYDRONOM_SIL','REPLAY','PHYSICAL')


def scalar(x):
    if type(x) not in (float,int) or not math.isfinite(x):
        raise ValueError('missing or nonfinite measurement')
    return float(x)


def prepare(d,axis='surge',smooth=1.0):
    if d['frame']!='body' or d['units']!='SI' or d['provenance'] not in PROVENANCE:
        raise ValueError('invalid frame, units or provenance')
    if not all(d.get(k) for k in ('run_id','scenario_id','vehicle_id','profile_digest','mission_id')):
        raise ValueError('missing identity')
    dt = scalar(d['dt'])
    if dt<=0 or not 0<smooth<=1:
        raise ValueError('step or filter')
    key,force = {'surge':('surge_mps','achievedFx'),'yaw':('yaw_rad_s','achievedTz'),
                 'actuator':('achievedFx','desiredFx')}[axis]
    t,v,u,sigma = [],[],[],[]
    for sample in d['samples']:
        if sample.get('run_id',d['run_id'])!=d['run_id']:
            raise ValueError('mixed run')
        time = scalar(sample['simTimeSec'])
        if t and not math.isclose(time-t[-1],dt,rel_tol=1e-6,abs_tol=1e-9):
            raise ValueError('duplicate, reordered or missing observation')
        t.append(time)
        # Project an explicit allowlist. Never pass a raw record to a learner.
        state = sample if axis=='actuator' else sample['estimatedState']
        z = scalar(state[key])
        v.append(z if not v else smooth*z+(1-smooth)*v[-1])
        u.append(scalar(sample[force]))
        sigma.append(scalar(sample.get('residual_sd',1)))
        if sigma[-1]<=0:
            raise ValueError('invalid uncertainty')
    if len(t)<2:
        raise ValueError('insufficient samples')
    return tuple(map(np.asarray,(t,v,u,sigma)))


def split_check(a,b):
    if a.get('seed') is not None or b.get('seed') is not None or 'HYDRONOM_SIL' in (a.get('provenance'),b.get('provenance')):
        if any(type(d.get('seed')) is not int for d in (a,b)) or a['seed']==b['seed']:
            raise ValueError('missing or overlapping seed')
    if a.get('provenance')!=b.get('provenance'):
        raise ValueError('different provenance')
    if a['run_id']==b['run_id'] or a['mission_id']==b['mission_id'] or a['scenario_id']==b['scenario_id']:
        raise ValueError('training and validation identities overlap')
    if any(a[k]!=b[k] for k in ('vehicle_id','profile_digest','frame','units','dt')):
        raise ValueError('unmatched profile or sampling')
    if a.get('split')!='train' or b.get('split')!='test':
        raise ValueError('split labels')


def interval(v,u,dt):
    # Label becomes available at the end of each interval, not at the start.
    return np.column_stack((u[:-1],-v[:-1],-abs(v[:-1])*v[:-1])),np.diff(v)/dt
