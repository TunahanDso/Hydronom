import unittest
from hydronom_intelligence.trace import trace, design


class Trace(unittest.TestCase):
    def test_correlation(self):
        s = dict(tick=1,correlationId="a",selectedDecision="left",hydroLinkCommand=0)
        a,b = dict(samples=[s]),dict(samples=[dict(s,selectedDecision="right")])
        self.assertTrue(trace(a,b)['transitions']['selectedDecision->hydroLinkCommand'])
        b['samples'][0]['correlationId'] = 'b'
        self.assertFalse(trace(a,b)['overlap'])

    def test_dimensions(self):
        r = next(design(dict(dimensions=['mass']),[dict(split='unseen',factors={'current':1})]))
        self.assertEqual(r['unsupported'],['current'])
