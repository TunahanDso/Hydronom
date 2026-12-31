"""P05 simulation-only stress suite. No SIL rows enter this module."""
from math import ceil
from statistics import fmean,median
from .identification import train, METHODS
from .observations import split_check,prepare,interval
from .reference import reference
from .validation import detect


def residual(m,data):
    _,v,u,_=prepare(data)
    x,y=interval(v,u,data['dt'])
    return abs(m.predict(x)-y)


def screen(model,calibration,limit):
    info=model.serialize()
    if info['physical'] is None:
        return 'REJECT_UNIDENTIFIED_OR_INVALID'
    if fmean(residual(model,calibration))>limit:
        return 'REJECT_VALIDATION_ERROR'
    return 'RESEARCH_ONLY'


def trials():
    # Predefined seed blocks. Calibration is never used for fitting.
    rows=[]
    for seed in range(20):
        a=reference(seed,noise=.02)
        b=reference(seed+100,noise=.02,split='test')
        split_check(a,b)
        for method in (*METHODS,'integral'):
            m=train(a,method)
            params=m.serialize()['physical']
            rows.append(dict(seed=seed,test_seed=b['seed'],method=method,
                             mass_abs_error=abs(params[0]-10) if params else None,
                             mae=fmean(residual(m,b))))
    metrics={}
    for method in (*METHODS,'integral'):
        sub=[x for x in rows if x['method']==method]
        valid=[r['mass_abs_error'] for r in sub if r['mass_abs_error'] is not None]
        metrics[method]=dict(valid=len(valid),median_mass_error=median(valid) if valid else None,
                             mean_mae=fmean(r['mae'] for r in sub))
    # Calibrate a one-sided bound on whole-mission mean absolute residual.
    source=reference(200,noise=.005)
    fitted=train(source,'integral')
    def score(seed,case='base'):
        run=reference(seed,case,.005,split='test')
        split_check(source,run)
        return fmean(residual(fitted,run))
    calibration=sorted(score(i) for i in range(300,320))
    limit=calibration[ceil(.90*(len(calibration)+1))-1]
    shifts={}
    for case in ('base','mass25','drag20','bias','environment','latency'):
        scores=[score(i,case) for i in range(400,420)]
        shifts[case]=dict(mean_mae=fmean(scores),coverage=sum(x<=limit for x in scores)/len(scores))
    alarms=[]
    for case in ('base','mass25','drag20','pulse','environment'):
        for i in range(500,510):
            d=reference(i,case,.005,split='test')
            split_check(source,d)
            e=residual(fitted,d)
            report=detect(e[100:],e[:100],d['dt'],margin=.05,window=10,onset=100)
            for name,r in report.items():
                alarms.append(dict(case=case,seed=i,method=name,pre_alarm_fraction=r['false_positive_fraction'],
                                   delayed_s=r['delay_s'] if case!='base' else None,
                                   missed=r['missed_change'] if case!='base' else None,
                                   alarm_count=len(r['alarms'])))
    probe=reference(600,noise=.005,split='test')
    split_check(source,probe)
    good=screen(fitted,probe,limit)
    bad=train(source,'integral')
    bad.beta[0]*=2
    return dict(provenance='SYNTHETIC',fit_seeds=[0,19],test_seeds=[100,119],results=rows,
                metrics=metrics,calibration_bound=limit,generalization=shifts,detectors=alarms,
                checks=dict(reference=good,wrong_mass=screen(bad,probe,limit),
                            stationary=screen(train(reference(700,'still')),probe,limit)))
