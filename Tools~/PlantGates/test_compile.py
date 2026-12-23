"""Compile EditMode test files offline (Roslyn, no Editor) against the Unity DLLs, NUnit from Library/PackageCache and the
runtime check assembly Library/ClaudeCompileCheck/check.dll (built by .claude/skills/marchingcubes-workflow/scripts/
compile_check.py; run that first, after any runtime edit).

  python test_compile.py ShrubBuildTests.cs ShrubWindTests.cs      (file names under Assets/TerrainGen/Tests/EditMode)
Passing: no error lines, "rc 0". This only proves the tests COMPILE; they stay UNRUN until the user runs the Test Runner.
"""
import glob, os, re, subprocess, sys
root = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", ".."))   # Tools~/PlantGates -> project
_ver = re.search(r"m_EditorVersion:\s*(\S+)", open(os.path.join(root, "ProjectSettings", "ProjectVersion.txt")).read()).group(1)
data = os.environ.get("UNITY_DATA", r"C:\Program Files\Unity\Hub\Editor\%s\Editor\Data" % _ver)
if not sys.argv[1:]: sys.exit(__doc__)
if not os.path.exists(os.path.join(root, "Library", "ClaudeCompileCheck", "check.dll")):
    sys.exit("Library/ClaudeCompileCheck/check.dll missing: run .claude/skills/marchingcubes-workflow/scripts/compile_check.py first")
refs = glob.glob(os.path.join(data, "Managed", "UnityEngine", "UnityEngine*.dll"))
refs.append(os.path.join(data, "NetStandard", "ref", "2.1.0", "netstandard.dll"))
refs.append(os.path.join(data, "Managed", "UnityEditor.dll"))
refs += glob.glob(os.path.join(data, "Managed", "UnityEngine", "UnityEditor*.dll"))
for name in ("TerrainGen.LSystem", "Unity.RenderPipelines.Universal.Runtime", "Unity.RenderPipelines.Core.Runtime", "Unity.InputSystem", "Unity.Mathematics", "Unity.Burst", "Unity.Collections"):
    p = os.path.join(root, "Library", "ScriptAssemblies", name + ".dll")
    if os.path.exists(p): refs.append(p)
refs.append(os.path.join(root, "Library", "ClaudeCompileCheck", "check.dll"))
nunit = glob.glob(os.path.join(root, "Library", "PackageCache", "com.unity.ext.nunit*", "**", "nunit.framework.dll"), recursive=True)
print("nunit", nunit[:1])
refs += nunit[:1]
refs.append(os.path.join(data, "NetStandard", "compat", "2.1.0", "shims", "netfx", "mscorlib.dll"))
t = os.path.join(root, "Assets", "TerrainGen", "Tests", "EditMode")
srcs = [os.path.join(t, f) for f in sys.argv[1:]]
out = os.path.join(root, "Library", "ClaudeCompileCheck")
rsp = os.path.join(out, "tests.rsp")
lines = [f'/r:"{r}"' for r in refs] + [f'"{s}"' for s in srcs]
lines.append(f'/nologo /target:library /out:"{os.path.join(out, "TerrainGen.Tests.dll")}" /nowarn:CS0618,CS0649,CS0414,CS0168,CS0219,CS0108,CS0162 /langversion:9 /define:UNITY_6000_0_OR_NEWER;UNITY_2022_1_OR_NEWER;UNITY_EDITOR')
open(rsp, "w").write("\n".join(lines))
csc = sorted(glob.glob(r"C:\Program Files\dotnet\sdk\*\Roslyn\bincore\csc.dll"))[-1]
p = subprocess.run(["dotnet", "exec", csc, "@" + rsp], capture_output=True, text=True)
o = (p.stdout + p.stderr)
print("\n".join([l for l in o.splitlines() if "error" in l][:40]))
print("rc", p.returncode)
sys.exit(p.returncode)
