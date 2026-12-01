using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace PointSpotter
{
    /// <summary>
    /// DWG -> ASCII DXF for the zone import. DWG is a closed format, so an installed converter does it:
    /// AutoCAD's core console (accoreconsole.exe, AutoCAD 2013+, no window) or the free ODA File Converter.
    /// </summary>
    public static class DwgConvert
    {
        /// <summary>The converter found on this PC (description), or null.</summary>
        public static string Available()
        {
            string a = FindAccore();
            if (a != null) return "AutoCAD core console (" + Path.GetFileName(Path.GetDirectoryName(a)) + ")";
            string o = FindOda();
            return o != null ? "ODA File Converter" : null;
        }

        static IEnumerable<string> ProgramDirs()
        {
            List<string> l = new List<string>();
            foreach (string v in new[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)" })
            {
                string d = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrEmpty(d) && Directory.Exists(d) && !l.Contains(d, StringComparer.OrdinalIgnoreCase)) l.Add(d);
            }
            return l;
        }

        /// <summary>Newest accoreconsole.exe under Program Files\Autodesk\* (AutoCAD and its verticals).</summary>
        static string FindAccore()
        {
            List<string> found = new List<string>();
            foreach (string pf in ProgramDirs())
            {
                string ad = Path.Combine(pf, "Autodesk");
                if (!Directory.Exists(ad)) continue;
                try
                {
                    foreach (string d in Directory.GetDirectories(ad))
                    {
                        string exe = Path.Combine(d, "accoreconsole.exe");
                        if (File.Exists(exe)) found.Add(exe);
                    }
                }
                catch { }
            }
            return found.OrderByDescending(f => Path.GetFileName(Path.GetDirectoryName(f)), StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }

        static string FindOda()
        {
            foreach (string pf in ProgramDirs())
            {
                string od = Path.Combine(pf, "ODA");
                if (!Directory.Exists(od)) continue;
                try
                {
                    string exe = Directory.GetDirectories(od, "ODAFileConverter*").OrderByDescending(d => d)
                                          .Select(d => Path.Combine(d, "ODAFileConverter.exe")).FirstOrDefault(File.Exists);
                    if (exe != null) return exe;
                }
                catch { }
            }
            return null;
        }

        /// <summary>
        /// Converts the DWG to a temporary ASCII DXF and returns its path. pump is called while waiting
        /// (keeps the panel responsive). Throws with a readable message when there is no converter or it fails.
        /// </summary>
        public static string ToDxf(string dwg, Action<string> pump)
        {
            string work = Path.Combine(Path.GetTempPath(), "PointSpotter_dwg_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(work);
            // work on a copy: the drawing may be open (locked) in AutoCAD
            string src = Path.Combine(work, "zones.dwg");
            using (FileStream i = new FileStream(dwg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (FileStream o = File.Create(src)) i.CopyTo(o);
            string dxf = Path.Combine(work, "zones.dxf");

            string accore = FindAccore();
            if (accore != null)
            {
                string scr = Path.Combine(work, "todxf.scr");
                // SAVEAS -> DXF -> 16 decimals -> file name (quoted: the temp path can have spaces)
                File.WriteAllText(scr, "_.SAVEAS DXF 16 \"" + dxf + "\"\r\n", new UTF8Encoding(false));
                Run(accore, "/i \"" + src + "\" /s \"" + scr + "\"", work, pump, "AutoCAD core console");
            }
            else
            {
                string oda = FindOda();
                if (oda == null)
                    throw new InvalidOperationException("Reading a DWG needs AutoCAD (2013 or newer) or the free ODA File Converter on this PC.\n\n" +
                                                        "Otherwise open the drawing in AutoCAD and use Save As > DXF, then import the DXF.");
                string outDir = Path.Combine(work, "out");
                Directory.CreateDirectory(outDir);
                Run(oda, "\"" + work + "\" \"" + outDir + "\" \"ACAD2018\" \"DXF\" \"0\" \"1\" \"zones.dwg\"", work, pump, "ODA File Converter");
                string o2 = Path.Combine(outDir, "zones.dxf");
                if (File.Exists(o2)) File.Copy(o2, dxf, true);
            }
            if (!File.Exists(dxf) || new FileInfo(dxf).Length == 0)
                throw new InvalidOperationException("The DWG could not be converted (no DXF was written). Check that the file opens in AutoCAD, or save it as DXF and import that.");
            Log.Info("dwg converted: " + dwg + " -> " + dxf + " (" + new FileInfo(dxf).Length + " bytes)");
            return dxf;
        }

        static void Run(string exe, string args, string dir, Action<string> pump, string what)
        {
            ProcessStartInfo si = new ProcessStartInfo(exe, args)
            {
                WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            Log.Info("dwg convert: " + exe + " " + args);
            using (Process p = Process.Start(si))
            {
                p.OutputDataReceived += delegate { };
                p.ErrorDataReceived += delegate { };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                Stopwatch sw = Stopwatch.StartNew();
                while (!p.WaitForExit(200))
                {
                    if (pump != null) pump("Converting the DWG with the " + what + "… " + (int)sw.Elapsed.TotalSeconds + " s");
                    if (sw.Elapsed.TotalSeconds > 240)
                    {
                        try { p.Kill(); } catch { }
                        throw new TimeoutException("The " + what + " did not finish in 4 minutes.");
                    }
                }
            }
        }
    }
}
