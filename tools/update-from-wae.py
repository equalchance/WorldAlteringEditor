#!/usr/bin/env python3
"""
update-from-wae.py - Fetch the newest official WAE release tag, merge it in a detached worktree,
build the TI fork, count lines changed in WAE's own files, verify TI folders, check trigger
sentences across TI's config and maps, compare every map in TI_Dev round-tripped against the
official editor, and prove the official editor keeps [TIEditorTriggers].

Never pushes, never modifies TI_Dev, and never leaves changes on branch `ti`.
"""
import argparse
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

TI_OWN_PREFIXES = (
    "src/MapEditorLibrary/TI/",
    "src/TSMapEditor/TI/",
    "src/MapEditorMCP/TI/",
    "src/MapEditorMCP.Tests/TIMcpToolsTests.cs",
    "src/MapEditorTI.Tests/",
    "src/MapEditorTI.Check/",
    "src/TSMapEditor/Config/Default/TriggerSentences.ini",
    "src/TSMapEditor/Config/Default/LuaFunctions.ini",
    "src/TSMapEditor/Config/Default/LuaTemplates/",
    "src/TSMapEditor/Content/LiberationMono-Regular.ttf",
    "src/TSMapEditor/Content/LiberationMono-LICENSE.txt",
    "tools/",
)

REQUIRED_TI_PATHS = (
    "src/TSMapEditor/TI/TIDifficultyWindow.cs",
    "src/TSMapEditor/TI/TIMissionTools.cs",
    "src/TSMapEditor/Content/mainmenubg0.png",
    "src/TSMapEditor/Content/mainmenubg1.png",
    "src/MapEditorLibrary/TI/TIMapProblems.cs",
    "src/TSMapEditor/TI/TIMapProblemsWindow.cs",
    "src/TSMapEditor/Config/Default/LuaTemplates/00_trigger_first.lua",
    "src/MapEditorLibrary/TI/TIIdentity.cs",
    "src/MapEditorLibrary/TI/TIConditionGroups.cs",
    "src/MapEditorLibrary/TI/TriggerSentenceConfig.cs",
    "src/MapEditorLibrary/TI/TriggerSentenceFormatter.cs",
    "src/MapEditorLibrary/TI/TITriggerMetadataStore.cs",
    "src/MapEditorLibrary/TI/TITriggerSearch.cs",
    "src/MapEditorLibrary/TI/TILuaScriptStorage.cs",
    "src/MapEditorLibrary/TI/TILuaFunctionCatalog.cs",
    "src/MapEditorLibrary/TI/TILuaTemplateCatalog.cs",
    "src/MapEditorLibrary/TI/TILuaCheckNative.cs",
    "src/MapEditorLibrary/TI/TILuaAnalyzer.cs",
    "src/MapEditorLibrary/TI/TILuaSyntaxHighlighter.cs",
    "src/MapEditorMCP/TI/ITILuaEditorBridge.cs",
    "src/MapEditorMCP/TI/TIMcpDtos.cs",
    "src/MapEditorMCP/TI/TIMcpFacade.cs",
    "src/MapEditorMCP/TI/TIMcpTools.cs",
    "src/TSMapEditor/TI/TIAboutWindowHelper.cs",
    "src/TSMapEditor/TI/TIFolderNameWindow.cs",
    "src/TSMapEditor/TI/TISentencePanel.cs",
    "src/TSMapEditor/TI/TIUiTestRunner.cs",
    "src/TSMapEditor/TI/TriggersWindow.TI.cs",
    "src/TSMapEditor/TI/TILuaCodeEditor.cs",
    "src/TSMapEditor/TI/TILuaExamplesWindow.cs",
    "src/TSMapEditor/TI/TILuaScriptWindow.cs",
    "src/TSMapEditor/TI/TIMcpEditorBridge.cs",
    "src/TSMapEditor/TI/LuaCheck.dll",
    "src/TSMapEditor/Config/Default/TriggerSentences.ini",
    "src/TSMapEditor/Config/Default/LuaFunctions.ini",
    "src/TSMapEditor/Content/LiberationMono-Regular.ttf",
    "src/TSMapEditor/Content/LiberationMono-LICENSE.txt",
    "src/MapEditorTI.Tests/MapEditorTI.Tests.csproj",
    "src/MapEditorTI.Check/MapEditorTI.Check.csproj",
)

OFFICIAL_SAVER_CSPROJ = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0-windows</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <UseWindowsForms>true</UseWindowsForms>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="{lib_csproj}" />
  </ItemGroup>
</Project>
"""

OFFICIAL_SAVER_PROGRAM = """using MapEditorLibrary;
using MapEditorLibrary.CCEngine;
using MapEditorLibrary.Extensions;
using MapEditorLibrary.Models;
using Rampastring.Tools;
using System.Diagnostics;
using System.Text;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
if (args.Length < 4) { Console.Error.WriteLine("Usage: OfficialSaver <editorDir> <gameDir> <mapsDirOrFile> <outDirOrFile> [limit]"); return 1; }
string editorDir = Path.GetFullPath(args[0]);
string gameDir = Path.GetFullPath(args[1]);
string srcPath = Path.GetFullPath(args[2]);
string outPath = Path.GetFullPath(args[3]);
int limit = args.Length >= 5 && int.TryParse(args[4], out int l) && l > 0 ? l : int.MaxValue;

Environment.CurrentDirectory = editorDir;
Logger.WriteToConsole = false;
Logger.WriteLogFile = false;
Constants.Init();
var fm = new CCFileManager { GameDirectory = gameDir };
fm.ReadConfig();
var gameConfig = new GameConfigINIFiles(gameDir, fm);

if (File.Exists(srcPath))
{
    Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
    var map = new Map(fm);
    map.LoadExisting(gameConfig, new IniFileEx(srcPath, fm));
    map.AutoSave(outPath);
    Console.WriteLine($"OFFICIAL SAVED 1/1 -> {outPath}");
    return 0;
}

var sw = Stopwatch.StartNew();
var maps = Directory.EnumerateFiles(srcPath, "*.*", SearchOption.AllDirectories)
    .Where(p => p.EndsWith(".map", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".mpr", StringComparison.OrdinalIgnoreCase))
    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
    .Take(limit)
    .ToList();

int ok = 0, failed = 0;
foreach (string mapPath in maps)
{
    string rel = Path.GetRelativePath(srcPath, mapPath);
    string dest = Path.Combine(outPath, rel);
    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
    try
    {
        var map = new Map(fm);
        map.LoadExisting(gameConfig, new IniFileEx(mapPath, fm));
        map.AutoSave(dest);
        if (!File.Exists(dest) || new FileInfo(dest).Length == 0) throw new IOException("No map written");
        ok++;
    }
    catch (Exception ex)
    {
        failed++;
        Console.Error.WriteLine($"OFFICIAL FAIL {rel}: {ex.GetType().Name}: {ex.Message}");
    }
}
sw.Stop();
Console.WriteLine($"OFFICIAL SAVED {ok}/{maps.Count} maps ({failed} failed) in {sw.Elapsed.TotalSeconds:F1}s");
return failed == 0 ? 0 : 1;
"""


def run(cmd, cwd=None, check=True, capture=False, below_normal=False):
    kwargs = {"cwd": str(cwd) if cwd else None}
    if capture:
        kwargs["stdout"] = subprocess.PIPE
        kwargs["stderr"] = subprocess.PIPE
        kwargs["text"] = True
        kwargs["encoding"] = "utf-8"
        kwargs["errors"] = "replace"
    if below_normal and os.name == "nt":
        kwargs["creationflags"] = 0x00004000  # BELOW_NORMAL_PRIORITY_CLASS
    return subprocess.run(cmd, check=check, **kwargs)


def parse_version_tag(tag):
    m = re.match(r"^v?(\d+)\.(\d+)\.(\d+)(?:\.(\d+))?$", tag.strip())
    if not m:
        return None
    return tuple(int(x or 0) for x in m.groups())


def find_latest_tag(repo):
    r = run(["git", "tag", "--list", "v*"], cwd=repo, capture=True)
    tags = []
    for line in r.stdout.splitlines():
        v = parse_version_tag(line)
        if v is not None:
            tags.append((v, line.strip()))
    if not tags:
        raise RuntimeError("No official v* release tags found in repository.")
    tags.sort()
    return tags[-1][1]


def count_wae_changed_lines(repo, base_ref):
    r = run(["git", "diff", "--numstat", base_ref, "HEAD"], cwd=repo, capture=True)
    wae_files = []
    ti_files = []
    wae_added = 0
    wae_deleted = 0
    ti_added = 0
    ti_deleted = 0

    for line in r.stdout.splitlines():
        parts = line.split("\t")
        if len(parts) != 3:
            continue
        add_s, del_s, path = parts
        add = int(add_s) if add_s.isdigit() else 0
        rem = int(del_s) if del_s.isdigit() else 0
        if any(path.startswith(p) for p in TI_OWN_PREFIXES):
            ti_files.append((path, add, rem))
            ti_added += add
            ti_deleted += rem
        else:
            wae_files.append((path, add, rem))
            wae_added += add
            wae_deleted += rem

    return {
        "wae_files": wae_files,
        "wae_added": wae_added,
        "wae_deleted": wae_deleted,
        "ti_files": ti_files,
        "ti_added": ti_added,
        "ti_deleted": ti_deleted,
    }


def stage_ti_editor_config(ti_dev_repo, ti_ref, fork_repo, dest_dir):
    dest_root = Path(dest_dir)
    dest_cfg = dest_root / "Config"
    dest_cfg.mkdir(parents=True, exist_ok=False)

    # Extract TI_Dev's full Editor/Config (including TSClient Default/ and TI overrides)
    prefix = "Modding Tools/Map Editors/Editor/Config/"
    r = run(["git", "ls-tree", "-r", "--name-only", ti_ref, prefix], cwd=ti_dev_repo, capture=True)
    for rel_git in r.stdout.splitlines():
        if not rel_git.startswith(prefix):
            continue
        rel = rel_git[len(prefix):]
        out_path = dest_cfg / rel
        out_path.parent.mkdir(parents=True, exist_ok=True)
        blob = subprocess.check_output(["git", "-C", str(ti_dev_repo), "show", f"{ti_ref}:{rel_git}"])
        out_path.write_bytes(blob)

    # Also copy editor-local MIX files (WAECache.mix, TIMarble.mix, etc.) if present
    ed_prefix = "Modding Tools/Map Editors/Editor/"
    r_mix = run(["git", "ls-tree", "--name-only", ti_ref, ed_prefix], cwd=ti_dev_repo, capture=True)
    for rel_git in r_mix.stdout.splitlines():
        if rel_git.lower().endswith(".mix"):
            name = Path(rel_git).name
            blob = subprocess.check_output(["git", "-C", str(ti_dev_repo), "show", f"{ti_ref}:{rel_git}"])
            (dest_root / name).write_bytes(blob)

    # Overlay fork-owned default config files (e.g. TriggerSentences.ini)
    sentences_src = Path(fork_repo) / "src/TSMapEditor/Config/Default/TriggerSentences.ini"
    if sentences_src.exists():
        (dest_cfg / "Default").mkdir(parents=True, exist_ok=True)
        shutil.copy2(sentences_src, dest_cfg / "Default/TriggerSentences.ini")


def extract_ti_maps(ti_dev_repo, ti_ref, dest_maps_dir):
    dest = Path(dest_maps_dir)
    dest.mkdir(parents=True, exist_ok=False)

    count = 0
    for tree_root in ("Maps", "Modding Tools/Map Editors/Examples"):
        r = run(["git", "ls-tree", "-r", "--name-only", ti_ref, tree_root], cwd=ti_dev_repo, capture=True)
        for rel_git in r.stdout.splitlines():
            if not rel_git.lower().endswith((".map", ".mpr")):
                continue
            out_path = dest / rel_git
            out_path.parent.mkdir(parents=True, exist_ok=True)
            blob = subprocess.check_output(["git", "-C", str(ti_dev_repo), "show", f"{ti_ref}:{rel_git}"])
            out_path.write_bytes(blob)
            count += 1
    return count


def build_official_saver(repo, tag, work_dir):
    wt = Path(work_dir) / "official"
    saver_dir = Path(work_dir) / "official-saver"
    run(["git", "worktree", "add", "--detach", str(wt), tag], cwd=repo, capture=True)

    saver_dir.mkdir(parents=True, exist_ok=True)
    lib_csproj = (wt / "src/MapEditorLibrary/MapEditorLibrary.csproj").resolve()
    (saver_dir / "OfficialSaver.csproj").write_text(OFFICIAL_SAVER_CSPROJ.format(lib_csproj=str(lib_csproj)), encoding="utf-8")
    (saver_dir / "Program.cs").write_text(OFFICIAL_SAVER_PROGRAM, encoding="utf-8")

    r = run(["dotnet", "build", str(saver_dir / "OfficialSaver.csproj"), "-c", "Release", "-m:2", "--nologo"], check=False, capture=True, below_normal=True)
    if r.returncode != 0:
        raise RuntimeError(f"Failed to build OfficialSaver against {tag}:\n{r.stdout}\n{r.stderr}")

    exe = saver_dir / "bin/Release/net8.0-windows/OfficialSaver.exe"
    return wt, exe


def compare_saved_maps(official_dir, fork_dir):
    official_root = Path(official_dir)
    fork_root = Path(fork_dir)
    official_maps = sorted(
        p.relative_to(official_root)
        for p in official_root.rglob("*")
        if p.is_file() and p.suffix.lower() in (".map", ".mpr")
    )

    identical = 0
    diffs = []
    if not official_maps:
        diffs.append((".", "no official maps saved"))
    for rel in official_maps:
        a, b = official_root / rel, fork_root / rel
        if not b.is_file():
            diffs.append((str(rel), "missing in fork output"))
        elif not a.stat().st_size or a.read_bytes() != b.read_bytes():
            diffs.append((str(rel), "empty file or different bytes"))
        else:
            identical += 1
    return identical, len(official_maps), diffs


def extract_section(map_bytes, section_name):
    header = f"[{section_name}]".encode("ascii")
    lines = map_bytes.splitlines()
    out = []
    inside = False
    for line in lines:
        s = line.strip()
        if s.startswith(b"[") and s.endswith(b"]"):
            if inside:
                break
            if s.lower() == header.lower():
                inside = True
                out.append(s)
        elif inside:
            if s:
                out.append(s)
    return out


def main():
    parser = argparse.ArgumentParser(description="Merge latest WAE release in a detached worktree and verify TI fork.")
    parser.add_argument("--repo", default=str(Path(__file__).resolve().parent.parent), help="Path to fork git repo")
    parser.add_argument("--ti-dev", default=os.getenv("TI_DEV"), required=not os.getenv("TI_DEV"), help="Path to TI_Dev repo")
    parser.add_argument("--ti-ref", default="origin/main", help="Git ref in TI_Dev for maps and editor config")
    parser.add_argument("--game-dir", help="TI game directory with INI/ and MIX files")
    parser.add_argument("--tag", default=None, help="Official WAE tag to merge (default: latest v* tag)")
    parser.add_argument("--no-fetch", action="store_true", help="Do not fetch from origin")
    parser.add_argument("--no-merge", action="store_true", help="Skip creating a detached test merge; check current HEAD")
    parser.add_argument("--skip-official-compare", action="store_true", help="Skip building official WAE tag for map diff")
    parser.add_argument("--work-dir", default=None, help="Working directory for temporary outputs (cleaned up unless specified)")
    parser.add_argument("--limit", type=int, default=0, help="Optional limit on number of maps to round-trip")
    args = parser.parse_args()

    repo = Path(args.repo).resolve()
    ti_dev = Path(args.ti_dev).resolve()
    game_dir = Path(args.game_dir or ti_dev).resolve()

    if not args.no_fetch:
        print("Fetching tags from origin...")
        r = run(["git", "fetch", "origin", "--tags"], cwd=repo, check=False, capture=True)
        if r.returncode != 0:
            print(f"WARNING: git fetch failed (continuing with local tags): {r.stderr.strip()}")

    tag = args.tag or find_latest_tag(repo)
    print(f"Official target tag: {tag}")

    parent = Path(args.work_dir).resolve() if args.work_dir else None
    if parent:
        parent.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="ti-wae-check-", dir=parent))
    source = repo
    trial = work / "trial"
    official_wt = work / "official"
    try:
        if not args.no_merge:
            run(["git", "worktree", "add", "--detach", str(trial), "HEAD"], cwd=source)
            repo = trial
            merge = run(["git", "merge", "--no-edit", tag], cwd=repo, check=False, capture=True)
            if merge.returncode:
                print(merge.stdout, merge.stderr)
                return 1
            print(f"Merge with {tag}: clean ({merge.stdout.strip()})")

        # 1. Check TI folders intact
        missing_ti = [p for p in REQUIRED_TI_PATHS if not (repo / p).exists()]
        if missing_ti:
            print("ERROR: Missing TI files:")
            for m in missing_ti:
                print(f"  MISSING: {m}")
            return 1
        print(f"TI folders intact ({len(REQUIRED_TI_PATHS)}/{len(REQUIRED_TI_PATHS)} files present).")

        # 2. Count lines changed in WAE's own files
        stats = count_wae_changed_lines(repo, tag)
        print(f"\nLines changed in WAE's own files vs {tag}: +{stats['wae_added']} / -{stats['wae_deleted']} across {len(stats['wae_files'])} files:")
        for path, add, rem in stats["wae_files"]:
            print(f"  {path}: +{add} / -{rem}")
        print(f"TI-owned files: +{stats['ti_added']} / -{stats['ti_deleted']} across {len(stats['ti_files'])} files.")

        # 3. Build fork + tests + headless checker
        print("\nBuilding TSMapEditor, MapEditorTI.Tests, MapEditorMCP.Tests, and MapEditorTI.Check...")
        for proj in (
            "src/TSMapEditor/TSMapEditor.csproj",
            "src/MapEditorTI.Tests/MapEditorTI.Tests.csproj",
            "src/MapEditorMCP.Tests/MapEditorMCP.Tests.csproj",
            "src/MapEditorTI.Check/MapEditorTI.Check.csproj",
        ):
            r = run(["dotnet", "build", proj, "-c", "Release", "-m:2", "--nologo"], cwd=repo, check=False, capture=True, below_normal=True)
            if r.returncode != 0:
                print(f"BUILD FAILED: {proj}\n{r.stdout}\n{r.stderr}")
                return 1
        print("Build succeeded.")

        # 4. Run unit tests
        print("\nRunning unit tests...")
        for test_proj in (
            "src/MapEditorTI.Tests/MapEditorTI.Tests.csproj",
            "src/MapEditorMCP.Tests/MapEditorMCP.Tests.csproj",
        ):
            r = run(["dotnet", "test", test_proj, "-c", "Release", "--no-build", "--nologo"], cwd=repo, check=False, capture=True, below_normal=True)
            lines = [ln for ln in r.stdout.splitlines() if ln.strip()]
            print("  " + (lines[-1] if lines else test_proj))
            if r.returncode != 0:
                print(r.stdout)
                print(r.stderr)
                return 1

        # 5. Stage TI editor config and maps
        work.mkdir(parents=True, exist_ok=True)
        editor_cfg_dir = work / "editor-cfg"
        maps_dir = work / "maps"
        fork_saved_dir = work / "saved-fork"
        official_saved_dir = work / "saved-official"

        stage_ti_editor_config(ti_dev, args.ti_ref, repo, editor_cfg_dir)
        map_count = extract_ti_maps(ti_dev, args.ti_ref, maps_dir)
        print(f"\nExtracted {map_count} maps from {args.ti_ref}.")

        checker_exe = repo / "src/MapEditorTI.Check/bin/Release/net8.0-windows/MapEditorTI.Check.exe"

        print("\nChecking trigger sentences across TI config and all maps...")
        r = run([
            str(checker_exe), "check-sentences",
            "--editor-dir", str(editor_cfg_dir),
            "--game-dir", str(game_dir),
            "--maps-dir", str(maps_dir),
        ], check=False, capture=True, below_normal=True)
        print(r.stdout.strip())
        if r.returncode != 0:
            print(r.stderr)
            return 1

        print("\nRunning stress checks (400 triggers, empty names, odd OR/NOT, unknown IDs, missing teams)...")
        r = run([
            str(checker_exe), "stress",
            "--editor-dir", str(editor_cfg_dir),
            "--game-dir", str(game_dir),
        ], check=False, capture=True, below_normal=True)
        print(r.stdout.strip())
        if r.returncode != 0:
            print(r.stderr)
            return 1

        print("\nRound-tripping maps with TI fork MapEditorLibrary...")
        save_cmd = [
            str(checker_exe), "save-maps",
            "--editor-dir", str(editor_cfg_dir),
            "--game-dir", str(game_dir),
            "--maps-dir", str(maps_dir),
            "--out-dir", str(fork_saved_dir),
        ]
        if args.limit > 0:
            save_cmd.extend(["--limit", str(args.limit)])
        r = run(save_cmd, check=False, capture=True, below_normal=True)
        print(r.stdout.strip())
        if r.returncode != 0:
            print(r.stderr)
            return 1

        if not args.skip_official_compare:
            print(f"\nBuilding official WAE ({tag}) headless saver for comparison...")
            official_wt, official_exe = build_official_saver(repo, tag, work)
            off_cmd = [str(official_exe), str(editor_cfg_dir), str(game_dir), str(maps_dir), str(official_saved_dir)]
            if args.limit > 0:
                off_cmd.append(str(args.limit))
            r = run(off_cmd, check=False, capture=True, below_normal=True)
            print(r.stdout.strip())
            if r.returncode != 0:
                print(r.stderr)
                return 1

            identical, total, diffs = compare_saved_maps(official_saved_dir, fork_saved_dir)
            print(f"Map diff vs official WAE {tag}: {identical}/{total} byte-identical.")
            expected = min(args.limit, map_count) if args.limit > 0 else map_count
            if total != expected:
                print(f"Expected {expected} maps but the official editor saved {total}.")
                return 1
            if diffs:
                for rel, msg in diffs[:20]:
                    print(f"  DIFF: {rel}: {msg}")
                return 1

            # Prove official WAE preserves [TIEditorTriggers] when loading and re-saving a map
            sample_map = maps_dir / "Modding Tools/Map Editors/Examples/Nod 16 Attack Waves.map"
            if not sample_map.exists():
                sample_map = next(maps_dir.rglob("*.map"))
            ti_meta_map = work / "ti_meta_saved.map"
            off_resaved_map = work / "official_resaved.map"

            r = run([
                str(checker_exe), "add-ti-metadata",
                "--editor-dir", str(editor_cfg_dir),
                "--game-dir", str(game_dir),
                "--in-map", str(sample_map),
                "--out-map", str(ti_meta_map),
            ], check=False, capture=True, below_normal=True)
            print("\n" + r.stdout.strip())
            if r.returncode != 0:
                print(r.stderr)
                return 1

            r = run([str(official_exe), str(editor_cfg_dir), str(game_dir), str(ti_meta_map), str(off_resaved_map)],
                    check=False, capture=True, below_normal=True)
            print(r.stdout.strip())
            if r.returncode != 0:
                print(r.stderr)
                return 1

            sec_before = extract_section(ti_meta_map.read_bytes(), "TIEditorTriggers")
            sec_after = extract_section(off_resaved_map.read_bytes(), "TIEditorTriggers")
            if not sec_before or sec_before != sec_after:
                print("ERROR: Official WAE did NOT preserve [TIEditorTriggers]!")
                print("  Before:", sec_before)
                print("  After: ", sec_after)
                return 1
            print(f"[TIEditorTriggers] preservation proof PASSED ({len(sec_after)} lines kept identically by official WAE {tag}).")

        print("\nALL CHECKS PASSED.")
        return 0
    finally:
        for checkout in (official_wt, trial):
            if checkout.exists():
                run(["git", "worktree", "remove", "--force", str(checkout)], cwd=source)
        if parent:
            print(f"Results: {work}")
        else:
            shutil.rmtree(work)


if __name__ == "__main__":
    sys.exit(main())
