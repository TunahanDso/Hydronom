import unittest
from pathlib import Path
from hydronom_intelligence.data import load,match,MODES


class Evidence(unittest.TestCase):
    def test_ac20(self):
        path = Path(__file__).resolve().parents[3]/'docs/architecture/roadmap-v2/evidence/ac20_450run_campaign/ac20_campaign_cells.csv'
        if not path.exists():
            self.skipTest('AC20 evidence not present')
        rows,issues,_ = load(path)
        self.assertFalse(issues)
        self.assertEqual(len(rows),450)
        self.assertEqual(len(match(rows)[0]),150)
        self.assertEqual(len(match(rows,'adt_mode',MODES)[0]),150)
        self.assertEqual(sum(r['passed'] for r in rows),446)
        self.assertEqual(sum(r['mission_completed'] for r in rows),0)
