#!/usr/bin/env python3
"""Mutation testing of the production projects with Stryker.NET, against the thresholds in mutation-required.json.

Code coverage shows which lines the tests run; this shows whether the tests would FAIL if those lines were wrong.
For each set in the manifest (a project under src/ and its test project), the pinned Stryker.NET (the dotnet-stryker
entry in .config/dotnet-tools.json, which must match the manifest's version) mutates the project with a config this
script writes from the manifest, so every run, local or CI, uses the same settings. From the JSON report it requires:

  - an overall mutation score >= `overall` over the mutated scope (everything except the set's `exclude` globs);
  - for each pinned file: score >= `min` and at least `minMutants` scored mutants (a pinned file cannot be emptied
    or moved away to dodge its threshold).

score = (Killed + Timeout) / (Killed + Timeout + Survived + NoCoverage)   (Stryker's definition; CompileError and
Ignored do not count).

Before running, the production and test sources are scanned for ways to switch mutation off: Stryker
`// Stryker disable|restore` comments, `[ExcludeFromCodeCoverage]`, and `#if` on DEBUG/STRYKER/MUTATION (Stryker
builds Debug). Any hit fails the set.

With --merge-base, a set is SKIPPED when the branch (merge-base..HEAD plus the worktree) touches neither its project,
its test projects, a shared path from the manifest nor a root build file: main was scored when that code merged.
An unknown diff runs every set.

usage:
  verify-mutation.py                          every set, full run (main, nightly, local)
  verify-mutation.py --set Core               one set
  verify-mutation.py --merge-base main       only the sets the branch touches since it left main
  verify-mutation.py --list --merge-base main     print the names of the sets that would run, as a JSON array
"""
from __future__ import annotations

import argparse
import collections
import fnmatch
import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

OFF_SWITCHES = [
    (re.compile(r"(?i)stryker\s*:?\s*(disable|restore)"), "a Stryker disable/restore comment"),
    (re.compile(r"ExcludeFromCodeCoverage"), "[ExcludeFromCodeCoverage]"),
    (re.compile(r"(?im)^\s*#\s*(if|elif)\b.*\b(DEBUG|STRYKER|MUTATION|MUTANT)\b"), "an #if on DEBUG/STRYKER/MUTATION"),
]
SCORED = ("Killed", "Timeout", "Survived", "NoCoverage")
ROOT_BUILD_FILES = ("Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "global.json",
                    "nuget.config", "NuGet.Config", ".config/dotnet-tools.json")
# Each parallel test host needs about 0.5 GB; more hosts than memory allows only swaps or crashes.
MB_PER_TEST_HOST = 600


def say(msg: str) -> None:
    print(f"mutation: {msg}", file=sys.stderr, flush=True)


def git(repo: Path, *args: str) -> subprocess.CompletedProcess:
    return subprocess.run(["git", "-C", str(repo), *args], capture_output=True, text=True)


def scan_off_switches(dirs: list[Path], repo: Path, excludes: list[str]) -> list[str]:
    hits = []
    for d in dirs:
        for f in sorted(d.rglob("*.cs")):
            rel_parts = f.relative_to(d).parts
            if any(p in ("bin", "obj") for p in rel_parts):
                continue
            if any(fnmatch.fnmatch("/" + "/".join(rel_parts), g) for g in excludes):
                continue
            text = f.read_text(errors="replace")
            for rx, what in OFF_SWITCHES:
                for m in rx.finditer(text):
                    line = text.count("\n", 0, m.start()) + 1
                    hits.append(f"{f.relative_to(repo)}:{line}: {what}")
    return hits


def touched_paths(repo: Path, base: str) -> list[str] | None:
    """Paths changed on the branch since it left `base` (a commit or a branch such as main), worktree included."""
    merge_base = git(repo, "merge-base", base, "HEAD")
    if merge_base.returncode:
        return None
    committed = git(repo, "diff", "--name-only", merge_base.stdout.strip(), "HEAD")
    status = git(repo, "status", "--porcelain=v1", "--untracked-files=all")
    if committed.returncode or status.returncode:
        return None
    paths = set(committed.stdout.split("\n"))
    for line in status.stdout.splitlines():
        paths.add(line[3:].split(" -> ")[-1])
    return sorted(p for p in paths if p)


def set_dirs(s: dict) -> list[str]:
    return [str(Path(s["project"]).parent)] + [str(Path(t).parent) for t in s["testProjects"]]


def set_is_touched(paths: list[str], s: dict, shared: list[str]) -> bool:
    prefixes = [d + "/" for d in set_dirs(s)] + [p.rstrip("/") + "/" for p in shared]
    return any(p in ROOT_BUILD_FILES or any(p.startswith(x) for x in prefixes) for p in paths)


def stryker_cfg(s: dict, repo: Path, concurrency: int) -> dict:
    cfg = {
        "project": Path(s["project"]).name,
        "test-projects": [str(repo / t) for t in s["testProjects"]],
        "test-runner": "mtp",
        "mutate": ["**/*.cs"] + [f"!{g}" for g in s.get("exclude", [])],
        "reporters": ["json", "html", "cleartext"],
        "coverage-analysis": "perTest",
        "concurrency": concurrency,
        "ignore-methods": s.get("ignoreMethods", []),
        "thresholds": {"high": 80, "low": 60, "break": 0},
    }
    if s.get("testCaseFilter"):
        cfg["test-case-filter"] = s["testCaseFilter"]
    return cfg


def rel_in(proj_rel: str, path: str) -> str | None:
    """Path of a report file relative to the project, independent of the machine that made the report."""
    p = path.replace("\\", "/")
    i = p.rfind("/" + proj_rel + "/")
    return p[i + len(proj_rel) + 2:] if i >= 0 else None


def per_file_counts(files: dict, proj_rel: str, excludes: list[str]) -> dict[str, collections.Counter]:
    out: dict[str, collections.Counter] = {}
    for path, fd in files.items():
        rel = rel_in(proj_rel, path)
        if rel is None or any(fnmatch.fnmatch("/" + rel, g) for g in excludes):
            continue
        out[rel] = collections.Counter(m.get("status", "") for m in fd.get("mutants", []))
    return out


def score(c: collections.Counter) -> tuple[float, int]:
    den = sum(c[k] for k in SCORED)
    return (100.0 * (c["Killed"] + c["Timeout"]) / den if den else 100.0), den


def default_concurrency() -> int:
    n = os.cpu_count() or 2
    try:
        avail_kb = next(int(l.split()[1]) for l in open("/proc/meminfo") if l.startswith("MemAvailable:"))
        n = min(n, max(1, avail_kb // (MB_PER_TEST_HOST * 1024)))
    except (OSError, StopIteration, ValueError):
        pass
    return max(1, n)


def pinned_tool_version(repo: Path) -> str | None:
    try:
        tools = json.loads((repo / ".config" / "dotnet-tools.json").read_text())["tools"]
        return tools["dotnet-stryker"]["version"]
    except (OSError, KeyError, ValueError):
        return None


def run_stryker(repo: Path, cfg_path: Path, out: Path, cwd: Path) -> dict | None:
    if out.exists():
        shutil.rmtree(out)
    env = {k: v for k, v in os.environ.items() if k != "LMG_TEST_PROVIDER"}  # the in-memory SQLite suite
    log_path = out.parent / (out.name + ".log")
    with open(log_path, "w") as log:
        run = subprocess.run(["dotnet", "tool", "run", "dotnet-stryker", "--", "-f", str(cfg_path), "-O", str(out),
                              "--skip-version-check"], cwd=cwd, env=env, stdout=log, stderr=subprocess.STDOUT)
    report = out / "reports" / "mutation-report.json"
    if run.returncode != 0 or not report.is_file():
        print("\n".join(log_path.read_text(errors="replace").splitlines()[-25:]), file=sys.stderr)
        say(f"Stryker failed (exit {run.returncode}) or wrote no report; full log: {log_path}")
        return None
    try:
        return json.loads(report.read_text())
    except ValueError as e:
        say(f"unreadable mutation report: {e}")
        return None


def judge(s: dict, per_file: dict[str, collections.Counter], weakest: int) -> tuple[list[str], list[str]]:
    total = sum(per_file.values(), collections.Counter())
    overall, n = score(total)
    want = float(s["overall"])
    lines = [f"overall {overall:5.1f}% of {n} scored mutants (min {want:g}%); killed {total['Killed']}, "
             f"timeout {total['Timeout']}, survived {total['Survived']}, no coverage {total['NoCoverage']}, "
             f"compile error {total['CompileError']}, ignored {total['Ignored']}"]
    failed = []
    if overall < want:
        failed.append(f"overall mutation score {overall:.1f}% < {want:g}%")
    for rel, rule in s.get("files", {}).items():
        c = per_file.get(rel)
        if c is None:
            failed.append(f"{rel}: no mutants reported (the manifest pins this file; it must exist and be tested)")
            continue
        sc, den = score(c)
        lines.append(f"pinned {rel}: {sc:5.1f}% of {den} (min {rule['min']}%, >= {rule['minMutants']} mutants); "
                     f"survived {c['Survived']}, no coverage {c['NoCoverage']}")
        if den < int(rule["minMutants"]):
            failed.append(f"{rel}: only {den} scored mutants, want >= {rule['minMutants']}")
        if sc < float(rule["min"]):
            failed.append(f"{rel}: mutation score {sc:.1f}% < {rule['min']}%")
    if weakest:
        # Most surviving mutants first: where a stronger test buys the most.
        ranked = sorted(((c["Survived"] + c["NoCoverage"], rel, c) for rel, c in per_file.items()), reverse=True)
        lines.append("weakest files (survived + no coverage):")
        for missed, rel, c in ranked[:weakest]:
            if missed:
                sc, den = score(c)
                lines.append(f"  {missed:4d} missed  {sc:5.1f}% of {den:4d}  {rel}")
    return lines, failed


def summary_md(name: str, s: dict, lines: list[str], failed: list[str]) -> str:
    out = [f"### Mutation testing: {name} ({s['project']})", "", "```", *lines, "```", ""]
    out += [f"- :x: {f}" for f in failed] or ["- :white_check_mark: thresholds met"]
    return "\n".join(out) + "\n\n"


def main() -> int:
    here = Path(__file__).resolve().parent
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--manifest", default=str(here / "mutation-required.json"))
    ap.add_argument("--repo", default=str(here.parent.parent))
    ap.add_argument("--work", help="output directory (default: <repo>/TestResults/Mutation)")
    ap.add_argument("--set", action="append", dest="sets", help="run only this set (repeatable)")
    ap.add_argument("--merge-base", help="skip sets the branch does not touch since it left this commit or branch")
    ap.add_argument("--concurrency", type=int, help="parallel test hosts (default: CPU count, capped by memory)")
    ap.add_argument("--weakest", type=int, default=10, help="list this many files with the most missed mutants")
    ap.add_argument("--list", action="store_true", help="print the names of the sets that would run, as JSON")
    ap.add_argument("--report", help="judge this mutation-report.json of the one --set instead of running Stryker")
    a = ap.parse_args()

    repo = Path(a.repo).resolve()
    try:
        manifest = json.loads(Path(a.manifest).read_text())
        sets = manifest["sets"]
        version = manifest["stryker"]["version"]
        shared = manifest.get("sharedPaths", [])
        assert isinstance(sets, dict) and sets
    except Exception as e:  # fail closed
        say(f"manifest unreadable: {e}")
        return 1
    for name, s in sets.items():
        paths = [(s.get("project", ""), "src")] + [(t, "tests") for t in s.get("testProjects", [])]
        if len(paths) < 2:
            say(f"set {name}: no testProjects")
            return 1
        for p, root in paths:
            if not re.fullmatch(rf"{root}/[A-Za-z0-9_.\-/]+\.csproj", p) or ".." in p:
                say(f"set {name}: '{p}' must be {root}/**.csproj")
                return 1
    if a.report and len(a.sets or []) != 1:
        say("--report needs exactly one --set")
        return 1
    unknown = [n for n in a.sets or [] if n not in sets]
    if unknown:
        say(f"unknown set(s) {', '.join(unknown)}; the manifest has {', '.join(sets)}")
        return 1

    touched = touched_paths(repo, a.merge_base) if a.merge_base else None
    if a.merge_base and touched is None:
        say(f"cannot diff against {a.merge_base}; running every set")
    selected, skipped = [], []
    for name in a.sets or list(sets):
        if touched is not None and not set_is_touched(touched, sets[name], shared + ["build/mutation"]):
            skipped.append(name)
        else:
            selected.append(name)
    if a.list:
        print(json.dumps(selected))
        return 0
    if a.report:
        name = a.sets[0]
        files = json.loads(Path(a.report).read_text())["files"]
        per_file = per_file_counts(files, str(Path(sets[name]["project"]).parent), sets[name].get("exclude", []))
        lines, failed = judge(sets[name], per_file, a.weakest)
        print(f"mutation [{name}]:\n  " + "\n  ".join(lines + [f"FAILED: {f}" for f in failed]))
        return 1 if failed else 0
    for name in skipped:
        print(f"mutation [{name}]: skipped; neither it, its tests, a shared path nor a root build file changed "
              f"since {a.merge_base[:12]}, and main was scored when this code merged", flush=True)

    tool_version = pinned_tool_version(repo)
    if tool_version != version:
        say(f"the manifest pins Stryker.NET {version}, .config/dotnet-tools.json has {tool_version}; make them match")
        return 1
    if selected and subprocess.run(["dotnet", "tool", "restore"], cwd=repo, capture_output=True).returncode:
        say("dotnet tool restore failed")
        return 1

    work = Path(a.work).resolve() if a.work else repo / "TestResults" / "Mutation"
    concurrency = a.concurrency or int(manifest["stryker"].get("concurrency") or 0) or default_concurrency()
    step_summary = os.environ.get("GITHUB_STEP_SUMMARY")
    errors = 0
    for name in selected:
        s = sets[name]
        proj_path = repo / s["project"]
        test_paths = [repo / t for t in s["testProjects"]]
        missing = [str(p.relative_to(repo)) for p in [proj_path, *test_paths] if not p.is_file()]
        if missing:
            say(f"[{name}] missing: {', '.join(missing)}")
            errors += 1
            continue
        excludes = list(s.get("exclude", []))
        hits = scan_off_switches([proj_path.parent, *(t.parent for t in test_paths)], repo, excludes)
        if hits:
            say(f"[{name}] mutation testing must not be switched off in the code under test or its tests:\n  " +
                "\n  ".join(hits[:20]))
            errors += 1
            continue

        out = work / name
        out.mkdir(parents=True, exist_ok=True)
        cfg_path = out / "stryker-config.json"
        cfg_path.write_text(json.dumps({"stryker-config": stryker_cfg(s, repo, concurrency)}, indent=2))
        print(f"mutation [{name}]: Stryker.NET {version} on {s['project']} with {', '.join(s['testProjects'])}, "
              f"{concurrency} test hosts; report in {out / 'full' / 'reports'}", flush=True)
        # Stryker runs from the project under test, which it needs when a set has more than one test project.
        report = run_stryker(repo, cfg_path, out / "full", proj_path.parent)
        if report is None:
            errors += 1
            continue
        per_file = per_file_counts(report["files"], str(Path(s["project"]).parent), excludes)
        lines, failed = judge(s, per_file, a.weakest)
        print(f"mutation [{name}]:\n  " + "\n  ".join(lines), flush=True)
        if step_summary:
            with open(step_summary, "a") as f:
                f.write(summary_md(name, s, lines, failed))
        if failed:
            say(f"[{name}] the tests do not detect enough injected faults:\n  - " + "\n  - ".join(failed) +
                "\n  Open the HTML report, pick surviving mutants and add or sharpen tests so that they fail when the "
                "behaviour breaks. Raise a threshold when the score rises; never lower one to pass a run.")
            errors += 1
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
