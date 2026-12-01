using System;
using System.Collections.Generic;
using System.IO;

namespace PointSpotter
{
    /// <summary>Diagnostics log: %APPDATA%\PointSpotter\log.txt (each error type is written a few times only).</summary>
    public static class Log
    {
        public const string Version = "3.58";
        static readonly Dictionary<string, int> counts = new Dictionary<string, int>();

        public static string FilePath
        {
            get { return Path.Combine(SpotterState.DataFolder, "log.txt"); }
        }

        public static void Info(string message)
        {
            Write("INFO ", message);
        }

        public static void Error(string where, Exception ex)
        {
            string key = where + "|" + ex.GetType().Name;
            int n;
            counts.TryGetValue(key, out n);
            counts[key] = n + 1;
            if (n >= 3) return;
            Write("ERROR", where + ": " + ex.GetType().Name + ": " + ex.Message + Environment.NewLine + ex.StackTrace);
        }

        static void Write(string level, string message)
        {
            try
            {
                Directory.CreateDirectory(SpotterState.DataFolder);
                FileInfo fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 2000000) fi.Delete();
                File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + level + " " + message + Environment.NewLine);
            }
            catch { }
        }
    }
}
