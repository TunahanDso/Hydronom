import importlib.util
import unittest
if importlib.util.find_spec('numpy') is None:
    raise unittest.SkipTest('learning extra required')
from hydronom_intelligence.validation_trials import *


class Stress(unittest.TestCase):
    def test_separation(self):
        a=reference(1)
        b=reference(2,split='test')
        split_check(a,b)
        for k in ('seed','mission_id','scenario_id','run_id'):
            with self.assertRaises(ValueError):
                split_check(a,{**b,k:a[k]})
        with self.assertRaises(ValueError):
            train(b)

    def test_recovery(self):
        self.assertAlmostEqual(train(reference(),'integral').serialize()['physical'][0],10)
        self.assertIsNone(train(reference(case='still'),'integral').serialize()['physical'])

    def test_rejection(self):
        t=trials()
        self.assertEqual(t['checks']['wrong_mass'],'REJECT_VALIDATION_ERROR')
        self.assertEqual(t['checks']['stationary'],'REJECT_UNIDENTIFIED_OR_INVALID')
        self.assertEqual(t['provenance'],'SYNTHETIC')
        self.assertEqual(len(t['detectors']),200)
        self.assertEqual(t['metrics']['integral']['valid'],20)

    def test_report_reproducible(self):
        from hydronom_intelligence.p05 import main
        from tempfile import TemporaryDirectory
        from pathlib import Path
        import json
        with TemporaryDirectory() as tmp:
            args=['--output',tmp]
            main(args)
            first=(Path(tmp)/'validation.json').read_bytes()
            main(args)
            self.assertEqual(first,(Path(tmp)/'validation.json').read_bytes())
            data=json.loads(first)
            self.assertEqual(data['provenance'],'HYDRONOM_SIL')
            self.assertEqual(data['synthetic']['provenance'],'SYNTHETIC')
            self.assertTrue(all(x['exact_p']>=.25 for x in data['contrasts']))
