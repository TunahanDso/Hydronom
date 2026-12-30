import io
import unittest
from hydronom_intelligence.gnss_probe import probe


def sample(t, loc="4807.038", quality="1"):
    body = f"GPGGA,{t},{loc},N,01131.000,E,{quality},08,0.9,545.4,M,46.9,M,,".encode()
    check = 0
    for c in body:
        check ^= c
    return b"$" + body + b"*%02X\r\n" % check


def run(*lines):
    return probe(io.BytesIO(b"".join(lines)), 100, 1.5)


class ProbeTest(unittest.TestCase):
    def test_reference(self):
        self.assertTrue(sample("123519").endswith(b"*47\r\n"))
        result = run(sample("123519"), sample("123519.2"))
        self.assertTrue(result["continuity_ok"])
        self.assertEqual(5, result["mean_hz"])
        self.assertNotIn("4807", str(result))

    def test_midnight(self):
        self.assertTrue(run(sample("235959.8"), sample("000000.0"))["continuity_ok"])

    def test_bad_input(self):
        for line, key in [(sample("123519"), "duplicate"), (sample("123517"), "regression"),
                          (sample("123523"), "gap"), (sample("250000"), "utc"),
                          (sample("123520", "4860.000"), "coordinate"),
                          (sample("123520", quality="0"), "no_measured_fix"),
                          (sample("123520", quality="8"), "no_measured_fix"),
                          (sample("123520").replace(b"N,", b"S,"), "checksum"),
                          (b"A"*400, "oversize"), (b"bad", "framing")]:
            with self.subTest(key=key):
                result = run(sample("123519"), line)
                self.assertFalse(result["continuity_ok"])
                self.assertEqual(1, result["counts"][key])

    def test_empty(self):
        self.assertFalse(run()["continuity_ok"])
