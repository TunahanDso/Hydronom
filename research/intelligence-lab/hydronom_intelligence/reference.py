"""Synthetic scalar reference plant. Truth is separate from observations."""
import math
import random
import hashlib


def reference(seed=0,case='base',noise=0.,n=401,dt=.05,split='train'):
    rng = random.Random(seed)
    if case=='slow_sampling':
        dt=.2
    v = r = u = 0.
    samples,commands = [],[]
    for i in range(n):
        t = i*dt
        change = i>=n//2
        mass = 10*(1+(.1 if case=='mass10' else .25 if case=='mass25' else 0)*change)
        drag = 2*(1+.2*(i/n if case=='gradual' else int(change and case=='drag20')))
        quad = 0 if case=='linear' else .7
        gain = 1.2*(.85 if case=='gain15' and change else 1.)
        cmd = 0. if case=='still' else 18*math.sin(t*1.3+seed)+8*math.sin(t*3.7)
        torque = 4*math.cos(t*1.6+seed)
        commands.append(cmd)
        bias = .25 if change and (case=='bias' or case=='pulse' and i<n*.6) else 0
        obs = dict(simTimeSec=t,desiredFx=cmd,achievedFx=u,achievedTz=torque,
                   estimatedState=dict(surge_mps=v+bias+rng.gauss(0,noise),yaw_rad_s=r+rng.gauss(0,noise)))
        samples.append(obs)
        extra = 4 if case=='environment' and change else 0
        v += dt*(u+extra-drag*v-quad*abs(v)*v)/mass
        r += dt*(torque-.6*r-.2*abs(r)*r)/3
        u += dt*(gain*(commands[i-2] if i>=2 else 0.)-u)/.35
    if case=='gap':
        del samples[n//3]
    if case=='latency':
        for j in range(n-1,0,-1):
            samples[j]['estimatedState']=samples[j-1]['estimatedState']
    identity = f'{case}-{seed}-{noise}-{split}'
    return dict(provenance='SYNTHETIC',units='SI',frame='body',dt=dt,split=split,
                family='synthetic',vehicle_id='reference',profile_digest=hashlib.sha256(b'synthetic-plant-v1').hexdigest(),
                seed=seed,run_id=identity,mission_id=identity,scenario_id=identity,samples=samples)
