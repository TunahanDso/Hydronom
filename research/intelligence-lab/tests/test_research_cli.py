"""Synthetic subprocess tests and an optional pinned pilot."""
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from hydronom_intelligence.lifecycle import validate,compatibility,drift
from hydronom_intelligence.planning import plan

ROOT = Path(__file__).resolve().parents[1]
EX = ROOT/'examples'/'synthetic'
AC20 = ROOT.parents[1]/'docs/architecture/roadmap-v2/evidence/ac20_450run_campaign/ac20_campaign_cells.csv'


def example(name):
    return json.loads((EX/(name+'.json')).read_text(encoding='utf8'))


def cli(command,name=None,*args):
    cmd = [sys.executable,'-m','hydronom_intelligence',*command.split()]
    if name:
        cmd += ['--input',str(EX/(name+'.json'))]
    return json.loads(subprocess.run(cmd+list(args),cwd=ROOT,capture_output=True,check=True,text=True).stdout)


class Research(unittest.TestCase):
    def test_registry_commands(self):
        with tempfile.TemporaryDirectory() as tmp:
            db = str(Path(tmp)/'test.sqlite')
            r = cli('model register','LearningModelArtifact','--db',db,'--run','R')
            sha = r['artifact']['ArtifactSha256']
            self.assertEqual(cli('model list',None,'--db',db),[r])
            self.assertEqual(cli('model inspect',None,'--db',db,'--sha',sha),r)

    def test_compare(self):
        r = cli('model compare','ModelEvaluation')
        self.assertAlmostEqual(r['MetricDiff']['prediction_rmse'],-.1)

    def test_gates(self):
        self.assertEqual(cli('model validate','ModelEvaluation')['Decision'],'RECOMMEND_PROMOTION')
        d = example('ModelEvaluation')
        self.assertEqual(validate(dict(d,compatible=None))['Decision'],'REQUIRE_MORE_DATA')
        self.assertEqual(validate(dict(d,candidate=d['current']))['Decision'],'RETAIN_CURRENT')
        d['candidate']['failure_rate']=.8
        self.assertEqual(validate(d)['Decision'],'REJECT_CANDIDATE')
        self.assertEqual(validate(dict(d,deployed=True))['Decision'],'RECOMMEND_ROLLBACK')

    def test_drift(self):
        r = cli('model drift','ModelDrift')
        self.assertEqual((r['transient_episodes'],r['false_positives'],r['detection_delay_s']),(1,0,3))
        d = example('ModelDrift')
        del d['onset_s']
        self.assertEqual(drift(dict(d,known_clean=True))['false_positives'],1)
        self.assertIsNone(drift(d)['false_positives'])

    def test_compatibility(self):
        self.assertEqual(cli('model compatibility','ModelCompatibility')['status'],'PROFILE_MATCH_ONLY')
        d = example('ModelCompatibility')
        del d['target']['mass_kg']
        self.assertEqual(compatibility(d)['status'],'UNVERIFIED')
        d['target']['conditions']['wind']=5
        self.assertEqual(compatibility(d)['status'],'INCOMPATIBLE')

    def test_ledger(self):
        r = cli('energy amortization','LearningEnergyLedger')
        self.assertEqual((r['total_learning_wh'],r['net_mission_wh'],r['break_even_missions']),(4,10,2))

    def test_power(self):
        d = example('plan')
        with self.assertRaises(ValueError):
            plan(dict(d,paired_sd=0))
        with tempfile.TemporaryDirectory() as tmp:
            p = Path(tmp)/'plan.json'
            p.write_text(json.dumps(dict(d,paired_sd=.05)))
            r = cli('experiment plan',None,'--input',str(p))
            self.assertEqual(r['minimum_exact_seeds'],13)
            self.assertEqual([x['runs'] for x in r['campaigns']],[450,900,1350,2250,4500])

    @unittest.skipUnless(AC20.exists(),'AC20 not available')
    def test_pilot(self):
        r = cli('experiment plan','plan','--pilot',str(AC20))
        self.assertAlmostEqual(r['paired_sd'],.04977381606929491)
        self.assertEqual(r['approximate_required_seeds'],20)
        e = cli('energy amortization',None,'--pilot',str(AC20))
        self.assertEqual(e['prefix_groups'],50)
        self.assertIsNone(e['verified_sessions'])
        self.assertAlmostEqual(e['scenarios'][1]['learning_wh'],2.728207)
