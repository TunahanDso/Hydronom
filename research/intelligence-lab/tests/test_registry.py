import unittest
import tempfile
import sqlite3
from pathlib import Path
from hydronom_intelligence.registry import Registry
from hydronom_intelligence.ledger import ledger

MODEL = dict(ModelId='synthetic',ModelVersion='1',VehicleId='V',VehicleFamily='test',
             ModelHashSha256='a'*64,ProfileHashSha256='b'*64,Parameters={'mass':1},ParameterUnits={'mass':'kg'})
SESSION = dict(TrainingSessionId='S',kind='shared',LearningCostWh=4)
RUN = dict(run_id='1',session_ids=['S'],ModelHashSha256='a'*64,energy_wh=3,baseline_wh=5)


class Records(unittest.TestCase):
    def test_registry(self):
        with tempfile.TemporaryDirectory() as t:
            db = Registry(Path(t)/'lab.db')
            r = db.register(MODEL,'one')
            db.register(r['artifact'],'two')
            self.assertEqual(db.inventory()[0]['run_ids'],['one','two'])
            with self.assertRaises(sqlite3.IntegrityError):
                db.register(dict(MODEL,VehicleId='other'))
            with self.assertRaises(ValueError):
                db.register(dict(r['artifact'],VehicleId='other'))
            with self.assertRaises(ValueError):
                db.register(dict(MODEL,ModelHashSha256='a'*12))

    def test_sessions(self):
        data = dict(sessions=[SESSION,SESSION],missions=[RUN,dict(RUN,run_id='2')])
        r = ledger(data)
        self.assertEqual((r['total_learning_wh'],r['break_even_missions'],r['lifetime_benefit_wh']),(4,2,0))
        data['sessions'].append(dict(SESSION,TrainingSessionId='T'))
        data['missions'][1]['session_ids']=['T']
        self.assertEqual(ledger(data)['total_learning_wh'],8)
        data['sessions'].append(dict(SESSION,LearningCostWh=1))
        with self.assertRaises(ValueError):
            ledger(data)

    def test_online(self):
        self.assertEqual(ledger(dict(sessions=[dict(SESSION,kind='online')],missions=[RUN]))['break_even_status'],'no_savings')
