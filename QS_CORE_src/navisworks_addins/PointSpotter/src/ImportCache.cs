using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;

namespace PointSpotter
{
    /// <summary>
    /// The imported zones of a model, saved after every change (import, edit, Z, ticks, names, each zone of a run) under
    /// %APPDATA%\PointSpotter\imports, one file per model. Reopening the model brings them back as they were,
    /// with which zones already have their selection set (a stopped run resumes where it stopped).
    /// </summary>
    public static class ImportCache
    {
        [DataContract]
        public class CacheFile
        {
            [DataMember] public string Model, Drawing, Level, Naming;
            [DataMember] public int InsUnits, Texts, Skipped, HiddenSkipped;
            [DataMember] public DateTime Saved;
            [DataMember] public List<CacheZone> Zones = new List<CacheZone>();
        }

        [DataContract]
        public class CacheZone
        {
            [DataMember] public string Name, Layer, Text, LastSetName, Floor;
            [DataMember] public bool Circle, Ticked, Ran, Dirty, UseZ, AnyPart, Split, PerLevel, SkipHidden, Stacked, StackBelow, StackAbove, StackTop;
            [DataMember] public int Shape;
            [DataMember] public double Width, SourceScale, ZMin, ZMax;
            [DataMember] public double[] Points, Vertices, Picks;   // x, y, z triples
            [DataMember] public double[] StackZ;
            [DataMember] public List<string> Levels;
        }

        public static string Folder { get { return Path.Combine(SpotterState.DataFolder, "imports"); } }

        public static string FileFor(string model)
        {
            if (string.IsNullOrEmpty(model)) return null;
            using (SHA1 sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(model.ToLowerInvariant()));
                return Path.Combine(Folder, Path.GetFileNameWithoutExtension(model) + "_" + BitConverter.ToString(h, 0, 8).Replace("-", "") + ".zones.json");
            }
        }

        static double[] Flat(List<V3> l)
        {
            double[] a = new double[l.Count * 3];
            for (int i = 0; i < l.Count; i++) { a[i * 3] = l[i].X; a[i * 3 + 1] = l[i].Y; a[i * 3 + 2] = l[i].Z; }
            return a;
        }

        static List<V3> Unflat(double[] a)
        {
            List<V3> l = new List<V3>();
            if (a != null) for (int i = 0; i + 2 < a.Length; i += 3) l.Add(new V3(a[i], a[i + 1], a[i + 2]));
            return l;
        }

        /// <summary>Writes the zones (imported list order). file = null: the model's own cache file.</summary>
        public static void Save(string file, string model, DxfZoneFile f, List<ZoneDef> zones, string level)
        {
            if (file == null || f == null) return;
            CacheFile c = new CacheFile
            {
                Model = model, Drawing = f.File, Level = level, Naming = SpotterState.Settings.ImportNaming, InsUnits = f.InsUnits,
                Texts = f.Texts, Skipped = f.Skipped, HiddenSkipped = f.HiddenSkipped, Saved = DateTime.Now
            };
            foreach (ZoneDef z in zones)
            {
                DxfZone d = z.Source ?? new DxfZone { Name = z.Name, Layer = "" };
                c.Zones.Add(new CacheZone
                {
                    Name = z.Name, Layer = d.Layer, Text = d.Text, LastSetName = z.LastSetName, Circle = d.Circle, Ticked = d.Ticked, Floor = d.Floor,
                    Stacked = z.Stacked, StackBelow = z.StackBelow, StackAbove = z.StackAbove, StackTop = z.StackTop, StackZ = z.StackZ == null ? null : z.StackZ.ToArray(),
                    Ran = z.Ran, Dirty = z.Dirty, UseZ = z.UseZ, AnyPart = z.AnyPart, Split = z.Split, PerLevel = z.PerLevel, SkipHidden = z.SkipHidden,
                    Shape = (int)z.Shape, Width = z.Width, SourceScale = z.SourceScale, ZMin = z.ZMin, ZMax = z.ZMax,
                    Points = Flat(d.Points), Vertices = Flat(z.Vertices), Picks = Flat(z.Picks),
                    Levels = z.Levels == null ? null : z.Levels.Select(b => b.Name).ToList()
                });
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string tmp = file + ".tmp";
            using (FileStream fs = File.Create(tmp))
                new DataContractJsonSerializer(typeof(CacheFile)).WriteObject(fs, c);
            if (File.Exists(file)) File.Delete(file);
            File.Move(tmp, file);
        }

        public static CacheFile Read(string file)
        {
            using (FileStream fs = File.OpenRead(file))
                return (CacheFile)new DataContractJsonSerializer(typeof(CacheFile)).ReadObject(fs);
        }

        /// <summary>Cache -> drawing file + zones (levels resolved against the model's levels by name).</summary>
        public static DxfZoneFile Restore(CacheFile c, List<LevelBand> modelLevels, List<ZoneDef> zones)
        {
            DxfZoneFile f = new DxfZoneFile { File = c.Drawing, InsUnits = c.InsUnits, Texts = c.Texts, Skipped = c.Skipped, HiddenSkipped = c.HiddenSkipped };
            zones.Clear();
            foreach (CacheZone cz in c.Zones)
            {
                DxfZone d = new DxfZone { Name = cz.Name, Layer = cz.Layer ?? "", Text = cz.Text, Floor = cz.Floor, Circle = cz.Circle, Ticked = cz.Ticked, Points = Unflat(cz.Points) };
                ZoneDef z = new ZoneDef
                {
                    Name = cz.Name, Shape = (ZoneShape)cz.Shape, Width = cz.Width, Vertices = Unflat(cz.Vertices), Picks = Unflat(cz.Picks),
                    UseZ = cz.UseZ, ZMin = cz.ZMin, ZMax = cz.ZMax, AnyPart = cz.AnyPart, Split = cz.Split, PerLevel = cz.PerLevel, SkipHidden = cz.SkipHidden,
                    Source = d, SourceScale = cz.SourceScale <= 0 ? 1 : cz.SourceScale, Ran = cz.Ran, Dirty = cz.Dirty, LastSetName = cz.LastSetName,
                    Stacked = cz.Stacked, StackBelow = cz.StackBelow, StackAbove = cz.StackAbove, StackTop = cz.StackTop, Floor = cz.Floor,
                    StackZ = cz.StackZ == null ? null : cz.StackZ.ToList()
                };
                if (cz.Levels != null)
                {
                    z.Levels = cz.Levels.Select(n => modelLevels.FirstOrDefault(b => string.Equals(b.Name, n, StringComparison.OrdinalIgnoreCase))).Where(b => b != null).ToList();
                    if (z.Levels.Count == 0) z.Levels = null;   // other model: all levels
                }
                f.Zones.Add(d);
                zones.Add(z);
            }
            return f;
        }
    }
}
