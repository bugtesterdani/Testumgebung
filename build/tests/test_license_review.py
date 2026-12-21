"""Regression checks for version-specific SPDX and original license evidence."""
import copy
import importlib.util
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("enrich", ROOT / "build/enrich-license-inventory.py")
enrich = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(enrich)


class OpcLicenseReviewTests(unittest.TestCase):
    def setUp(self):
        self.row = {
            "name": "OPCFoundation.NetStandard.Opc.Ua.Client",
            "version": "2.0.4",
            "metadata": {
                "license": "MIT",
                "license_type": "expression",
                "repository": {"commit": "3c986806ea3c3ca08b0aed95b4d8e4f80a157915"},
                "license_files": [{
                    "path": "licenses/third-party/nuget/OPCFoundation.NetStandard.Opc.Ua.Client/1.5.374.126/SPDX-MIT.txt",
                    "sha256": "b05785f9f18e6716bab63424b11454513b9943a222595b70411009202fc592b5",
                }],
            },
        }

    def test_review_preserves_upstream_license_and_spdx_evidence(self):
        for _ in range(2):
            self.assertEqual("MIT", enrich.normalize_license(self.row))
        originals = [record for record in self.row["metadata"]["license_files"]
                     if record["path"] == "licenses/third-party/opc-ua/2.0.4/LICENSE"]
        self.assertEqual(1, len(originals))
        self.assertEqual("4f407bc00f7b28152c701cc6f4c9e0f9fcc1133cc662c43d6e801857a4bd8f3e",
                         originals[0]["sha256"])

    def test_changed_declaration_or_source_is_rejected(self):
        for field, new_value in [
            ("license", "Apache-2.0"),
            ("license_type", "file"),
            ("repository", {"commit": "different"}),
        ]:
            with self.subTest(field=field):
                row = copy.deepcopy(self.row)
                row["metadata"][field] = new_value
                with self.assertRaises(ValueError):
                    enrich.normalize_license(row)

    def test_missing_or_changed_spdx_text_is_rejected(self):
        for files in [[], [{**self.row["metadata"]["license_files"][0], "sha256": "wrong"}]]:
            with self.subTest(files=files):
                row = copy.deepcopy(self.row)
                row["metadata"]["license_files"] = files
                with self.assertRaises(ValueError):
                    enrich.normalize_license(row)


class WebView2LoaderReviewTests(unittest.TestCase):
    def setUp(self):
        self.key = "Microsoft.Web.WebView2/1.0.4402.50"
        self.row = {"path": "WebView2Loader.dll", "sha256": "aab9cedc175f7c4173a864e4d8b5708ccde7a2bd5fd07ea7365e85944e6aaff3",
                    "component": "", "license": ""}
        self.data = {"binaries": [self.row], "release_manifests": {},
                     "packages": {self.key: {"license_effective": "BSD-3-Clause"}},
                     "release_version": "1.0"}

    def test_msbuild_copied_loader_is_attributed_without_deps_asset(self):
        enrich.map_manifests(self.data)
        self.assertEqual(self.key, self.row["component"])
        self.assertEqual("BSD-3-Clause", self.row["license"])
        self.assertEqual("1.0.4402.50", self.row["component_version"])
        self.assertIn("build/native/x64", self.row["attribution_evidence"])

    def test_other_architecture_or_changed_loader_is_rejected(self):
        for digest in ["7782c66ae298078f23ac495e3a764b893c2188ee2d228504d1162c46349a2516", "wrong"]:
            with self.subTest(digest=digest):
                self.row["sha256"] = digest
                with self.assertRaises(ValueError):
                    enrich.map_manifests(self.data)

    def test_unreviewed_package_is_rejected(self):
        self.data["packages"].clear()
        with self.assertRaises(ValueError):
            enrich.map_manifests(self.data)


if __name__ == "__main__":
    unittest.main()
