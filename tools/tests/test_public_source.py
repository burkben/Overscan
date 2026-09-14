"""Exercise the public export tripwire with synthetic private data only."""
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location("check_public_source", Path(__file__).parents[1] / "check_public_source.py")
checker = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checker)


class PublicSourceTests(unittest.TestCase):
    def test_generated_and_signing_inputs_are_rejected(self):
        for name in ("dist/old.tpk", "tv/ui/bin/app.dll", "tv/spike/Spike.cs", "author.p12", ".env.local"):
            with self.subTest(name=name):
                self.assertIn("private or generated file", checker.issues(Path(name), b""))

    def test_tokens_and_keys_never_appear_in_diagnostics(self):
        values = (b"ghp_" + b"x" * 36, b"-----BEGIN " + b"PRIVATE KEY-----")
        for value in values:
            found = checker.issues(Path("example.cs"), value)
            self.assertTrue(found)
            self.assertNotIn(value.decode(), " ".join(found))

    def test_local_paths_and_private_repo_links_are_rejected(self):
        values = (b"/Users/" + b"example/project/file.cs", b"C:\\Users\\" + b"example\\project",
                  b"https://github.com/burkben/" + b"TizenHueSync/issues/1")
        for value in values:
            self.assertTrue(checker.issues(Path("README.md"), value))

    def test_public_notices_and_synthetic_reference_values_are_allowed(self):
        for name in ("LICENSE", "tv/core.tests/fixtures/bridge.der", "docs/images/menu.png"):
            self.assertEqual([], checker.issues(Path(name), b"MIT; 192.0.2.25; synthetic-test-user"))


if __name__ == "__main__":
    unittest.main()
