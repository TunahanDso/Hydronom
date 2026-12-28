import unittest
from hydronom_intelligence.analysis import paired, telemetry, compare, t_pvalue
from test_data import BASE


class Stats(unittest.TestCase):
    def test_exact(self):
        s = paired([0]*8,[1]*8)
        self.assertEqual(s['p'],2/256)
        self.assertIsNone(s['percent'])
        self.assertEqual(paired([0]*8,[1]*8,binary=True)['p'],2/256)
        self.assertAlmostEqual(t_pvalue(1,1),.5)
        self.assertAlmostEqual(t_pvalue(2.228139,10),.05,5)

    def test_repeat(self):
        a,b = [1,2,3],[4,3,2]
        self.assertEqual(paired(a,b),paired(a,b))
        self.assertEqual(paired(a,b)['delta'],1)

    def test_trajectory(self):
        for v,status in [(2,'INCONCLUSIVE'),(1,'IMPROVED'),(3,'DEGRADED')]:
            rows = [dict(BASE,errors=[],seed=i,git_commit_sha=g,**telemetry([{'crossTrackErrorM':x}]))
                    for i in range(10) for g,x in [('a',2),('b',v)]]
            r,_ = compare(rows,'git_commit_sha',('a','b'))
            self.assertEqual(r[0]['status'],status)

    def test_energy(self):
        out = telemetry([dict(estX=0,estY=0,energyStepWh=2,prediction=2,truth=1),
                         dict(estX=3,estY=4,energyStepWh=-1,prediction=0,truth=1)])
        self.assertEqual(out['net_wh'],1)
        self.assertEqual(out['wh_per_m'],.4)
        self.assertEqual(out['prediction_None']['rmse'],1)
