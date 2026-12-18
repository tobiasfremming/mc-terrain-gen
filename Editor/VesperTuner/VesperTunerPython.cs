// The Vesper Tuner's Save step: runs `python Vesper.py <Assets/TerrainGen>` (Tools~/SpeciesGen/Vesper.py, which loads
// Vesper.tuning.json) with System.Diagnostics.Process. The interpreter: the one set in the tuner window, else `python`,
// else `py -3` (the Windows launcher); the Microsoft Store's `python` stub (exit 9009) counts as missing. CREATURE_KIT_SCRIPTS
// (the creature-kit skill's scripts, where kityaml lives) is set when the window names it or <project>/.claude has it;
// otherwise Vesper.py finds it itself (the project's .claude, or a worktree's main checkout).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace TerrainGen.EditorTools
{
    public static class VesperTunerPython
    {
        public sealed class Result
        {
            public string Exe, Output, Error;
            public int ExitCode = -1;
            public bool Started;
            public bool Ok => Started && ExitCode == 0;
            public override string ToString() => $"{Exe ?? "(no python)"} exit {ExitCode}\n{Output}{Error}";
        }

        const int kTimeoutMs = 120000;

        // (file, leading arguments) to try, in order
        public static List<(string file, string args)> Candidates(string configured)
        {
            var list = new List<(string, string)>();
            if (!string.IsNullOrWhiteSpace(configured)) list.Add((configured.Trim(), ""));
            list.Add(("python", ""));
            list.Add(("py", "-3 "));
            return list;
        }

        // The creature-kit scripts folder for CREATURE_KIT_SCRIPTS: the configured one, else <project>/.claude/skills/
        // creature-kit/scripts if it has kityaml.py, else null (Vesper.py searches on its own).
        public static string KitScripts(string configured, string projectRoot)
        {
            if (!string.IsNullOrWhiteSpace(configured)) return configured.Trim();
            string p = Path.Combine(projectRoot, ".claude", "skills", "creature-kit", "scripts");
            return File.Exists(Path.Combine(p, "kityaml.py")) ? p : null;
        }

        public static Result Run(string configuredPython, string kitScripts, string script, params string[] args)
        {
            var sb = new StringBuilder();
            sb.Append('"').Append(script).Append('"');
            foreach (string a in args) sb.Append(" \"").Append(a).Append('"');
            Result last = new Result();
            foreach (var (file, lead) in Candidates(configuredPython))
            {
                Result r = RunOnce(file, lead + sb, kitScripts, Path.GetDirectoryName(script));
                if (r.Started && r.ExitCode != 9009) return r;   // 9009: Windows' "not found" (the Store stub)
                last = r;
                if (!string.IsNullOrWhiteSpace(configuredPython) && file == configuredPython.Trim() && r.Started) return r;
            }
            return last;
        }

        static Result RunOnce(string file, string arguments, string kitScripts, string workDir)
        {
            var r = new Result { Exe = file };
            var psi = new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                WorkingDirectory = workDir ?? "",
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            if (!string.IsNullOrEmpty(kitScripts)) psi.EnvironmentVariables["CREATURE_KIT_SCRIPTS"] = kitScripts;
            psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            var o = new StringBuilder(); var e = new StringBuilder();
            try
            {
                using (var p = new Process { StartInfo = psi })
                {
                    p.OutputDataReceived += (_, d) => { if (d.Data != null) lock (o) o.AppendLine(d.Data); };
                    p.ErrorDataReceived += (_, d) => { if (d.Data != null) lock (e) e.AppendLine(d.Data); };
                    p.Start();
                    r.Started = true;
                    p.BeginOutputReadLine(); p.BeginErrorReadLine();
                    if (!p.WaitForExit(kTimeoutMs))
                    {
                        try { p.Kill(); } catch (InvalidOperationException) { }
                        e.AppendLine($"timed out after {kTimeoutMs / 1000} s");
                        r.ExitCode = -2;
                    }
                    else
                    {
                        p.WaitForExit();   // flush the async readers
                        r.ExitCode = p.ExitCode;
                    }
                }
            }
            catch (Win32Exception ex) { r.Started = false; e.AppendLine(file + ": " + ex.Message); }
            catch (InvalidOperationException ex) { r.Started = false; e.AppendLine(file + ": " + ex.Message); }
            lock (o) r.Output = o.ToString();
            lock (e) r.Error = e.ToString();
            return r;
        }
    }
}
