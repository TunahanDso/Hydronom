import unittest
from pathlib import Path
from hydronom_intelligence.mission_validation import analyze,pinned,match_runs,project

DATA=Path(__file__).resolve().parents[3]/'docs/architecture/roadmap-v2/evidence/autonomy_pkg03_v2_stage_b_135/'


class Campaign(unittest.TestCase):
    def test_pinned(self):
        d=analyze(DATA)
        self.assertEqual(len(d['groups']),45)
        self.assertEqual(len(d['contrasts']),27)
        self.assertEqual(d['ledger']['unique_sessions'],30)
        self.assertAlmostEqual(d['active_percent']['allocated_wh'],7.63496926)
        self.assertAlmostEqual(d['active_percent']['full_charge_wh'],19.63847642)
        self.assertFalse(d['audit']['usable_for_fit'])
        self.assertEqual(d['splits']['fit_runs'],[])
        self.assertEqual(sum(p['projected_missions'] is not None for p in d['payback']),3)

    def test_reject_bad_links(self):
        for field in ['seed','vehicle_id','scenario_id','adt_mode','run_id']:
            rows,book,_=pinned(DATA)
            rows[0][field]='wrong'
            if field=='run_id':
                rows[0][field]=rows[1][field]
            with self.assertRaises(ValueError):
                match_runs(rows,book)
        rows,book,_=pinned(DATA)
        book['missions'][0]['energy_wh']+=1
        with self.assertRaises(ValueError):
            match_runs(rows,book)

    def test_conditional_payback(self):
        self.assertEqual(project(2,.75,90)['projected_missions'],3)
        self.assertEqual(project(2,.75,90)['projected_minutes'],4)
        self.assertIsNone(project(2,0,90)['projected_minutes'])
        self.assertEqual(project(2,-1,90)['status'],'INCONCLUSIVE')
