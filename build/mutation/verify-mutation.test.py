#!/usr/bin/env python3
"""Tests for build/mutation/verify-mutation.py: scoring, thresholds, the touched-set rule, the off-switch scan and the
manifest itself. Run from anywhere: python3 build/mutation/verify-mutation.test.py"""
from __future__ import annotations

import collections
import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("verify_mutation", HERE / "verify-mutation.py")
vm = importlib.util.module_from_spec(spec)
spec.loader.exec_module(vm)

SET = {
    "project": "src/LittleMonkeyGene.Core/LittleMonkeyGene.Core.csproj",
    "testProjects": ["tests/LittleMonkeyGene.Core.Tests/LittleMonkeyGene.Core.Tests.csproj"],
    "exclude": ["**/Generated/**"],
    "overall": 60,
    "files": {"Model/A.cs": {"min": 50, "minMutants": 2}},
}


def counts(**kw: int) -> collections.Counter:
    return collections.Counter(kw)


class Score(unittest.TestCase):
    def test_killed_and_timeout_over_the_scored_statuses(self):
        self.assertEqual(vm.score(counts(Killed=6, Timeout=2, Survived=1, NoCoverage=1, CompileError=9, Ignored=9)),
                         (80.0, 10))

    def test_a_file_without_scored_mutants_scores_full(self):
        self.assertEqual(vm.score(counts(CompileError=3)), (100.0, 0))


class Judge(unittest.TestCase):
    def test_passes_at_the_thresholds(self):
        _, failed = vm.judge(SET, {"Model/A.cs": counts(Killed=3, Survived=2)}, 0)
        self.assertEqual(failed, [])

    def test_overall_below_its_minimum_fails(self):
        _, failed = vm.judge(SET, {"Model/A.cs": counts(Killed=1, Survived=1), "B.cs": counts(Survived=2)}, 0)
        self.assertTrue(any(f.startswith("overall mutation score 25.0%") for f in failed), failed)

    def test_a_pinned_file_below_its_minimum_fails(self):
        _, failed = vm.judge(SET, {"Model/A.cs": counts(Killed=1, Survived=2), "B.cs": counts(Killed=20)}, 0)
        self.assertTrue(any("Model/A.cs: mutation score 33.3%" in f for f in failed), failed)

    def test_a_pinned_file_with_too_few_mutants_fails(self):
        _, failed = vm.judge(SET, {"Model/A.cs": counts(Killed=1)}, 0)
        self.assertTrue(any("only 1 scored mutants" in f for f in failed), failed)

    def test_a_missing_pinned_file_fails(self):
        _, failed = vm.judge(SET, {"B.cs": counts(Killed=5)}, 0)
        self.assertTrue(any("Model/A.cs: no mutants reported" in f for f in failed), failed)

    def test_weakest_lists_files_with_the_most_missed_mutants_first(self):
        lines, _ = vm.judge(SET, {"Model/A.cs": counts(Killed=3, Survived=1), "B.cs": counts(Survived=2, NoCoverage=1),
                                  "C.cs": counts(Killed=4)}, 5)
        listed = [l for l in lines if l.startswith("  ")]
        self.assertEqual(len(listed), 2)
        self.assertTrue(listed[0].endswith("B.cs") and listed[1].endswith("Model/A.cs"), listed)


class ReportFiles(unittest.TestCase):
    def test_paths_are_relative_to_the_project_on_any_machine(self):
        proj = "src/LittleMonkeyGene.Core"
        self.assertEqual(vm.rel_in(proj, "/home/runner/work/x/src/LittleMonkeyGene.Core/Model/A.cs"), "Model/A.cs")
        self.assertEqual(vm.rel_in(proj, r"C:\a\src\LittleMonkeyGene.Core\Model\A.cs"), "Model/A.cs")
        self.assertIsNone(vm.rel_in(proj, "/x/src/LittleMonkeyGene.OData/A.cs"))

    def test_excluded_files_are_left_out(self):
        files = {
            "/r/src/LittleMonkeyGene.Core/Model/A.cs": {"mutants": [{"status": "Killed"}, {"status": "Survived"}]},
            "/r/src/LittleMonkeyGene.Core/Generated/G.cs": {"mutants": [{"status": "Survived"}]},
        }
        self.assertEqual(vm.per_file_counts(files, "src/LittleMonkeyGene.Core", SET["exclude"]),
                         {"Model/A.cs": counts(Killed=1, Survived=1)})


class Touched(unittest.TestCase):
    shared = ["samples", "build/mutation"]

    def test_the_project_its_tests_a_shared_path_or_a_root_build_file_touch_the_set(self):
        for path in ("src/LittleMonkeyGene.Core/Model/A.cs", "tests/LittleMonkeyGene.Core.Tests/ATests.cs",
                     "samples/Shop/Program.cs", "build/mutation/mutation-required.json", "Directory.Packages.props",
                     ".config/dotnet-tools.json"):
            self.assertTrue(vm.set_is_touched([path], SET, self.shared), path)

    def test_other_paths_do_not(self):
        for path in ("src/LittleMonkeyGene.CoreExtras/A.cs", "src/LittleMonkeyGene.OData/A.cs", "docs/x.md",
                     "build/check-package.sh", "README.md"):
            self.assertFalse(vm.set_is_touched([path], SET, self.shared), path)


class OffSwitches(unittest.TestCase):
    def test_each_switch_is_found_outside_bin_obj_and_excluded_folders(self):
        with tempfile.TemporaryDirectory() as tmp:
            repo = Path(tmp)
            proj = repo / "src" / "P"
            (proj / "obj").mkdir(parents=True)
            (proj / "Generated").mkdir()
            (proj / "A.cs").write_text("class A {\n// Stryker disable all\n}\n")
            (proj / "B.cs").write_text("[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]\nclass B { }\n")
            (proj / "C.cs").write_text("class C {\n#if DEBUG\n#endif\n}\n")
            (proj / "D.cs").write_text("class D { }\n")
            (proj / "obj" / "E.cs").write_text("// stryker disable all\n")
            (proj / "Generated" / "F.cs").write_text("// stryker disable all\n")
            hits = vm.scan_off_switches([proj], repo, ["**/Generated/**"])
        self.assertEqual(hits, ["src/P/A.cs:2: a Stryker disable/restore comment",
                                "src/P/B.cs:1: [ExcludeFromCodeCoverage]",
                                "src/P/C.cs:2: an #if on DEBUG/STRYKER/MUTATION"])


class Manifest(unittest.TestCase):
    def test_the_manifest_names_existing_projects_and_matches_the_pinned_tool(self):
        repo = HERE.parent.parent
        manifest = json.loads((HERE / "mutation-required.json").read_text())
        self.assertEqual(manifest["stryker"]["version"], vm.pinned_tool_version(repo))
        for name, s in manifest["sets"].items():
            for p in [s["project"], *s["testProjects"]]:
                self.assertTrue((repo / p).is_file(), f"{name}: {p}")
            self.assertGreaterEqual(float(s["overall"]), 0)
            for rel, rule in s.get("files", {}).items():
                self.assertTrue((repo / Path(s["project"]).parent / rel).is_file(), f"{name}: pinned {rel}")
                self.assertGreater(int(rule["minMutants"]), 0, f"{name}: {rel}")


if __name__ == "__main__":
    unittest.main(verbosity=1)
