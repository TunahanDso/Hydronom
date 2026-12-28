import hashlib
import json
import math
import time
from collections import deque
import numpy as np
from .observations import prepare,interval,split_check
from .identification import train,Estimator,METHODS
from .registry import Registry,canonical
from .reference import reference


def wrap(angle):
    return math.atan2(math.sin(angle),math.cos(angle))


def horizons(m,d,axis='surge',seconds=(.1,.25,.5,1,2,5),conditional=False):
    _,v,u,_=prepare(d,axis)
    dt=d['dt']
    result={}
    for h in seconds:
        steps=round(h/dt)
        if not math.isclose(steps*dt,h) or not 0<steps<len(v):
            continue
        z=v[:-steps].copy()
        displacement=np.zeros_like(z)
        target=np.zeros_like(z)
        a,b,c=m.beta
        for j in range(steps):
            f=u[j:j+len(z)] if conditional else u[:len(z)]
            displacement+=z*dt
            target+=v[j:j+len(z)]*dt
            z+=dt*(a*f-b*z-c*abs(z)*z)
        diff=displacement-target
        if axis=='yaw':
            diff=np.arctan2(np.sin(diff),np.cos(diff))
        err=z-v[steps:]
        if not np.isfinite(err).all():
            raise ValueError('divergent rollout')
        result[str(h)]=dict(n=len(err),rate_rmse=float(np.sqrt(np.mean(err**2))),
                            integrated_rmse=float(np.sqrt(np.mean(diff**2))),
                            bias=float(err.mean()),maximum=float(max(abs(err))))
    return dict(axis=axis,mode='conditional_future_input' if conditional else 'held_input',
                horizons=result)


def detect(errors,baseline,dt,margin=.01,window=10,onset=None):
    """Absolute errors, threshold parameters fixed before scoring."""
    if min(window,dt,margin)<=0 or len(baseline)<2 or not np.isfinite([*errors,*baseline]).all():
        raise ValueError('invalid detector input')
    center=float(np.mean(baseline))
    recent=deque(baseline,maxlen=window)
    cu=ph=0.
    alarms={k:[] for k in ('rolling','cusum','page_hinkley','adaptive')}
    mean=center
    for i,e in enumerate(errors):
        if e>np.mean(recent)+max(margin,3*np.std(recent)):
            alarms['adaptive'].append(i)
        recent.append(e)
        if np.mean(recent)>center+margin:
            alarms['rolling'].append(i)
        cu=max(0.,cu+e-center-margin/2)
        mean+=(e-mean)/(len(baseline)+i+1)
        ph=max(0.,ph+e-mean-margin/2)
        if cu>window*margin:
            alarms['cusum'].append(i)
            cu=0
        if ph>window*margin:
            alarms['page_hinkley'].append(i)
            ph=0
    out={}
    for k,events in alarms.items():
        after=[i for i in events if onset is not None and i>=onset]
        out[k]=dict(alarms=events,delay_s=(after[0]-onset)*dt if after else None,
                    false_positive_fraction=sum(i<onset for i in events)/onset if onset else None,
                    missed_change=not after if onset is not None else None)
    return out


def replay(data,method='forgetting',onset=None):
    t,v,u,sd=prepare(data)
    x,y=interval(v,u,data['dt'])
    m=Estimator(method)
    curve=[]
    for i,(row,label) in enumerate(zip(x,y)):
        before,after=m.update(row,label)
        curve.append(dict(t=float(t[i+1]),before=before,after=after,label=float(label),beta=m.beta.tolist()))
    errors=[abs(s['before']-s['label']) for s in curve]
    cut=min(50,len(errors)//3)
    if cut<2 or onset is not None and not cut<onset<len(errors):
        raise ValueError('insufficient warmup or invalid change point')
    recovery=None
    retention=None
    if onset is not None:
        threshold=max(.01,2*float(np.mean(errors[cut:onset])))
        for i in range(onset,len(errors)-9):
            if max(errors[i:i+10])<=threshold:
                recovery=(i+9-onset)*data['dt']
                break
        # Frozen early interval, diagnostic only; no update with old data.
        old=x[:cut]
        retention=float(np.mean(abs(old@m.beta-y[:cut]))-
                        np.mean(abs(old@curve[onset-1]['beta']-y[:cut])))
    return dict(recovery_s=recovery,old_mae_increase=retention,
                parameter_sd=np.std([r['beta'] for r in curve[cut:]],axis=0).tolist(),
                curve=curve,prequential_rmse=float(np.sqrt(np.mean(np.square(errors)))),
                change=detect(errors[cut:],errors[cut//2:cut],data['dt'],onset=None if onset is None else onset-cut))


def evaluate(a,b,method,axis='surge'):
    split_check(a,b)
    m=train(a,method,axis)
    info=m.serialize()
    if info['coefficients'] is None:
        return dict(info,validation=None)
    _,v,u,_=prepare(b,axis)
    validation=m.evaluate(*interval(v,u,b['dt']))
    return dict(info,validation=validation,prediction=horizons(m,b,axis))


def export(a,b,method,path,session):
    result=evaluate(a,b,method)
    if not result['physical']:
        raise ValueError('no defensible physical parameters')
    def sha(obj):
        return hashlib.sha256(canonical(obj).encode()).hexdigest()
    record=dict(ModelId=method+'-'+session,ModelVersion='1',VehicleId=a['vehicle_id'],
        VehicleFamily=a['family'],ProfileHashSha256=a['profile_digest'],TrainingSessionId=session,
        DatasetId=sha(a),ValidationDatasetId=sha(b),Algorithm=method,Hyperparameters=result['hyperparameters'],
        Parameters=dict(zip(('m_eff','d1','d2'),result['physical'])),
        ParameterUnits=dict(m_eff='kg',d1='kg/s',d2='kg/m'),
        ModelHashSha256=sha([method,result['coefficients']]),Coefficients=result['coefficients'],
        Diagnostics=result['diagnostics'],ValidationMetrics=result['validation'],
        Limitations='scalar body surge only; measured force; not authorized for deployment')
    for key in ('OperatingEnvelope','ParentModelHashSha256','LearningCostWh','SourceCommitSha'):
        if key in a:
            record[key]=a[key]
    db=Registry(path)
    saved=db.register(record,a['run_id'])
    restored=db.inspect(saved['artifact']['ArtifactSha256'])['artifact']
    _,v,u,_=prepare(b)
    x,_=interval(v,u,b['dt'])
    if not np.array_equal(x@restored['Coefficients'],x@result['coefficients']):
        raise ValueError('registry mismatch')
    return saved


CASES=('base','linear','mass10','mass25','gain15','drag20','gradual','pulse','bias','environment','latency','slow_sampling','still')


def benchmark(seeds=10):
    if not 1<=seeds<=100:
        raise ValueError('seed count')
    results,performance=[],[]
    for case in CASES:
        for noise in (0.,.005):
            for seed in range(seeds):
                a=reference(seed,case,noise)
                b=reference(seed+100,case,noise,split='test')
                split_check(a,b)
                _,v,u,_=prepare(b)
                x,y=interval(v,u,b['dt'])
                for method in METHODS:
                    start=time.perf_counter()
                    m=train(a,method)
                    performance.append(dict(index=len(results),fit_ms=(time.perf_counter()-start)*1000,
                                            state_bytes=m.P.nbytes+m.beta.nbytes+getattr(getattr(m,'theta',None),'nbytes',0)))
                    info=m.serialize()
                    valid=info['coefficients'] is not None
                    predicted=m.predict(x) if valid else None
                    physical=info['physical']
                    rec=dict(case=case,noise=noise,seed=seed,method=method,physical=physical,
                             diagnostic=info['diagnostics']['status'],bounds_ok=info['bounds_ok'],
                             validation=m.evaluate(x,y) if valid else None,
                             mass_error_kg=physical[0]-(12.5 if case=='mass25' else 11 if case=='mass10' else 10) if physical else None,
                             errors_every_20=(predicted-y)[::20].tolist() if valid else [])
                    if method in ('rls','forgetting','ekf') and valid:
                        online=Estimator(method)
                        _,v0,u0,_=prepare(a)
                        xx,yy=interval(v0,u0,a['dt'])
                        rec['convergence']=[]
                        for i,(row,target) in enumerate(zip(xx,yy)):
                            pre,_=online.update(row,target)
                            if i%20==19:
                                rec['convergence'].append([i+1,pre-target,*online.beta.tolist()])
                    results.append(rec)
    return dict(provenance='SYNTHETIC',runs=results,performance=performance)
