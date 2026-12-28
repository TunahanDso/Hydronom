import importlib.util
import unittest
if importlib.util.find_spec('numpy') is None:
    raise unittest.SkipTest('Install the learning extra for Package 04')

import numpy as np
from hydronom_intelligence.reference import reference
from hydronom_intelligence.observations import prepare,split_check
from hydronom_intelligence.identification import train,diagnose,actuator,Estimator


class Identification(unittest.TestCase):
    def test_recovery(self):
        d=reference()
        for method in ('ols','rls','wls','huber'):
            np.testing.assert_allclose(train(d,method).serialize()['physical'],[10,2,.7],atol=.001)
        np.testing.assert_allclose(train(d,axis='yaw').serialize()['physical'],[3,.6,.2],atol=.001)
        a=actuator(d)
        np.testing.assert_allclose([a['delay_s'],a['gain'],a['tau_s']],[.1,1.2,.35])

    def test_failures(self):
        self.assertIsNone(train(reference(case='still')).serialize()['physical'])
        with self.assertRaises(ValueError):
            prepare(reference(case='gap'))
        for v in (0,-1,float('nan'),float('inf')):
            d=reference()
            d['samples'][1]['simTimeSec']=v
            with self.assertRaises(ValueError):
                prepare(d)
        with self.assertRaises(ValueError):
            prepare(dict(reference(),dt=0))
        with self.assertRaises(ValueError):
            split_check(reference(),reference())
        d=reference()
        del d['samples'][0]['achievedFx']
        with self.assertRaises(KeyError):
            train(d)

    def test_diagnostics(self):
        z=np.arange(20.)
        self.assertIn('UNIDENTIFIABLE',diagnose(np.column_stack((z,z,z*z)))['status'])
        self.assertIn('WEAKLY_IDENTIFIABLE',diagnose(np.column_stack((z,z+1e-6,z*z)))['status'])
        m=train(reference(noise=.005))
        m.beta[0]=-1
        self.assertIsNone(m.serialize()['physical'])

    def test_leakage(self):
        a=reference()
        b=reference()
        b['samples'][1]['truth']={'mass':123}
        np.testing.assert_equal(train(a).beta,train(b).beta)
        b['samples'][-1]['estimatedState']['surge_mps']=123
        np.testing.assert_equal(prepare(a,smooth=.5)[1][:-1],prepare(b,smooth=.5)[1][:-1])
        self.assertEqual(Estimator('rls').update(np.ones(3),2)[0],0)
