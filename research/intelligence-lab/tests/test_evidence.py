"""Synthetic examples of the C# xUnit output, never production evidence."""
import unittest
from tempfile import TemporaryDirectory
from pathlib import Path
from hydronom_intelligence.data import load
from hydronom_intelligence.evidence import enrich,long_line,audit

LINE = ('[Mavera_Slalom_UTurn | Fixed  ] status=MissionTimeout wp=2/4 dur=90.00s '
        'path=10.00m rem=4.00m E=1.2000Wh netE=1.3500Wh coll=0 xte=0.123m '
        'ctrlRms=1.00 unnecHold=1 decChg=2 eco=0 replan=0 predPosRMSE=0.1234m adapt=False')


class Evidence(unittest.TestCase):
    def test_synthetic_long_mission(self):
        with TemporaryDirectory() as tmp:
            path = Path(tmp)/'synthetic.log'
            path.write_text('test output\n'+LINE.replace('.',','))
            rows,issues,_ = load(path)
            self.assertEqual(len(rows),1)
            r = rows[0]
            enrich(r)
            self.assertAlmostEqual(r['total_cost_wh'],1.35)
            self.assertEqual(r['learning_cost_wh'],.15)
            self.assertEqual(r['outcome'],'MissionTimeout')
            self.assertIn('missing seed',issues[0][1])
            self.assertIsNone(r['hold_ratio'])
        with self.assertRaises(ValueError):
            long_line(LINE.replace('Wh','kWh'))

    def test_short_unknown(self):
        r = dict(mission_completed=False,hold_position_ticks=9,energy_wh=1,learning_cost_wh=.5)
        enrich(r,True)
        self.assertEqual(r['outcome'],'short_incomplete')
        self.assertFalse(r['terminal_known'])
        self.assertEqual(r['hold_ratio'],.2)
        self.assertIsNone(r['stalled'])
        enrich(r)
        self.assertEqual(r['outcome'],'unknown')
        self.assertIsNone(r['total_cost_wh'])
        r['terminal_status']='MissionFailed'
        enrich(r)
        self.assertEqual(r['outcome'],'failed')

    def test_stall_requires_motion_intent(self):
        r = dict(samples=[dict(simTimeSec=i,estX=1,estY=0) for i in range(6)])
        enrich(r)
        self.assertEqual(r['idle_s'],5)
        self.assertIsNone(r['stalled'])
        for flag in [True,False]:
            for s in r['samples']:
                s['motionExpected']=flag
            enrich(r)
            self.assertEqual(r['stalled'],flag)

    def test_family(self):
        d = dict(statistics=[dict(n=10,p=2/1024,holm=180/512) for _ in range(180)],
                 rows=[dict(git_commit_sha='producer')],config=dict(levels=['Fixed','Active'],axis='learning_arm'))
        audit(d)
        self.assertEqual(d['experiment_commits'],['producer'])
        self.assertLess(d['holm_family']['first_cutoff'],d['statistics'][0]['best_possible_p'])
        self.assertEqual(d['statistics'][0]['reason'],'Holm >= 0.05')
