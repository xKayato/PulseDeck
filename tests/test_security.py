"""Tests de la couche sécurité (python -m unittest discover tests)."""

import unittest

from pulsedeck.server.security import PinGuard, is_local_host_header, is_private_ip, token_matches


class PrivateIpTests(unittest.TestCase):
    def test_allowed(self):
        for ip in ("127.0.0.1", "10.1.2.3", "172.16.0.5", "172.31.255.1", "192.168.1.20", "::1",
                   "::ffff:192.168.1.20"):
            self.assertTrue(is_private_ip(ip), ip)

    def test_refused(self):
        for ip in ("8.8.8.8", "172.32.0.1", "100.64.0.1", "169.254.1.1", "2001:db8::1", "", None, "abc"):
            self.assertFalse(is_private_ip(ip), ip)


class HostHeaderTests(unittest.TestCase):
    def test_allowed(self):
        for host in ("192.168.1.20:8787", "127.0.0.1", "localhost:8787", "[::1]:8787", "MON-PC:8787",
                     "mon-pc.local", "box.home.arpa"):
            self.assertTrue(is_local_host_header(host), host)

    def test_refused(self):
        for host in ("evil.example.com", "attacker.io:8787", "", None):
            self.assertFalse(is_local_host_header(host), host)


class TokenTests(unittest.TestCase):
    def test_matching(self):
        self.assertTrue(token_matches("abc", "abc"))
        self.assertFalse(token_matches("abd", "abc"))
        self.assertFalse(token_matches("", ""))


class PinGuardTests(unittest.TestCase):
    def test_lockout_per_ip(self):
        g = PinGuard(max_attempts=3, window_s=60)
        for _ in range(3):
            self.assertEqual(g.retry_after("1.1.1.1"), 0)
            g.record_failure("1.1.1.1")
        self.assertGreater(g.retry_after("1.1.1.1"), 0)
        self.assertEqual(g.retry_after("2.2.2.2"), 0)

    def test_global_lockout(self):
        g = PinGuard(max_attempts=2, window_s=60)
        for i in range(2 * PinGuard.GLOBAL_LIMIT_FACTOR):
            g.record_failure(f"10.0.0.{i}")
        self.assertGreater(g.retry_after("10.0.0.250"), 0)


if __name__ == "__main__":
    unittest.main()
