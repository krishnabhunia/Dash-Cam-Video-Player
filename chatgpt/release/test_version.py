import unittest
from version import choose

class VersionTests(unittest.TestCase):
    def test_initial_stable(self):
        self.assertEqual(choose([], "feat!: first release"), "1.0.0")

    def test_beta_ordering_uses_stable_base(self):
        self.assertEqual(choose(["v7.0.0", "qubo-v1.2.3", "qubo-v2.0.0-beta.3"], "feat(media): new", 14), "1.3.0-beta.14")

    def test_breaking_and_patch_bumps(self):
        tags = ["qubo-v1.9.0", "qubo-v2.0.1"]
        self.assertEqual(choose(tags, "fix: clock"), "2.0.2")
        self.assertEqual(choose(tags, "BREAKING CHANGE: indexes"), "3.0.0")

    def test_rerun_at_stable_tag(self):
        self.assertEqual(choose(["qubo-v1.0.0"], "", exact_tag="qubo-v1.0.0"), "1.0.0")
