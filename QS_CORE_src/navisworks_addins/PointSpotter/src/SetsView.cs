using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using NavisApp = Autodesk.Navisworks.Api.Application;

namespace PointSpotter
{
    /// <summary>
    /// "Selection sets" tab: every selection / search set of the model in a tick-box tree, with
    /// Select, CSI take-off (one Zone column per set) and DXF export of the ticked sets.
    /// </summary>
    public class SetsView : UserControl
    {
        /// <summary>Set by the panel: locks it while a take-off / slice reads the model.</summary>
        public Action<bool> Busy;
        void SetBusy(bool b) { Action<bool> a = Busy; if (a != null) a(b); }
        readonly TreeView tree;
        readonly Label info;
        readonly Func<Theme> theme;
        readonly ToolTip tips;
        Document watched;
        TextBox search;
        bool ticking;

        public SetsView(Func<Theme> currentTheme, ToolTip toolTip)
        {
            theme = currentTheme;
            tips = toolTip;
            Dock = DockStyle.Fill;
            Padding = new Padding(0);

            tree = new TreeView
            {
                Dock = DockStyle.Fill, CheckBoxes = true, BorderStyle = BorderStyle.None, HideSelection = false,
                ShowLines = true, FullRowSelect = false, ItemHeight = 20
            };
            tree.AfterCheck += OnAfterCheck;
            tree.NodeMouseDoubleClick += delegate(object s, TreeNodeMouseClickEventArgs e) { { Entry en = e.Node.Tag as Entry; if (en != null) SelectInModel(new List<SelectionSet> { en.Set }); } };

            FlowLayoutPanel top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 2, 4, 2), WrapContents = true };
            top.Controls.Add(new Label { Text = "Search", AutoSize = true, Margin = new Padding(3, 8, 2, 0) });
            search = new TextBox { Width = 170, Margin = new Padding(3, 5, 6, 3) };
            search.TextChanged += delegate { BuildTree(); };
            if (tips != null) tips.SetToolTip(search, "Filter the sets: every word must appear in the set name or its folder (e.g. 'ar walls', 'ME duct')");
            top.Controls.Add(search);
            Button clr = Btn("×", "Clear the search", delegate { search.Text = ""; }, null);
            clr.AutoSize = false;
            clr.Size = new Size(26, 25);
            clr.Padding = new Padding(0);
            clr.Margin = new Padding(0, 4, 8, 3);
            top.Controls.Add(clr);
            top.Controls.Add(Btn("Refresh", "Reload the selection sets of the model", delegate { Reload(); }, null));
            top.Controls.Add(Btn("Tick all", "Tick every set", delegate { TickAll(true); }, null));
            top.Controls.Add(Btn("Untick all", "Clear the ticks", delegate { TickAll(false); }, null));
            top.Controls.Add(Btn("Select in model", "Select the elements of the ticked sets in Navisworks (double-click a set = select it alone)",
                delegate { SelectInModel(Ticked()); }, null));

            FlowLayoutPanel bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(4, 4, 4, 2), WrapContents = true };
            bottom.Controls.Add(Btn("Quantities (CSI take-off)", "Itemized CSI take-off of the ticked sets: one Zone value per set, export to Excel from the result window",
                delegate { RunTakeoff(); }, "primary"));
            bottom.Controls.Add(Btn("Divide / slice…", "Divide the ticked sets into parts (floors, imported zones, plan bays or height bands) for a precise take-off: " +
                "elements crossing a boundary are cut by their real geometry and each part gets its share. Optionally one selection set per part",
                delegate { RunSlice(); }, "primary"));
            bottom.Controls.Add(Btn("Export DXF", "Write the ticked sets' geometry to one DXF (layers per set, CSI section or category) at the reported (shared) coordinates",
                delegate { RunDxf(); }, null));
            bottom.Controls.Add(Btn("CSI catalog…", "Edit the resource catalog", delegate { TakeoffForm.OpenCatalog(); }, null));

            info = new Label { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8, 4, 8, 2) };

            Panel treeHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 2, 8, 2) };
            treeHost.Controls.Add(tree);
            Controls.Add(treeHost);
            Controls.Add(top);
            Controls.Add(info);
            Controls.Add(bottom);

            VisibleChanged += delegate { if (Visible) Reload(); };
        }

        Button Btn(string text, string tip, EventHandler click, string role)
        {
            Button b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, Margin = new Padding(3), Padding = new Padding(6, 1, 6, 1), Cursor = Cursors.Hand, Tag = role };
            b.Click += click;
            if (tips != null) tips.SetToolTip(b, tip);
            return b;
        }

        public void ApplyTheme(Theme t)
        {
            if (t == null) return;
            tree.BackColor = t.Surface;
            tree.ForeColor = t.Text;
            tree.LineColor = t.Border;
            info.ForeColor = t.Muted;
        }

        // ------------------------------------------------------------------ tree

        /// <summary>One selection set of the model (path = folders / name, kept while the search changes).</summary>
        class Entry { public string Path, Folder, Name; public SelectionSet Set; }
        readonly List<Entry> entries = new List<Entry>();
        readonly HashSet<string> ticked = new HashSet<string>();

        public void Reload()
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc != watched)
            {
                try { if (watched != null) watched.SelectionSets.Changed -= OnSetsChanged; } catch { }
                watched = doc;
                try { if (doc != null) doc.SelectionSets.Changed += OnSetsChanged; } catch { }
            }
            entries.Clear();
            if (doc != null)
            {
                try { Collect(doc.SelectionSets.RootItem.Children, ""); }
                catch (Exception ex) { Log.Error("sets tree", ex); }
            }
            ticked.IntersectWith(entries.Select(e => e.Path));
            BuildTree();
        }

        void Collect(SavedItemCollection items, string folder)
        {
            foreach (SavedItem si in items)
            {
                if (si is GroupItem) Collect(((GroupItem)si).Children, folder.Length == 0 ? si.DisplayName : folder + " / " + si.DisplayName);
                else if (si is SelectionSet)
                    entries.Add(new Entry { Folder = folder, Name = si.DisplayName, Set = (SelectionSet)si, Path = folder + " / " + si.DisplayName });
            }
        }

        /// <summary>Search: every word must appear in the set name or its folder path (case-insensitive).</summary>
        bool Matches(Entry e)
        {
            string q = search == null ? "" : search.Text.Trim();
            if (q.Length == 0) return true;
            string hay = (e.Folder + " " + e.Name).ToLowerInvariant();
            return q.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).All(w => hay.Contains(w));
        }

        void BuildTree()
        {
            tree.BeginUpdate();
            tree.Nodes.Clear();
            ticking = true;
            Dictionary<string, TreeNode> folders = new Dictionary<string, TreeNode>();
            foreach (Entry e in entries)
            {
                if (!Matches(e)) continue;
                TreeNodeCollection parent = tree.Nodes;
                if (e.Folder.Length > 0)
                {
                    string acc = "";
                    foreach (string part in e.Folder.Split(new[] { " / " }, StringSplitOptions.None))
                    {
                        acc = acc.Length == 0 ? part : acc + " / " + part;
                        TreeNode f;
                        if (!folders.TryGetValue(acc, out f))
                        {
                            f = parent.Add("[" + part + "]");   // folder (a bold NodeFont would clip the text)
                            folders[acc] = f;
                        }
                        parent = f.Nodes;
                    }
                }
                TreeNode t = parent.Add(e.Name + (e.Set.HasSearch ? "   (search)" : ""));
                t.Tag = e;
                t.Checked = ticked.Contains(e.Path);
            }
            // a folder shows ticked when all its visible sets are
            foreach (TreeNode f in folders.Values) f.Checked = AllNodes(f.Nodes).Where(n => n.Tag is Entry).All(n => n.Checked);
            ticking = false;
            tree.ExpandAll();
            tree.EndUpdate();
            if (tree.Nodes.Count > 0) tree.Nodes[0].EnsureVisible();
            UpdateInfo();
        }

        void OnSetsChanged(object sender, EventArgs e)
        {
            // a batch run adds many sets: the list is rebuilt once at the end, not after each set
            if (!Visible || ZoneSelector.Batch) return;
            if (InvokeRequired) BeginInvoke(new Action(Reload)); else Reload();
        }

        static IEnumerable<TreeNode> AllNodes(TreeNodeCollection nodes)
        {
            foreach (TreeNode n in nodes)
            {
                yield return n;
                foreach (TreeNode c in AllNodes(n.Nodes)) yield return c;
            }
        }

        void OnAfterCheck(object sender, TreeViewEventArgs e)
        {
            if (ticking) return;
            ticking = true;
            foreach (TreeNode c in AllNodes(e.Node.Nodes)) c.Checked = e.Node.Checked;   // a folder ticks its (visible) sets
            ticking = false;
            foreach (TreeNode n in AllNodes(tree.Nodes))
            {
                Entry en = n.Tag as Entry;
                if (en == null) continue;
                if (n.Checked) ticked.Add(en.Path); else ticked.Remove(en.Path);
            }
            UpdateInfo();
        }

        /// <summary>Ticks / unticks the sets that match the search.</summary>
        void TickAll(bool on)
        {
            foreach (Entry e in entries.Where(Matches)) { if (on) ticked.Add(e.Path); else ticked.Remove(e.Path); }
            BuildTree();
        }

        List<SelectionSet> Ticked()
        {
            return entries.Where(e => ticked.Contains(e.Path)).Select(e => e.Set).ToList();
        }

        void UpdateInfo()
        {
            int shown = entries.Count(Matches);
            info.Text = entries.Count == 0 ? "No selection sets in this model (Navisworks: Home > Sets > Manage Sets)."
                      : (shown < entries.Count ? shown + " of " : "") + entries.Count + " sets  ·  " + ticked.Count + " ticked  ·  double-click a set to select it";
        }

        // ------------------------------------------------------------------ actions

        static List<ModelItem> ItemsOf(Document doc, SelectionSet s)
        {
            ModelItemCollection c = s.GetSelectedItems(doc);
            return c == null ? new List<ModelItem>() : c.ToList();
        }

        void SelectInModel(List<SelectionSet> sets)
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null || sets == null) return;
            sets = sets.Where(s => s != null).ToList();
            if (sets.Count == 0) { Hint(); return; }
            ModelItemCollection all = new ModelItemCollection();
            foreach (SelectionSet s in sets) all.AddRange(ItemsOf(doc, s));
            doc.CurrentSelection.CopyFrom(all);
            info.Text = all.Count + " items selected from " + sets.Count + " set(s)";
        }

        void Hint()
        {
            MessageBox.Show("Tick one or more selection sets first (ticking a folder ticks all its sets).", "Selection sets",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        /// <summary>CSI take-off of every ticked set; the set name is the Zone of its rows.</summary>
        TakeoffResult Collect(string what)
        {
            Document doc = NavisApp.ActiveDocument;
            List<SelectionSet> sets = Ticked();
            if (doc == null) return null;
            if (sets.Count == 0) { Hint(); return null; }

            string model = string.IsNullOrEmpty(doc.FileName) ? "" : Path.GetFileName(doc.FileName);
            TakeoffResult all = new TakeoffResult { Zone = sets.Count == 1 ? sets[0].DisplayName : sets.Count + " selection sets", Model = model };
            List<TakeoffResult> parts = new List<TakeoffResult>();
            System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
            System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
            Takeoff.BeginBatch();
            SetBusy(true);
            try
            {
                int k = 0;
                foreach (SelectionSet s in sets)
                {
                    k++;
                    info.Text = what + ": set " + k + " / " + sets.Count + "  ·  " + s.DisplayName;
                    System.Windows.Forms.Application.DoEvents();
                    List<ModelItem> owners = ZoneSelector.Owners(ItemsOf(doc, s));
                    if (owners.Count == 0) continue;
                    TakeoffResult r = Takeoff.Run(s.DisplayName, model, owners);
                    foreach (ElementInfo e in r.Elements) { e.Group = s.DisplayName; e.SetName = s.DisplayName; e.ZoneName = s.DisplayName; }
                    parts.Add(r);
                }
                // one list in CSI order, set by set inside each section
                all = Takeoff.Merge(all.Zone, model, parts);
                all.SetName = sets.Count == 1 ? sets[0].DisplayName : null;
                Log.Info(what + ": " + sets.Count + " sets, " + all.Elements.Count + " elements, " + all.Items.Count + " items");
            }
            finally
            {
                Takeoff.EndBatch();
                SetBusy(false);
                System.Windows.Forms.Cursor.Current = old;
                UpdateInfo();
            }
            if (all.Elements.Count == 0)
            {
                MessageBox.Show("The ticked sets contain no model elements.", "Selection sets", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
            return all;
        }

        void RunTakeoff()
        {
            try
            {
                TakeoffResult r = Collect("Take-off");
                if (r != null) new TakeoffForm(r, theme()).Show(FindForm());
            }
            catch (Exception ex)
            {
                Log.Error("sets take-off", ex);
                MessageBox.Show("Take-off failed:\n" + ex.Message, "Selection sets", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>Divide / slice the ticked sets: one take-off part (and selection set) per set / slice.</summary>
        void RunSlice()
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            List<SelectionSet> sets = Ticked();
            if (sets.Count == 0) { Hint(); return; }
            List<LevelBand> levels = LevelBand.FromModel(doc);
            List<ZoneDef> zones = ZoneState.Imported.Where(z => z.Source == null || z.Source.Ticked).ToList();
            SliceDialog d = new SliceDialog(sets.Count, levels.Count, zones.Count, SpotterState.OutputUnitName, theme());
            using (d) { if (d.ShowDialog(FindForm()) != DialogResult.OK) return; }
            System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
            System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
            try
            {
                List<KeyValuePair<string, List<ModelItem>>> data = new List<KeyValuePair<string, List<ModelItem>>>();
                foreach (SelectionSet s in sets)
                {
                    List<ModelItem> owners = ZoneSelector.Owners(ItemsOf(doc, s));
                    if (owners.Count > 0) data.Add(new KeyValuePair<string, List<ModelItem>>(s.DisplayName, owners));
                }
                if (data.Count == 0) { MessageBox.Show("The ticked sets contain no model elements.", "Divide / slice"); return; }
                const int max = 2000;
                List<Slice> slices = null;
                V3 mn, mx;
                switch (d.Mode)
                {
                    case Slicer.By.Floors: slices = Slicer.Floors(levels); break;
                    case Slicer.By.Zones: slices = Slicer.Zones(zones); break;
                    case Slicer.By.Grid:
                        if (!Slicer.ReportedBox(data.SelectMany(kv => kv.Value), out mn, out mx)) return;
                        slices = Slicer.Grid(mn, mx, d.Dx, d.Dy, max);
                        break;
                    default:
                        if (!Slicer.ReportedBox(data.SelectMany(kv => kv.Value), out mn, out mx)) return;
                        slices = Slicer.Height(mn.Z, mx.Z, d.Dz, max);
                        break;
                }
                if (slices != null && d.AlsoFloors && (d.Mode == Slicer.By.Zones || d.Mode == Slicer.By.Grid))
                {
                    slices = Slicer.Cross(slices, Slicer.Floors(levels));
                    if (slices.Count > max) slices = null;
                }
                if (slices == null) { MessageBox.Show("That makes more than " + max + " parts. Use bigger bays / bands.", "Divide / slice"); return; }
                if (slices.Count == 0) { MessageBox.Show("Nothing to divide by.", "Divide / slice"); return; }
                Log.Info("slice: " + data.Count + " sets by " + d.Mode + (d.AlsoFloors ? " x floors" : "") + ", " + slices.Count + " parts, precise " + d.Precise);
                int made;
                TakeoffResult r;
                Takeoff.BeginBatch();
                SetBusy(true);
                try { r = Slicer.Run(doc, data, slices, d.Precise, d.MakeSets, delegate(string m) { info.Text = m; }, out made); }
                finally { Takeoff.EndBatch(); SetBusy(false); Reload(); }
                if (r == null || r.Elements.Count == 0) { MessageBox.Show("No elements in the parts.", "Divide / slice"); return; }
                r.SetName = null;
                Log.Info("slice done: " + r.Elements.Count + " element rows, " + r.Items.Count + " items, " + made + " sets");
                if (made > 0) info.Text = made + " selection sets created in folder " + Slicer.Folder;
                new TakeoffForm(r, theme()).Show(FindForm());
            }
            catch (Exception ex)
            {
                Log.Error("slice", ex);
                MessageBox.Show("Divide / slice failed:\n" + ex.Message + "\n\nDetails: " + Log.FilePath, "Divide / slice", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                System.Windows.Forms.Cursor.Current = old;
            }
        }

        void RunDxf()
        {
            try
            {
                TakeoffResult r = Collect("DXF");
                if (r != null) TakeoffForm.ExportDxf(FindForm(), r, theme());
            }
            catch (Exception ex)
            {
                Log.Error("sets dxf", ex);
                MessageBox.Show("Export failed:\n" + ex.Message, "Selection sets", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
