import importlib.util
import unittest
if importlib.util.find_spec('numpy') is None:
    raise unittest.SkipTest('Install the learning extra for Package 04')

from pathlib import Path
from tempfile import TemporaryDirectory
from hydronom_intelligence.validation import *


class Predictive(unittest.TestCase):
    def test_ekf(self):
        m=train(reference(),'ekf')
        np.testing.assert_allclose(m.serialize()['physical'],[10,2,.7],atol=.05)
        q=replay(reference(case='mass25'),'ekf',200)
        self.assertIsNotNone(q['old_mae_increase'])

    def test_horizons(self):
        d=reference()
        m=train(d)
        h=horizons(m,d,conditional=True)['horizons']
        self.assertEqual(len(h),6)
        self.assertLess(h['5']['rate_rmse'],1e-8)
        self.assertAlmostEqual(wrap(2*math.pi-.01),-.01)

    def test_causality(self):
        a=reference()
        b=reference()
        b['samples'][100]['estimatedState']['surge_mps']+=1
        x=replay(a)['curve']
        y=replay(b)['curve']
        self.assertEqual(x[:99],y[:99])
        self.assertEqual(x[99]['before'],y[99]['before'])
        self.assertNotEqual(x[99]['after'],y[99]['after'])

    def test_registry(self):
        with TemporaryDirectory() as tmp:
            r=export(reference(),reference(10,split='test'),'ols',Path(tmp)/'models.db','synthetic')
            self.assertAlmostEqual(r['artifact']['Parameters']['m_eff'],10)
            self.assertEqual(len(r['artifact']['ArtifactSha256']),64)

    def test_change(self):
        r=detect([0]*10+[1]*20,[0]*10,.05,onset=10)
        self.assertEqual(r['cusum']['false_positive_fraction'],0)
        self.assertFalse(r['cusum']['missed_change'])

    def test_determinism(self):
        a=benchmark(1)['runs']
        self.assertEqual(a,benchmark(1)['runs'])
        self.assertTrue(all(x['physical'] is None for x in a if x['case']=='still'))
