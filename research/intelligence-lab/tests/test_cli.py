import json
import unittest
import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory
from hashlib import sha256
from test_data import BASE
from hydronom_intelligence.data import load


class Integration(unittest.TestCase):
    def test_cli(self):
        with TemporaryDirectory() as tmp:
            p = Path(tmp)/'synthetic.json'
            out = Path(tmp)/'results'
            p.write_text(json.dumps([dict(BASE,seed=i,family="<x>",learning_arm=a,mean_xte_m=x)
                                     for i in range(8) for a,x in [('Fixed',2),('Active',1)]]))
            cmd = [sys.executable,'-m','hydronom_intelligence','report','--input',str(p),
                   '--output',str(out),'--label','synthetic']
            subprocess.run(cmd,check=True,capture_output=True)
            page = (out/'report.html').read_text(encoding='utf8')
            self.assertIn('SYNTHETIC',page)
            self.assertNotIn('<x>',page)
            data = (out/'analysis.json').read_bytes()
            self.assertEqual(json.loads(data)['summary']['pairs'],8)
            subprocess.run(cmd,check=True,capture_output=True)
            self.assertEqual(data,(out/'analysis.json').read_bytes())

    def test_sil(self):
        with TemporaryDirectory() as tmp:
            p = Path(tmp)/'synthetic.ndjson'
            records = [dict(tick=0,simTimeSec=.05,energyStepWh=.01),
                       dict(BASE,recordType='mission_summary',missionCompleted=False,
                            terminalStatus='MissionTimeout',energyConsumedWh=.01)]
            p.write_text('\n'.join(map(json.dumps,records)))
            rows,errors,_ = load(p)
            self.assertFalse(errors)
            self.assertEqual(rows[0]['energy_wh'],.01)

    def test_archive(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            files = {}
            for name in ['telemetry.ndjson','events.ndjson','decisions.ndjson','telemetry.index.bin']:
                raw = b'{"sequence":1,"simulationElapsedSeconds":0}' if name=='telemetry.ndjson' else b''
                (root/name).write_bytes(raw)
                files[name] = dict(sizeBytes=len(raw),sha256Hex=sha256(raw).hexdigest())
            (root/'manifest.json').write_text(json.dumps(dict(schemaId='hydronom.run_archive.v1',
                randomSeed=5,frameCount=1,tags=BASE,files=files)))
            self.assertFalse(load(root)[1])
            (root/'events.ndjson').write_bytes(b'x')
            self.assertTrue(load(root)[1])
