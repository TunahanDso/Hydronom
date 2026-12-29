"""Acceleration-domain identification. External applied wrench must be measured."""
import numpy as np
from .observations import prepare,interval

METHODS = ('ols','wls','ridge','rls','forgetting','huber','ekf','fixed')


def diagnose(x):
    n,p=x.shape
    norm=np.linalg.norm(x,axis=0)
    z=x/np.where(norm>0,norm,1)
    _,s,vt=np.linalg.svd(z,full_matrices=n<p)
    rank=int(np.linalg.matrix_rank(z))
    cond=float(s[0]/s[-1]) if rank==p else None
    status=[]
    for i in range(p):
        if n<=p:
            label='INSUFFICIENT_DATA'
        elif norm[i]<1e-9:
            label='INSUFFICIENT_EXCITATION'
        elif np.linalg.norm(vt[rank:,i])>1e-7:
            label='UNIDENTIFIABLE'
        elif cond is None or cond>1e4 or norm[i]/np.sqrt(n)<1e-5:
            label='WEAKLY_IDENTIFIABLE'
        else:
            label='IDENTIFIABLE'
        status.append(label)
    return dict(rank=rank,singular_values=s.tolist(),condition=cond,status=status,
                normalized_gram=(z.T@z).tolist())


class Estimator:
    def __init__(self,method='ols',ridge=.01,forget=.98):
        if method not in METHODS or not 0<forget<=1 or ridge<=0:
            raise ValueError('method or tuning')
        self.method,self.ridge,self.forget=method,ridge,forget
        self.reset()

    def reset(self):
        self.beta=np.array([1/12,.15,.04]) if self.method=='fixed' else np.zeros(3)
        self.P=np.eye(3)*1e5
        self.diagnostics={}
        if self.method=='ekf':
            self.theta=np.log([12.,1.8,.48])
            self.P=np.eye(3)*.25
            self.beta=self.transform(self.theta)

    @staticmethod
    def transform(theta):
        m,d,q=np.exp(theta)
        return np.array([1/m,d/m,q/m])

    def predict(self,x):
        return np.asarray(x)@self.beta

    def update(self,x,y):
        if self.method=='ekf':
            # Nonlinear scalar measurement h=(F-d*v-q*|v|v)/m, log parameters.
            prior=float(self.predict(x))
            h=np.array([-prior,x[1]*self.beta[1],x[2]*self.beta[2]])
            cov=self.P+np.eye(3)*1e-6
            gain=cov@h/(h@cov@h+.01)
            self.theta+=gain*(y-prior)
            if not np.isfinite(self.theta).all() or max(abs(self.theta))>25:
                raise ValueError('divergent EKF')
            a=np.eye(3)-np.outer(gain,h)
            self.P=a@cov@a.T+.01*np.outer(gain,gain)
            self.beta=self.transform(self.theta)
            return prior,float(self.predict(x))
        if self.method not in ('rls','forgetting'):
            raise ValueError('batch method')
        lam=self.forget if self.method=='forgetting' else 1.
        a=self.P@x
        gain=a/(lam+x@a)
        before=float(self.predict(x))
        self.beta+=gain*(y-before)
        self.P=(self.P-np.outer(gain,a))/lam
        self.P=(self.P+self.P.T)/2
        return before,float(self.predict(x))

    def fit(self,x,y,sd=None):
        self.reset()
        self.diagnostics=diagnose(x)
        if self.method in ('rls','forgetting','ekf'):
            for row,target in zip(x,y,strict=True):
                self.update(row,target)
        elif self.method=='ridge':
            self.beta=np.linalg.solve(x.T@x+self.ridge*np.eye(3),x.T@y)
        elif self.method!='fixed':
            w=1/np.asarray(sd) if self.method=='wls' and sd is not None else np.ones(len(y))
            for _ in range(15 if self.method=='huber' else 1):
                self.beta=np.linalg.lstsq(x*w[:,None],y*w,rcond=None)[0]
                residual=abs(y-self.predict(x))
                w=np.sqrt(np.minimum(1.,1.345*np.median(residual)/.67449/np.maximum(residual,1e-12)+1e-12))
        if self.method=='ols' and len(y)>3 and self.diagnostics['rank']==3:
            e=y-self.predict(x)
            cov=np.linalg.pinv(x.T@x)*(e@e)/(len(y)-3)
            self.diagnostics['coefficient_covariance']=cov.tolist()
            scale=np.sqrt(np.maximum(np.diag(cov),1e-30))
            self.diagnostics['correlation']=(cov/np.outer(scale,scale)).tolist()
        return self

    def evaluate(self,x,y):
        err=self.predict(x)-y
        return dict(rmse=float(np.sqrt(np.mean(err**2))),bias=float(err.mean()),maximum=float(max(abs(err))))

    def serialize(self):
        ok=all(s=='IDENTIFIABLE' for s in self.diagnostics['status'])
        a,b,c=self.beta
        valid=bool(np.isfinite(self.beta).all() and a>0 and min(b,c)>=-1e-9)
        values=[1/a,max(0.,b/a),max(0.,c/a)] if ok and valid and self.method!='fixed' else None
        return dict(method=self.method,coefficients=self.beta.tolist() if ok else None,
                    physical=list(map(float,values)) if values else None,bounds_ok=valid,diagnostics=self.diagnostics,
                    hyperparameters=dict(ridge=self.ridge,forget=self.forget,ekf_q=1e-6,ekf_r=.01))


def train(data,method='ols',axis='surge'):
    if data.get('split')!='train':
        raise ValueError('fit requires train split')
    _,v,u,sd=prepare(data,axis)
    if axis=='actuator':
        raise ValueError('use actuator fit')
    x,y=interval(v,u,data['dt'])
    if method=='integral':
        # Integrate each completed 5-step window. This cancels interior
        # finite-difference noise without averaging the nonlinear regressor first.
        if len(y)<8:
            raise ValueError('short integration record')
        design=np.lib.stride_tricks.sliding_window_view(x,5,axis=0).mean(axis=2)
        target=(v[5:]-v[:-5])/(5*data['dt'])
        model=Estimator('ols').fit(design,target)
        model.method='integral'
        model.diagnostics.pop('coefficient_covariance',None)
        model.diagnostics.pop('correlation',None)
        model.diagnostics['window_steps']=5
        return model
    return Estimator(method).fit(x,y,sd[:-1])


def actuator(data,max_lag=8):
    t,v,u,_=prepare(data,'actuator')
    ix=np.arange(max_lag,len(t)-1)
    if len(ix)<12:
        raise ValueError('short record')
    candidates=[]
    for lag in range(max_lag+1):
        x=np.column_stack((v[ix],u[ix-lag]))
        if np.linalg.matrix_rank(x)<2:
            continue
        a,b=np.linalg.lstsq(x,v[ix+1],rcond=None)[0]
        if 0<a<1 and b>0:
            candidates.append((float(np.mean((v[ix+1]-x@[a,b])**2)),lag,a,b))
    if not candidates:
        raise ValueError('insufficient actuator excitation')
    error,lag,a,b=min(candidates)
    return dict(delay_s=lag*data['dt'],gain=b/(1-a),tau_s=data['dt']/(1-a),mse=error)
