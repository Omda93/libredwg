using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Navisworks.Api;
using NavisApp = Autodesk.Navisworks.Api.Application;

namespace PointSpotter
{
    /// <summary>One annotation on the model: a text, a revision cloud or a multi-leader, anchored to model points (it follows the camera).</summary>
    [DataContract]
    public class Markup
    {
        [DataMember] public int Id;
        /// <summary>"Text", "Cloud" or "Leader".</summary>
        [DataMember] public string Kind;
        /// <summary>Raw model points, x y z triples. Text: the anchor. Cloud: the corners. Leader: the arrow tips, then the text position (last).</summary>
        [DataMember] public double[] Pts;
        [DataMember] public string Text;
        [DataMember] public string Color = "#E8392B";
        /// <summary>Text height in pixels (clouds: the arc size).</summary>
        [DataMember] public int Size = 18;
        [DataMember] public double Width = 2.5;
        [DataMember] public bool Visible = true;
        [DataMember] public string Created;

        public List<V3> Points
        {
            get
            {
                List<V3> l = new List<V3>();
                if (Pts != null) for (int i = 0; i + 2 < Pts.Length; i += 3) l.Add(new V3(Pts[i], Pts[i + 1], Pts[i + 2]));
                return l;
            }
            set { Pts = value.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray(); }
        }
    }

    [DataContract]
    class MarkupFile
    {
        [DataMember] public string Model;
        [DataMember] public List<Markup> Items = new List<Markup>();
    }

    /// <summary>
    /// The annotations of the open model (texts, revision clouds, multi-leaders): picked on the model with the pick tool,
    /// drawn by MarkerRender in the overlay, listed in the Markup tab, saved per model in %APPDATA%\PointSpotter\markups.
    /// </summary>
    public static class Markups
    {
        public static readonly List<Markup> Items = new List<Markup>();
        /// <summary>Kind being placed ("Text", "Cloud", "Leader"), null when not placing.</summary>
        public static string CaptureKind;
        public static readonly List<V3> Pending = new List<V3>();
        public static bool Capturing { get { return CaptureKind != null; } }
        public static int SelectedId = -1;
        /// <summary>Hide every annotation (the Show column is kept).</summary>
        public static bool HideAll;
        /// <summary>Show only the selected annotation.</summary>
        public static bool OnlySelected;

        // style of the next one
        public static string NewColor = "#E8392B";
        public static int NewSize = 18;
        public static double NewWidth = 2.5;

        /// <summary>Multi-leader button latched: when one is finished the next begins at once (the button or Esc ends it).</summary>
        public static bool Continuous;
        /// <summary>Move stays armed after a click: every click moves it again (the button or Esc ends it).</summary>
        public static bool MoveKeep;

        /// <summary>The panel asks the text (kind, current text) -> text, or null = cancel.</summary>
        public static Func<string, string, string> AskText;
        public static event Action Changed;
        public static string Hint = "";

        static string loadedFor;

        public static bool AnyVisible
        {
            get { return !HideAll && (Items.Any(m => m.Visible) || Capturing); }
        }

        public static bool IsShown(Markup m)
        {
            if (HideAll || !m.Visible) return false;
            return !OnlySelected || m.Id == SelectedId;
        }

        public static void Begin(string kind)
        {
            CaptureKind = kind;
            Pending.Clear();
            Hint = kind == "Text" ? "Text: click the point the text belongs to."
                 : kind == "Cloud" ? "Cloud: click the corners around the area, Enter = close the cloud (Backspace = undo a corner, Esc = cancel)."
                 : kind == "Move" ? (MoveKeep ? "Move: click the new position - every click moves it again (tick 'with arrows' to move a leader whole). Esc or the Move button = done."
                                              : "Move: click the new position (a leader moves its text; tick 'with arrows' to move it all). Esc = cancel.")
                 : "Multi-leader: click the arrow tip, then where the text goes: the text box opens at once. Ctrl+click = one more arrow tip." +
                   (Continuous ? "  The button stays on: the next leader starts by itself (press it again or Esc to stop)." : "");
            Raise();
        }

        public static void Pick(V3 p) { Pick(p, false); }

        /// <param name="ctrl">multi-leader: Ctrl+click adds another arrow tip; a plain click after the first tip is the text position</param>
        public static void Pick(V3 p, bool ctrl)
        {
            if (!Capturing) return;
            if (CaptureKind == "Move") { MoveTo(p); return; }
            Pending.Add(p);
            if (CaptureKind == "Text") Finish();
            else if (CaptureKind == "Leader" && Pending.Count >= 2 && !ctrl) Finish();
            else Raise();
        }

        // ------------------------------------------------------------------ move one on the view

        public static int MoveId = -1;
        public static bool MoveWithArrows;

        public static void BeginMove(int id, bool withArrows)
        {
            if (!Items.Any(m => m.Id == id)) return;
            MoveId = id;
            MoveWithArrows = withArrows;
            Begin("Move");
        }

        /// <summary>The point a move starts from: the text of a text / leader, the middle of a cloud.</summary>
        public static V3 Reference(Markup m)
        {
            List<V3> p = m.Points;
            if (p.Count == 0) return new V3(0, 0, 0);
            if (m.Kind == "Leader") return p[p.Count - 1];
            if (m.Kind == "Cloud") return new V3(p.Average(v => v.X), p.Average(v => v.Y), p.Average(v => v.Z));
            return p[0];
        }

        static void MoveTo(V3 to)
        {
            Markup m = Items.FirstOrDefault(x => x.Id == MoveId);
            if (m != null)
            {
                V3 d = to - Reference(m);
                List<V3> p = m.Points;
                for (int i = 0; i < p.Count; i++)
                    if (m.Kind != "Leader" || MoveWithArrows || i == p.Count - 1) p[i] = p[i] + d;
                m.Points = p;
                Log.Info("markup #" + m.Id + " moved");
                Save();
                if (MoveKeep) { Raise(); return; }   // stays armed: the next click moves it again (Esc / the button ends it)
            }
            CaptureKind = null;
            MoveId = -1;
            Hint = "";
            Raise();
        }

        /// <summary>Send to view: the camera frames the annotation (keeps its viewing direction).</summary>
        public static void Frame(Markup m)
        {
            try
            {
                Document doc = NavisApp.ActiveDocument;
                if (doc == null || m == null) return;
                List<V3> p = m.Points;
                if (p.Count == 0) return;
                double mpu = SpotterState.MetersPer(SpotterState.UnitsName);
                double pad = 4.0 / (mpu > 0 ? mpu : 1);   // about 4 m around it
                double x0 = p.Min(v => v.X) - pad, x1 = p.Max(v => v.X) + pad, y0 = p.Min(v => v.Y) - pad, y1 = p.Max(v => v.Y) + pad, z0 = p.Min(v => v.Z) - pad, z1 = p.Max(v => v.Z) + pad;
                Viewpoint vp = doc.CurrentViewpoint.CreateCopy();
                vp.ZoomBox(new BoundingBox3D(new Point3D(x0, y0, z0), new Point3D(x1, y1, z1)));
                doc.CurrentViewpoint.CopyFrom(vp);
                SelectedId = m.Id;
                Raise();
            }
            catch (Exception ex) { Log.Error("markup send to view", ex); }
        }

        public static void UndoPick()
        {
            if (Pending.Count > 0) Pending.RemoveAt(Pending.Count - 1);
            Raise();
        }

        public static void Cancel()
        {
            CaptureKind = null;
            Pending.Clear();
            Continuous = false;
            MoveKeep = false;
            MoveId = -1;
            Hint = "";
            Raise();
        }

        /// <summary>Ends the one being placed: checks its points, asks its text, adds it.</summary>
        public static void Finish()
        {
            if (!Capturing) return;
            string kind = CaptureKind;
            int need = kind == "Text" ? 1 : kind == "Cloud" ? 3 : 2;
            if (Pending.Count < need)
            {
                Hint = kind == "Cloud" ? "A cloud needs at least 3 corners." : kind == "Leader" ? "A leader needs an arrow tip and a text position." : Hint;
                Raise();
                return;
            }
            string text = "";
            if (kind != "Cloud" && AskText != null)
            {
                text = AskText(kind, "");
                if (text == null) { Cancel(); return; }
            }
            Markup m = new Markup
            {
                Id = Items.Count == 0 ? 1 : Items.Max(x => x.Id) + 1, Kind = kind, Text = text, Color = NewColor, Size = NewSize, Width = NewWidth,
                Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            };
            m.Points = Pending.ToList();
            Items.Add(m);
            SelectedId = m.Id;
            Log.Info("markup " + kind + " #" + m.Id + " (" + Pending.Count + " points)");
            CaptureKind = null;
            Pending.Clear();
            Hint = "";
            Save();
            if (Continuous && kind == "Leader") { Begin(kind); return; }   // latched: the next leader starts at once
            Raise();
        }

        public static void Remove(IEnumerable<int> ids)
        {
            HashSet<int> h = new HashSet<int>(ids);
            Items.RemoveAll(m => h.Contains(m.Id));
            Save();
            Raise();
        }

        public static void Raise()
        {
            Action a = Changed;
            if (a != null) a();
            SpotterState.Redraw();
        }

        // ------------------------------------------------------------------ one file per model

        static string FileFor(string model)
        {
            string folder = Path.Combine(SpotterState.DataFolder, "markups");
            Directory.CreateDirectory(folder);
            byte[] h;
            using (SHA1 sha = SHA1.Create()) h = sha.ComputeHash(Encoding.UTF8.GetBytes((model ?? "").ToLowerInvariant()));
            return Path.Combine(folder, Path.GetFileNameWithoutExtension(model) + "_" + BitConverter.ToString(h, 0, 6).Replace("-", "") + ".markups.json");
        }

        static string CurrentModel()
        {
            try { Document d = NavisApp.ActiveDocument; return d == null ? null : d.FileName; }
            catch { return null; }
        }

        /// <summary>Loads the annotations of the open model (once per model).</summary>
        public static void EnsureLoaded()
        {
            string model = CurrentModel();
            if (model == loadedFor) return;
            loadedFor = model;
            Items.Clear();
            SelectedId = -1;
            if (string.IsNullOrEmpty(model)) { Raise(); return; }
            try
            {
                string f = FileFor(model);
                if (File.Exists(f))
                    using (FileStream fs = File.OpenRead(f))
                    {
                        MarkupFile mf = (MarkupFile)new DataContractJsonSerializer(typeof(MarkupFile)).ReadObject(fs);
                        if (mf != null && mf.Items != null) Items.AddRange(mf.Items);
                    }
                Log.Info("markups: " + Items.Count + " for " + Path.GetFileName(model));
            }
            catch (Exception ex) { Log.Error("markups load", ex); }
            Raise();
        }

        public static void Save()
        {
            string model = CurrentModel();
            if (string.IsNullOrEmpty(model)) return;
            try
            {
                MarkupFile mf = new MarkupFile { Model = model, Items = Items.ToList() };
                using (FileStream fs = File.Create(FileFor(model)))
                    new DataContractJsonSerializer(typeof(MarkupFile)).WriteObject(fs, mf);
            }
            catch (Exception ex) { Log.Error("markups save", ex); }
        }
    }
}
