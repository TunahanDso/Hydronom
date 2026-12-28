import importlib.util
import unittest
if importlib.util.find_spec('numpy') is None:
    raise unittest.SkipTest('Install the learning extra for Package 04')

import json
import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory


class LearningCLI(unittest.TestCase):
    def test_commands(self):
        with TemporaryDirectory() as tmp:
            root=Path(tmp)
            a,b=root/'a.json',root/'b.json'
            def cli(*args):
                return subprocess.run([sys.executable,'-m','hydronom_intelligence',*args],
                                      capture_output=True,check=True,text=True).stdout
            cli('dataset','reference','--output',a)
            cli('dataset','reference','--seed','1','--split','test','--output',b)
            for command in ('dataset inspect','dataset validate','identify fit','identify compare',
                            'identify evaluate','identify observability','learning replay','learning export'):
                result=cli(*command.split(),'--input',a,'--test',b,'--db',root/'r.db','--session','fixture')
                self.assertTrue(json.loads(result))
            self.assertEqual(len(json.loads(cli('learning','benchmark','--seeds','1'))['runs']),208)
