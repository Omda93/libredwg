using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using NavisApp = Autodesk.Navisworks.Api.Application;

namespace PointSpotter
{
    /// <summary>
    /// "Quick Find" tab: select elements by several property criteria (tab / property / condition / value, AND / OR),
    /// check what got selected (counts per category and type, untick what is not wanted), then save it as a selection set
    /// (a live search set that follows the model, or a fixed list of elements).
    /// </summary>
    public class QuickFindView : UserControl
    {
        /// <summary>Set by the panel: locks it while a take-off reads the model.</summary>
        public Action<bool> Busy;
        void SetBusy(bool b) { Action<bool> a = Busy; if (a != null) a(b); }
        public const string Folder = "ZZ_QuickFind";
        static readonly string[] Conditions = { "=", "≠", "contains", "does not contain", "starts with", "wildcard (* ?)", ">", "≥", "<", "≤", "is defined", "is not defined" };

        readonly Func<Theme> theme;
        readonly ToolTip tips;
        readonly FlowLayoutPanel rowsHost;
        readonly List<Crit> rows = new List<Crit>();
        readonly ComboBox cmbScope;
        readonly CheckBox cbHidden, cbTop, cbLive;
        readonly Label status, checkInfo;
        readonly DataGridView grid;
        readonly TextBox txtName;
        Search lastSearch;              // the search behind the current selection (live set)
        bool selectionFromSearch;       // false once the selection was trimmed by hand

        /// <summary>Properties found in the model: tab -> property -> sample property + values seen.</summary>
        class PropInfo { public DataProperty Sample; public SortedSet<string> Values = new SortedSet<string>(StringComparer.OrdinalIgnoreCase); public bool Numeric; }
        readonly SortedDictionary<string, SortedDictionary<string, PropInfo>> catalog =
            new SortedDictionary<string, SortedDictionary<string, PropInfo>>(StringComparer.OrdinalIgnoreCase);
        string catalogKey;

        class Crit
        {
            public FlowLayoutPanel Row;
            public ComboBox Join, Cat, Prop, Cond, Value;
        }

        public QuickFindView(Func<Theme> currentTheme, ToolTip toolTip)
        {
            theme = currentTheme;
            tips = toolTip;
            Dock = DockStyle.Fill;

            // ---- criteria
            FlowLayoutPanel top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(6, 4, 6, 2) };
            // Advanced search: one word in every property of every element, then tick what to keep
            Button adv = Btn("ADVANCED SEARCH  ›  a word in ANY property (category, material, type, description…)",
                             "Search one word in every property tab / property / value of the elements; the results are grouped by where the word was found - tick what you need",
                             delegate { RunAdvanced(); }, "primary");
            adv.AutoSize = false; adv.Height = 34; adv.Width = 640; adv.Font = new Font("Segoe UI Semibold", 9.5f); adv.TextAlign = ContentAlignment.MiddleLeft;
            adv.Margin = new Padding(3, 2, 3, 6);
            top.Controls.Add(adv);
            top.Resize += delegate { adv.Width = Math.Max(240, top.ClientSize.Width - top.Padding.Horizontal - 8); };
            top.Controls.Add(new Label { Text = "1. Find elements by their properties", AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(3, 2, 3, 2) });
            FlowLayoutPanel heads = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 0) };
            foreach (var h in new[] { new { T = "Join", W = 58 }, new { T = "Property tab", W = 115 }, new { T = "Property", W = 140 }, new { T = "Condition", W = 92 }, new { T = "Value", W = 150 } })
                heads.Controls.Add(new Label { Text = h.T, AutoSize = false, Width = h.W, Height = 16, Margin = new Padding(2, 0, 2, 0), Font = new Font("Segoe UI Semibold", 8.5f) });
            top.Controls.Add(heads);
            rowsHost = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            top.Controls.Add(rowsHost);
            FlowLayoutPanel rowBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            rowBtns.Controls.Add(Btn("+ Add criterion", "Add a condition (AND / OR with the ones above)", delegate { AddRow(); }, null));
            rowBtns.Controls.Add(Btn("Clear", "Remove every condition", delegate { ClearRows(); }, null));
            rowBtns.Controls.Add(Btn("Load properties", "Read the property names and values from the current selection (or a sample of the model when nothing is selected)",
                delegate { LoadCatalog(true); }, null));
            top.Controls.Add(rowBtns);
            FlowLayoutPanel opts = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            opts.Controls.Add(new Label { Text = "Search in", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
            cmbScope = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, Margin = new Padding(3, 4, 8, 3) };
            cmbScope.Items.AddRange(new object[] { "Whole model", "Current selection" });
            cmbScope.SelectedIndex = 0;
            opts.Controls.Add(cmbScope);
            cbTop = new CheckBox { Text = "Elements only (not their parts)", Checked = true, AutoSize = true, Margin = new Padding(3, 6, 8, 0) };
            cbHidden = new CheckBox { Text = "Include hidden", AutoSize = true, Margin = new Padding(3, 6, 8, 0) };
            if (tips != null)
            {
                tips.SetToolTip(cbTop, "On: stop at the first item that matches (a Revit element, not each of its geometry pieces)");
                tips.SetToolTip(cbHidden, "Also find elements hidden in Navisworks");
            }
            opts.Controls.Add(cbTop);
            opts.Controls.Add(cbHidden);
            top.Controls.Add(opts);
            FlowLayoutPanel go = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 2, 0, 0) };
            Button sel = Btn("Select", "Run the search and select the elements found in Navisworks", delegate { RunSelect(); }, "primary");
            sel.Font = new Font("Segoe UI Semibold", 9.5f);
            go.Controls.Add(sel);
            status = new Label { AutoSize = true, Margin = new Padding(8, 8, 3, 0), Text = "Set the conditions, then Select." };
            go.Controls.Add(status);
            top.Controls.Add(go);

            // ---- check selection
            FlowLayoutPanel chkBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(6, 6, 6, 0) };
            chkBar.Controls.Add(new Label { Text = "2. Check the selection", AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(3, 7, 8, 0) });
            chkBar.Controls.Add(Btn("Check selection", "List what is selected now in Navisworks: count per category and type", delegate { CheckSelection(); }, null));
            chkBar.Controls.Add(Btn("Keep ticked only", "Select only the ticked rows (untick what you do not want)", delegate { KeepTicked(); }, null));
            chkBar.Controls.Add(Btn("Tick all", "Tick every row", delegate { TickAll(true); }, null));
            chkBar.Controls.Add(Btn("Untick all", "Untick every row", delegate { TickAll(false); }, null));
            checkInfo = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10, 2, 8, 2) };

            grid = new DataGridView
            {
                Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BorderStyle = BorderStyle.None,
                EnableHeadersVisualStyles = false, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal
            };
            grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Keep", FillWeight = 30 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Category", FillWeight = 110, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Family / Type", FillWeight = 170, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Level", FillWeight = 90, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Elements", FillWeight = 50, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Model", FillWeight = 90, ReadOnly = true });
            grid.CurrentCellDirtyStateChanged += delegate { if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            grid.CellDoubleClick += delegate(object s, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0) SelectRows(new[] { grid.Rows[e.RowIndex] }); };
            if (tips != null) tips.SetToolTip(grid, "Double-click a row = select only those elements · untick rows, then Keep ticked only");
            Panel gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 2, 8, 2) };
            gridHost.Controls.Add(grid);

            // ---- save (bottom corner)
            TableLayoutPanel bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 2, Padding = new Padding(6, 4, 6, 4) };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            FlowLayoutPanel nameRow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0), Dock = DockStyle.Fill };
            nameRow.Controls.Add(new Label { Text = "3. Set name", AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(3, 7, 3, 0) });
            txtName = new TextBox { Width = 200, Margin = new Padding(3, 4, 8, 3) };
            nameRow.Controls.Add(txtName);
            cbLive = new CheckBox { Text = "Live (search set: follows the model)", Checked = true, AutoSize = true, Margin = new Padding(3, 6, 3, 0) };
            if (tips != null) tips.SetToolTip(cbLive, "On: the set keeps the conditions and finds the elements again when the model changes. Off (or after Keep ticked only): a fixed list of the selected elements");
            nameRow.Controls.Add(cbLive);
            Button save = Btn("Save selection set", "Create (or update) the selection set in folder " + Folder + " from the current selection", delegate { SaveSet(); }, "primary");
            save.Font = new Font("Segoe UI Semibold", 9.5f);
            save.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            bottom.Controls.Add(nameRow, 0, 0);
            bottom.Controls.Add(save, 1, 0);

            // slicers (like Excel's): Category / Level / Model chips + a text filter; the grid, Keep ticked, quantities and save follow them
            slicers = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8, 0, 8, 2) };
            FlowLayoutPanel frow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            frow.Controls.Add(new Label { Text = "Slicers", AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(3, 7, 8, 0) });
            frow.Controls.Add(new Label { Text = "Filter", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
            txtFilter = new TextBox { Width = 190, Margin = new Padding(3, 4, 6, 3) };
            txtFilter.TextChanged += delegate { ApplySlicers(); };
            if (tips != null) tips.SetToolTip(txtFilter, "Show only the rows whose category / family : type / level / model contains this text (capitals ignored; * and ? as wildcards)");
            frow.Controls.Add(txtFilter);
            frow.Controls.Add(Btn("Reset slicers", "Show every row again", delegate { ResetSlicers(); }, null));
            Button qty = Btn("Quantities (CSI) → Excel", "CSI take-off of the rows in view and ticked (after the slicers): the take-off window opens, Export Excel from there", delegate { RunQuantities(); }, "primary");
            frow.Controls.Add(qty);
            slicers.Controls.Add(frow);
            // chip rows wrap at the panel width (no hidden chips)
            slicers.Resize += delegate { FitChipRows(); };
            catChips = ChipRow("Category");
            levelChips = ChipRow("Level");
            modelChips = ChipRow("Model");

            Controls.Add(gridHost);
            Controls.Add(slicers);
            Controls.Add(checkInfo);
            Controls.Add(chkBar);
            Controls.Add(top);
            Controls.Add(bottom);

            AddRow();
            VisibleChanged += delegate { if (Visible) LoadCatalog(false); };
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
            grid.BackgroundColor = t.Surface;
            grid.GridColor = t.Border;
            grid.DefaultCellStyle.BackColor = t.Surface;
            grid.DefaultCellStyle.ForeColor = t.Text;
            grid.DefaultCellStyle.SelectionBackColor = t.Surface2;
            grid.DefaultCellStyle.SelectionForeColor = t.Text;
            grid.ColumnHeadersDefaultCellStyle.BackColor = t.HeaderBg;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = t.HeaderText;
            status.ForeColor = t.Muted;
            checkInfo.ForeColor = t.Muted;
            foreach (Crit c in rows) foreach (ComboBox cb in new[] { c.Join, c.Cat, c.Prop, c.Cond, c.Value }) { cb.BackColor = t.Surface; cb.ForeColor = t.Text; }
        }

        // ------------------------------------------------------------------ criteria rows

        void AddRow()
        {
            Crit c = new Crit();
            c.Row = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 1, 0, 1) };
            c.Join = Combo(58, false, "AND", "OR");
            c.Join.SelectedIndex = 0;
            c.Cat = Combo(115, true);
            c.Prop = Combo(140, true);
            c.Cond = Combo(92, false, Conditions);
            c.Cond.SelectedIndex = 0;
            c.Value = Combo(150, true);
            if (tips != null)
            {
                tips.SetToolTip(c.Join, "AND = must match this too · OR = or match from here on (a new group)");
                tips.SetToolTip(c.Cat, "Property tab (Element, Item, Identity Data…)");
                tips.SetToolTip(c.Value, "Pick a value found in the model or type one (* and ? work with 'wildcard' and '=')");
            }
            foreach (string k in catalog.Keys) c.Cat.Items.Add(k);
            c.Cat.SelectedIndexChanged += delegate { FillProps(c); };
            c.Prop.SelectedIndexChanged += delegate { FillValues(c); };
            // typed names (any tab / property, even one not in the lists): the lists follow when the name is known
            c.Cat.Leave += delegate { FillProps(c); };
            c.Prop.Leave += delegate { FillValues(c); };
            c.Cond.SelectedIndexChanged += delegate { c.Value.Enabled = !((string)c.Cond.SelectedItem ?? "").StartsWith("is "); };
            Button del = Btn("×", "Remove this condition", delegate { RemoveRow(c); }, null);
            del.AutoSize = false; del.Size = new Size(26, 25); del.Padding = new Padding(0);
            foreach (Control x in new Control[] { c.Join, c.Cat, c.Prop, c.Cond, c.Value, del }) c.Row.Controls.Add(x);
            rows.Add(c);
            rowsHost.Controls.Add(c.Row);
            FixFirst();
            if (c.Cat.Items.Contains("Element")) c.Cat.SelectedItem = "Element";
            Theme t = theme != null ? theme() : null;
            if (t != null) ApplyTheme(t);
        }

        ComboBox Combo(int width, bool editable, params string[] items)
        {
            ComboBox cb = new ComboBox { Width = width, DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList, Margin = new Padding(2, 3, 2, 3),
                                         DropDownWidth = Math.Max(width, 240), MaxDropDownItems = 25 };
            if (editable) { cb.AutoCompleteMode = AutoCompleteMode.SuggestAppend; cb.AutoCompleteSource = AutoCompleteSource.ListItems; }
            cb.Items.AddRange(items);
            return cb;
        }

        void RemoveRow(Crit c)
        {
            rows.Remove(c);
            rowsHost.Controls.Remove(c.Row);
            if (rows.Count == 0) AddRow();
            FixFirst();
        }

        /// <summary>The first condition has no AND / OR: its box says Where.</summary>
        void FixFirst()
        {
            for (int i = 0; i < rows.Count; i++)
            {
                ComboBox j = rows[i].Join;
                bool first = i == 0;
                if (first && !(j.Items.Count == 1 && (string)j.Items[0] == "Where")) { j.Items.Clear(); j.Items.Add("Where"); j.SelectedIndex = 0; }
                else if (!first && j.Items.Count == 1) { j.Items.Clear(); j.Items.AddRange(new object[] { "AND", "OR" }); j.SelectedIndex = 0; }
                j.Enabled = !first;
            }
        }

        void ClearRows()
        {
            foreach (Crit c in rows.ToList()) rowsHost.Controls.Remove(c.Row);
            rows.Clear();
            AddRow();
        }

        void FillProps(Crit c)
        {
            c.Prop.Items.Clear();
            SortedDictionary<string, PropInfo> props;
            string cat = c.Cat.Text.Trim(), keep = c.Prop.Text;
            if (cat.Length > 0 && catalog.TryGetValue(cat, out props)) foreach (string p in props.Keys) c.Prop.Items.Add(p);
            if (keep.Length > 0 && c.Prop.Items.Cast<string>().Any(x => string.Equals(x, keep, StringComparison.OrdinalIgnoreCase))) c.Prop.Text = keep;
            else if (c.Prop.Items.Count > 0) c.Prop.SelectedIndex = c.Prop.Items.IndexOf("Category") >= 0 ? c.Prop.Items.IndexOf("Category") : 0;
            else c.Prop.Text = keep;
        }

        void FillValues(Crit c)
        {
            string keep = c.Value.Text;
            c.Value.Items.Clear();
            PropInfo pi = Info(c);
            if (pi != null) foreach (string v in pi.Values) c.Value.Items.Add(v);
            c.Value.Text = keep;
        }

        PropInfo Info(Crit c)
        {
            SortedDictionary<string, PropInfo> props;
            PropInfo pi;
            string cat = c.Cat.Text.Trim(), prop = c.Prop.Text.Trim();
            return cat.Length > 0 && prop.Length > 0 && catalog.TryGetValue(cat, out props) && props.TryGetValue(prop, out pi) ? pi : null;
        }

        // ------------------------------------------------------------------ property catalog

        /// <summary>Property tabs, names and values: from the current selection, else a sample of the model's elements.</summary>
        void LoadCatalog(bool force)
        {
            Document doc = null;
            try { doc = NavisApp.ActiveDocument; } catch { }
            if (doc == null) return;
            string key = (doc.FileName ?? "") + "|" + doc.Models.Count;
            if (!force && key == catalogKey && catalog.Count > 0) return;
            System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
            System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
            try
            {
                List<ModelItem> sample = new List<ModelItem>();
                bool fromSel = false;
                try
                {
                    if (!doc.CurrentSelection.IsEmpty)
                    {
                        sample.AddRange(doc.CurrentSelection.SelectedItems.Take(3000));
                        fromSel = true;
                    }
                }
                catch { }
                if (sample.Count == 0)
                {
                    // elements spread over the models: the first ones of each model
                    foreach (Model m in doc.Models)
                    {
                        if (m.RootItem == null) continue;
                        Search s = new Search();
                        s.Selection.CopyFrom(new ModelItem[] { m.RootItem });
                        s.Locations = SearchLocations.DescendantsAndSelf;
                        s.PruneBelowMatch = true;
                        s.SearchConditions.Add(SearchCondition.HasCategoryByDisplayName("Element"));
                        int n = 0;
                        // every Nth element over the whole model (not only the first ones): more categories, levels and types seen
                        int per = Math.Max(600, 8000 / Math.Max(1, doc.Models.Count)), seen = 0, step = 1;
                        foreach (ModelItem it in s.FindIncremental(doc, false))
                        {
                            if (seen++ % step != 0) continue;
                            sample.Add(it);
                            if (++n >= per) { if (step >= 64) break; step *= 2; n = per / 2; }
                        }
                        if (n == 0)
                            foreach (ModelItem it in m.RootItem.Descendants) { if (it.HasGeometry) { sample.Add(it); if (++n >= 300) break; } }
                    }
                }
                catalog.Clear();
                int k = 0;
                foreach (ModelItem it in sample)
                {
                    if (++k % 200 == 0) { status.Text = "Reading properties… " + k + " / " + sample.Count; System.Windows.Forms.Application.DoEvents(); }
                    foreach (PropertyCategory pc in SafeCategories(it))
                    {
                        string cn = pc.DisplayName;
                        if (string.IsNullOrEmpty(cn)) continue;
                        SortedDictionary<string, PropInfo> props;
                        if (!catalog.TryGetValue(cn, out props)) catalog[cn] = props = new SortedDictionary<string, PropInfo>(StringComparer.OrdinalIgnoreCase);
                        foreach (DataProperty dp in pc.Properties)
                        {
                            string pn = dp.DisplayName;
                            if (string.IsNullOrEmpty(pn)) continue;
                            PropInfo pi;
                            if (!props.TryGetValue(pn, out pi)) props[pn] = pi = new PropInfo { Sample = dp };
                            if (pi.Values.Count >= 400) continue;
                            VariantData v = dp.Value;
                            if (v == null || v.IsNone) continue;
                            if (v.IsAnyDouble || v.IsInt32) pi.Numeric = true;
                            string t = Text(v);
                            if (!string.IsNullOrEmpty(t) && t.Length <= 120) pi.Values.Add(t.Trim());
                        }
                    }
                }
                catalogKey = key;
                foreach (Crit c in rows)
                {
                    string cat = c.Cat.Text.Trim(), prop = c.Prop.Text.Trim();
                    c.Cat.Items.Clear();
                    foreach (string ck in catalog.Keys) c.Cat.Items.Add(ck);
                    if (cat.Length > 0) c.Cat.Text = cat;
                    else if (c.Cat.Items.Contains("Element")) c.Cat.SelectedItem = "Element";
                    FillProps(c);
                    if (prop.Length > 0) c.Prop.Text = prop;
                    FillValues(c);
                }
                status.Text = catalog.Count + " property tabs, " + catalog.Values.Sum(p => p.Count) + " properties read from " + sample.Count +
                              (fromSel ? " selected items." : " elements of the model (select some first for their own properties).");
                Log.Info("quick find: " + status.Text);
            }
            catch (Exception ex) { Log.Error("quick find properties", ex); status.Text = "Could not read the properties: " + ex.Message; }
            finally { System.Windows.Forms.Cursor.Current = old; }
        }

        // ------------------------------------------------------------------ search

        /// <summary>The search from the rows: AND inside a group, OR starts a new group. Null with a message when a row is incomplete.</summary>
        Search BuildSearch(Document doc, out string error)
        {
            error = null;
            Search s = new Search();
            if (cmbScope.SelectedIndex == 1)
            {
                if (doc.CurrentSelection.IsEmpty) { error = "Nothing is selected: choose 'Whole model' or select something first."; return null; }
                s.Selection.CopyFrom(doc.CurrentSelection.SelectedItems);
            }
            else s.Selection.SelectAll();
            s.Locations = SearchLocations.DescendantsAndSelf;
            s.PruneBelowMatch = cbTop.Checked;
            int used = 0;
            foreach (Crit c in rows)
            {
                string cat = c.Cat.Text.Trim(), prop = c.Prop.Text.Trim(), cond = c.Cond.SelectedItem as string ?? "=";
                string val = (c.Value.Text ?? "").Trim();
                if (cat.Length == 0 || prop.Length == 0) { if (rows.Count == 1) { error = "Choose a property tab and a property."; return null; } continue; }
                bool needsValue = !cond.StartsWith("is ");
                if (needsValue && val.Length == 0) { error = "Type or pick a value for " + prop + "."; return null; }
                SearchCondition sc;
                try { sc = Condition(cat, prop, cond, val, Info(c)); }
                catch (Exception ex) { error = prop + ": " + ex.Message; return null; }
                if (sc == null) { error = prop + ": '" + val + "' is not a number."; return null; }
                if (used > 0 && (c.Join.SelectedItem as string) == "OR") sc = sc.StartGroup();
                s.SearchConditions.Add(sc);
                used++;
            }
            if (used == 0) { error = "Add at least one condition."; return null; }
            return s;
        }

        static SearchCondition Condition(string cat, string prop, string cond, string val, PropInfo pi)
        {
            SearchCondition has = SearchCondition.HasPropertyByDisplayName(cat, prop);
            bool wild = val.IndexOfAny(new[] { '*', '?' }) >= 0;
            switch (cond)
            {
                case "is defined": return has;
                case "is not defined": return has.Negate();
                case "contains": return has.DisplayStringContains(val).IgnoreStringValueCase();
                case "does not contain": return has.DisplayStringContains(val).IgnoreStringValueCase().Negate();
                case "starts with": return has.DisplayStringWildcard(val + "*").IgnoreStringValueCase();
                case "wildcard (* ?)": return has.DisplayStringWildcard(val).IgnoreStringValueCase();
                case "=":
                case "≠":
                {
                    SearchCondition eq = wild ? has.DisplayStringWildcard(val).IgnoreStringValueCase()
                                              : has.CompareWith(SearchConditionComparison.Equal, Value(val, pi)).IgnoreStringValueCase();
                    return cond == "=" ? eq : eq.Negate();
                }
                default:
                {
                    VariantData v = Value(val, pi);
                    if (!v.IsAnyDouble && !v.IsInt32)
                    {
                        double d;
                        if (!double.TryParse(val.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return null;
                        v = VariantData.FromDouble(d);
                    }
                    SearchConditionComparison cmp = cond == ">" ? SearchConditionComparison.NumericGreaterThan : cond == "≥" ? SearchConditionComparison.NumericGreaterThanOrEqual
                                                  : cond == "<" ? SearchConditionComparison.NumericLessThan : SearchConditionComparison.NumericLessThanOrEqual;
                    return has.CompareWith(cmp, v);
                }
            }
        }

        /// <summary>The typed value in the property's own type (length / area / number / text), from a property seen in the model.</summary>
        static VariantData Value(string val, PropInfo pi)
        {
            if (pi != null && pi.Sample != null)
            {
                try
                {
                    VariantData v = pi.Sample.TryParseCompatibleValue(val);
                    if (v != null && !v.IsNone) return v;
                }
                catch { }
            }
            return VariantData.FromDisplayString(val);
        }

        void RunSelect()
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            string err;
            Search s = BuildSearch(doc, out err);
            if (s == null) { status.Text = err; return; }
            System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
            System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
            try
            {
                DateTime t0 = DateTime.Now;
                ModelItemCollection found = s.FindAll(doc, cbHidden.Checked);
                bool oneByOne = false;
                if (found.Count == 0)
                {
                    // Navisworks compares some value types strictly (identifiers, named values, numbers as text):
                    // read the values and compare them as text, ignoring capitals
                    status.Text = "Nothing found by the fast search: checking the values one by one…";
                    System.Windows.Forms.Application.DoEvents();
                    found = CheckOneByOne(doc);
                    oneByOne = true;
                }
                doc.CurrentSelection.CopyFrom(found);
                lastSearch = oneByOne ? null : s;
                selectionFromSearch = !oneByOne;
                if (oneByOne) cbLive.Checked = false;
                status.Text = found.Count.ToString("#,0") + " elements selected (" + (DateTime.Now - t0).TotalSeconds.ToString("0.0") + " s" +
                              (oneByOne ? ", values checked one by one: the set will be a fixed list" : "") + ").";
                if (txtName.Text.Trim().Length == 0) txtName.Text = SuggestName();
                Log.Info("quick find: " + Describe() + " -> " + found.Count + " items");
                CheckSelection();
            }
            catch (Exception ex) { Log.Error("quick find", ex); status.Text = "Search failed: " + ex.Message; }
            finally { System.Windows.Forms.Cursor.Current = old; }
        }

        /// <summary>Any property value as text (text, identifier, named value, number, yes / no, date).</summary>
        /// <summary>Any property value as text (for the advanced search).</summary>
        public static string TextOf(VariantData v) { return Text(v); }

        /// <summary>Advanced search: the word in any property; the ticked matches become the selection (then Check / slicers / quantities / save).</summary>
        void RunAdvanced()
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            LoadCatalog(false);
            List<AdvProp> props = catalog.SelectMany(c => c.Value.Select(kv => new AdvProp { Tab = c.Key, Prop = kv.Key, Values = kv.Value.Values.ToList() })).ToList();
            using (AdvancedSearchDialog d = new AdvancedSearchDialog(props, cmbScope.SelectedIndex == 1, cbTop.Checked, cbHidden.Checked, theme != null ? theme() : null))
            {
                if (d.ShowDialog(FindForm()) != DialogResult.OK || d.Result == null || d.Result.Count == 0) return;
                doc.CurrentSelection.CopyFrom(d.Result);
                lastSearch = null;
                selectionFromSearch = false;
                cbLive.Checked = false;
                if (txtName.Text.Trim().Length == 0) txtName.Text = d.Word;
                status.Text = "Advanced search '" + d.Word + "': " + d.Result.Count.ToString("#,0") + " elements from " + d.TickedGroups + " ticked matches (saved as a fixed set).";
                Log.Info("quick find advanced: " + status.Text);
                CheckSelection();
            }
        }

        static string Text(VariantData v)
        {
            try
            {
                if (v == null || v.IsNone) return null;
                if (v.IsDisplayString) return v.ToDisplayString();
                if (v.IsIdentifierString) return v.ToIdentifierString();
                if (v.IsNamedConstant) return v.ToNamedConstant().DisplayName;
                if (v.IsBoolean) return v.ToBoolean() ? "Yes" : "No";
                if (v.IsInt32) return v.ToInt32().ToString(CultureInfo.InvariantCulture);
                if (v.IsDateTime) return v.ToDateTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                if (v.IsAnyDouble) return v.ToAnyDouble().ToString("0.####", CultureInfo.InvariantCulture);
                string t = v.ToString();
                int i = t.IndexOf(':');
                return i >= 0 && i < 24 ? t.Substring(i + 1) : t;
            }
            catch { return null; }
        }

        static IEnumerable<PropertyCategory> SafeCategories(ModelItem it)
        {
            try { return it.PropertyCategories.ToList(); }
            catch { return new List<PropertyCategory>(); }
        }

        static string ValueOf(ModelItem it, string cat, string prop)
        {
            try
            {
                foreach (PropertyCategory pc in it.PropertyCategories)
                {
                    if (!string.Equals(pc.DisplayName, cat, StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (DataProperty dp in pc.Properties)
                        if (string.Equals(dp.DisplayName, prop, StringComparison.OrdinalIgnoreCase)) return Text(dp.Value) ?? "";
                }
            }
            catch { }
            return null;   // not defined
        }

        /// <summary>One condition on one element, as text, ignoring capitals (wildcards * ? only with 'wildcard' / '=').</summary>
        static bool Match(string have, string cond, string val)
        {
            if (cond == "is defined") return have != null;
            if (cond == "is not defined") return have == null;
            if (cond == "does not contain") return have == null || have.IndexOf(val, StringComparison.OrdinalIgnoreCase) < 0;
            if (cond == "≠") return have == null || !Same(have, val);
            if (have == null) return false;
            switch (cond)
            {
                case "contains": return have.IndexOf(val, StringComparison.OrdinalIgnoreCase) >= 0;
                case "starts with": return have.StartsWith(val, StringComparison.OrdinalIgnoreCase);
                case "wildcard (* ?)": return Wildcard(have, val);
                case "=": return Same(have, val);
            }
            double a, b;
            if (!Num(have, out a) || !Num(val, out b)) return false;
            return cond == ">" ? a > b : cond == "≥" ? a >= b : cond == "<" ? a < b : a <= b;
        }

        static bool Same(string have, string val)
        {
            if (val.IndexOfAny(new[] { '*', '?' }) >= 0) return Wildcard(have, val);
            double a, b;
            if (Num(have, out a) && Num(val, out b)) return Math.Abs(a - b) < 1e-6;
            return string.Equals(have.Trim(), val.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        static bool Wildcard(string have, string pat)
        {
            string rx = "^" + System.Text.RegularExpressions.Regex.Escape(pat).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return System.Text.RegularExpressions.Regex.IsMatch(have, rx, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        static bool Num(string s, out double d)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(s ?? "", @"-?\d+(?:[.,]\d+)?");
            d = 0;
            return m.Success && double.TryParse(m.Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        }

        /// <summary>
        /// Every candidate (elements in the scope) checked in .NET with the rows: AND inside a group, OR between groups.
        /// Used when the fast search finds nothing (strict value types, capitals).
        /// </summary>
        ModelItemCollection CheckOneByOne(Document doc)
        {
            Search s = new Search();
            if (cmbScope.SelectedIndex == 1) s.Selection.CopyFrom(doc.CurrentSelection.SelectedItems);
            else s.Selection.SelectAll();
            s.Locations = SearchLocations.DescendantsAndSelf;
            s.PruneBelowMatch = cbTop.Checked;
            s.SearchConditions.Add(SearchCondition.HasCategoryByDisplayName(cbTop.Checked ? "Element" : "Item"));
            ModelItemCollection cand = s.FindAll(doc, cbHidden.Checked);
            if (cand.Count == 0 && cbTop.Checked)
            {
                s.SearchConditions.Clear();
                s.SearchConditions.Add(SearchCondition.HasCategoryByDisplayName("Item"));
                cand = s.FindAll(doc, cbHidden.Checked);
            }
            // groups of rows: a new group at every OR
            List<List<Crit>> groups = new List<List<Crit>>();
            foreach (Crit c in rows)
            {
                if (c.Cat.Text.Trim().Length == 0 || c.Prop.Text.Trim().Length == 0) continue;
                if (groups.Count == 0 || (string)c.Join.SelectedItem == "OR") groups.Add(new List<Crit>());
                groups[groups.Count - 1].Add(c);
            }
            ModelItemCollection found = new ModelItemCollection();
            int k = 0;
            foreach (ModelItem it in cand)
            {
                if (++k % 3000 == 0) { status.Text = "Checking the values one by one… " + k.ToString("#,0") + " / " + cand.Count.ToString("#,0"); System.Windows.Forms.Application.DoEvents(); }
                bool any = groups.Any(g => g.All(c => Match(ValueOf(it, c.Cat.Text.Trim(), c.Prop.Text.Trim()), c.Cond.SelectedItem as string ?? "=", (c.Value.Text ?? "").Trim())));
                if (any) found.Add(it);
            }
            Log.Info("quick find (one by one): " + Describe() + " -> " + found.Count + " of " + cand.Count + " candidates");
            return found;
        }

        string Describe()
        {
            List<string> parts = new List<string>();
            foreach (Crit c in rows)
            {
                if (c.Prop.Text.Trim().Length == 0) continue;
                string cond = c.Cond.SelectedItem as string ?? "=";
                parts.Add((parts.Count > 0 ? (string)c.Join.SelectedItem + " " : "") + c.Prop.Text.Trim() + " " + cond + (cond.StartsWith("is ") ? "" : " " + c.Value.Text.Trim()));
            }
            return string.Join(" ", parts);
        }

        string SuggestName()
        {
            List<string> v = rows.Where(c => c.Prop.Text.Trim().Length > 0 && !((string)c.Cond.SelectedItem ?? "").StartsWith("is ") && c.Value.Text.Trim().Length > 0)
                                 .Select(c => c.Value.Text.Trim().Replace("*", "").Replace("?", "")).Take(3).ToList();
            string n = v.Count > 0 ? string.Join(" - ", v) : "Quick find";
            return n.Length > 60 ? n.Substring(0, 60) : n;
        }

        // ------------------------------------------------------------------ check

        class Group { public string Cat, Type, Level, Model; public List<ModelItem> Items = new List<ModelItem>(); }

        FlowLayoutPanel slicers, catChips, levelChips, modelChips;
        TextBox txtFilter;
        // what the slicers hide (kept while the selection is checked again)
        readonly HashSet<string> hideCat = new HashSet<string>(StringComparer.OrdinalIgnoreCase), hideLevel = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                                  hideModel = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool building;

        FlowLayoutPanel ChipRow(string title)
        {
            FlowLayoutPanel row = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 1, 0, 1) };
            row.Tag = title;
            slicers.Controls.Add(row);
            row.Visible = false;
            return row;
        }

        /// <summary>One toggle chip per value with its element count; click = show / hide, right-click = this one only.</summary>
        void FillChips(FlowLayoutPanel row, IEnumerable<KeyValuePair<string, int>> values, HashSet<string> hidden)
        {
            row.SuspendLayout();
            row.Controls.Clear();
            List<KeyValuePair<string, int>> vs = values.ToList();
            row.Visible = vs.Count > 1;
            row.Controls.Add(new Label { Text = (string)row.Tag, AutoSize = false, Width = 64, Height = 22, Margin = new Padding(3, 5, 3, 0), Font = new Font("Segoe UI Semibold", 8.5f) });
            Theme t = theme != null ? theme() : null;
            foreach (KeyValuePair<string, int> v in vs)
            {
                string key = v.Key;
                string label = (key.Length == 0 ? "(none)" : key) + "  " + v.Value.ToString("#,0");
                CheckBox chip = new CheckBox
                {
                    Appearance = Appearance.Button, AutoSize = false, FlatStyle = FlatStyle.Flat, Text = label, TextAlign = ContentAlignment.MiddleCenter,
                    Checked = !hidden.Contains(key), Margin = new Padding(2), Cursor = Cursors.Hand, Tag = key
                };
                Size ts = TextRenderer.MeasureText(label, chip.Font);
                chip.Size = new Size(ts.Width + 18, ts.Height + 8);
                ChipColors(chip, t);
                chip.CheckedChanged += delegate
                {
                    if (building) return;
                    if (chip.Checked) hidden.Remove(key); else hidden.Add(key);
                    ChipColors(chip, theme != null ? theme() : null);
                    ApplySlicers();
                };
                chip.MouseUp += delegate(object o, MouseEventArgs me)
                {
                    if (me.Button != MouseButtons.Right) return;
                    // right-click: this value only
                    building = true;
                    hidden.Clear();
                    foreach (Control c in row.Controls)
                    {
                        CheckBox cb = c as CheckBox;
                        if (cb == null) continue;
                        string k = (string)cb.Tag;
                        cb.Checked = k == key;
                        if (k != key) hidden.Add(k);
                        ChipColors(cb, theme != null ? theme() : null);
                    }
                    building = false;
                    ApplySlicers();
                };
                if (tips != null) tips.SetToolTip(chip, "Click = show / hide · right-click = only this one");
                row.Controls.Add(chip);
            }
            FitChipRows();
            row.ResumeLayout(true);
        }

        static void ChipColors(CheckBox chip, Theme t)
        {
            if (t == null) return;
            chip.BackColor = chip.Checked ? t.Accent : t.Surface;
            chip.ForeColor = chip.Checked ? t.AccentText : t.Muted;
            chip.FlatAppearance.BorderColor = chip.Checked ? t.Accent : t.Border;
            chip.FlatAppearance.CheckedBackColor = t.Accent;
        }

        void FitChipRows()
        {
            int w = Math.Max(200, ClientSize.Width - 24);
            foreach (FlowLayoutPanel r in new[] { catChips, levelChips, modelChips }) if (r != null) r.MaximumSize = new Size(w, 0);
        }

        void ResetSlicers()
        {
            hideCat.Clear(); hideLevel.Clear(); hideModel.Clear();
            building = true;
            txtFilter.Text = "";
            foreach (FlowLayoutPanel row in new[] { catChips, levelChips, modelChips })
                foreach (Control c in row.Controls) { CheckBox cb = c as CheckBox; if (cb != null) { cb.Checked = true; ChipColors(cb, theme != null ? theme() : null); } }
            building = false;
            ApplySlicers();
        }

        bool PassFilter(Group g)
        {
            string f = txtFilter == null ? "" : txtFilter.Text.Trim();
            if (f.Length == 0) return true;
            string hay = g.Cat + " | " + g.Type + " | " + g.Level + " | " + g.Model;
            return f.IndexOfAny(new[] { '*', '?' }) >= 0 ? Wildcard(hay, "*" + f.Trim('*') + "*") : hay.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Rows in view = every slicer lets them through. The counts and the actions use the rows in view that are ticked.</summary>
        void ApplySlicers()
        {
            if (building) return;
            grid.CurrentCell = null;
            int rowsIn = 0, itemsIn = 0, itemsAll = 0;
            foreach (DataGridViewRow r in grid.Rows)
            {
                Group g = r.Tag as Group;
                if (g == null) continue;
                bool on = !hideCat.Contains(g.Cat) && !hideLevel.Contains(g.Level) && !hideModel.Contains(g.Model) && PassFilter(g);
                r.Visible = on;
                itemsAll += g.Items.Count;
                if (on) { rowsIn++; itemsIn += g.Items.Count; }
            }
            if (grid.Rows.Count > 0)
                checkInfo.Text = itemsAll.ToString("#,0") + " items selected · in view after the slicers: " + rowsIn + " rows, " + itemsIn.ToString("#,0") + " items" +
                                 (selectionFromSearch ? "" : " (trimmed by hand)");
        }

        /// <summary>The elements of the rows in view and ticked.</summary>
        List<ModelItem> InView()
        {
            List<ModelItem> l = new List<ModelItem>();
            foreach (DataGridViewRow r in grid.Rows)
                if (r.Visible && r.Cells[0].Value is bool && (bool)r.Cells[0].Value) { Group g = r.Tag as Group; if (g != null) l.AddRange(g.Items); }
            return l;
        }

        bool Filtered()
        {
            return grid.Rows.Cast<DataGridViewRow>().Any(r => !r.Visible || !(r.Cells[0].Value is bool && (bool)r.Cells[0].Value));
        }

        /// <summary>CSI take-off of the rows in view (slicers) and ticked: the take-off window, with Export Excel.</summary>
        void RunQuantities()
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            if (grid.Rows.Count == 0) CheckSelection();
            List<ModelItem> items = InView();
            if (items.Count == 0) { MessageBox.Show("No element in view: run Select (or Check selection) and keep at least one row.", "Quick Find"); return; }
            System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
            System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
            try
            {
                string name = txtName.Text.Trim().Length > 0 ? txtName.Text.Trim() : SuggestName();
                SetBusy(true);
                status.Text = "Reading " + items.Count.ToString("#,0") + " elements for the take-off…";
                System.Windows.Forms.Application.DoEvents();
                string model = string.IsNullOrEmpty(doc.FileName) ? "" : System.IO.Path.GetFileName(doc.FileName);
                TakeoffResult r = Takeoff.Run(name, model, items);
                foreach (ElementInfo e in r.Elements) { e.Group = name; e.ZoneName = name; e.SourceModel = ZoneSelector.ModelOf(e.Item); }
                status.Text = "Take-off of " + items.Count.ToString("#,0") + " elements: " + r.Items.Count + " items. Export Excel from the take-off window.";
                Log.Info("quick find take-off: " + name + ", " + items.Count + " elements, " + r.Items.Count + " items");
                new TakeoffForm(r, theme != null ? theme() : null).Show(FindForm());
            }
            catch (Exception ex) { Log.Error("quick find take-off", ex); MessageBox.Show("Take-off failed: " + ex.Message, "Quick Find"); }
            finally { SetBusy(false); System.Windows.Forms.Cursor.Current = old; }
        }

        void CheckSelection()
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            grid.Rows.Clear();
            List<ModelItem> items;
            try { items = doc.CurrentSelection.SelectedItems.ToList(); }
            catch { items = new List<ModelItem>(); }
            if (items.Count == 0) { checkInfo.Text = "Nothing is selected."; return; }
            System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
            System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
            try
            {
                Dictionary<string, Group> groups = new Dictionary<string, Group>();
                int k = 0;
                foreach (ModelItem it in items)
                {
                    if (++k % 2000 == 0) { checkInfo.Text = "Checking… " + k + " / " + items.Count; System.Windows.Forms.Application.DoEvents(); }
                    string cat = Takeoff.Prop(it, "Element", "Category") ?? it.ClassDisplayName ?? "";
                    string fam = Takeoff.Prop(it, "Element", "Family") ?? "", typ = Takeoff.Prop(it, "Element", "Type") ?? (fam.Length == 0 ? it.DisplayName : "");
                    string ft = fam.Length > 0 && typ.Length > 0 ? fam + " : " + typ : fam + typ;
                    string model = ZoneSelector.ModelOf(it) ?? "";
                    string lvl = Takeoff.LevelName(it) ?? "";
                    string key = cat + "\u0001" + ft + "\u0001" + lvl + "\u0001" + model;
                    Group g;
                    if (!groups.TryGetValue(key, out g)) groups[key] = g = new Group { Cat = cat, Type = ft, Level = lvl, Model = model };
                    g.Items.Add(it);
                }
                foreach (Group g in groups.Values.OrderBy(x => x.Cat).ThenByDescending(x => x.Items.Count))
                {
                    int r = grid.Rows.Add(true, g.Cat, g.Type, g.Level, g.Items.Count, g.Model);
                    grid.Rows[r].Tag = g;
                }
                building = true;
                FillChips(catChips, groups.Values.GroupBy(x => x.Cat).OrderByDescending(x => x.Sum(y => y.Items.Count)).Select(x => new KeyValuePair<string, int>(x.Key, x.Sum(y => y.Items.Count))), hideCat);
                FillChips(levelChips, groups.Values.GroupBy(x => x.Level).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(x => new KeyValuePair<string, int>(x.Key, x.Sum(y => y.Items.Count))), hideLevel);
                FillChips(modelChips, groups.Values.GroupBy(x => x.Model).OrderBy(x => x.Key).Select(x => new KeyValuePair<string, int>(x.Key, x.Sum(y => y.Items.Count))), hideModel);
                building = false;
                checkInfo.Text = items.Count.ToString("#,0") + " items selected · " + groups.Values.Select(g => g.Cat).Distinct().Count() + " categories · " + groups.Count + " types" +
                                 (selectionFromSearch ? "" : " (trimmed by hand)");
                ApplySlicers();
            }
            finally { System.Windows.Forms.Cursor.Current = old; }
        }

        void TickAll(bool on)
        {
            foreach (DataGridViewRow r in grid.Rows) r.Cells[0].Value = on;
        }

        void KeepTicked()
        {
            List<DataGridViewRow> keep = grid.Rows.Cast<DataGridViewRow>().Where(r => r.Visible && r.Cells[0].Value is bool && (bool)r.Cells[0].Value).ToList();
            if (keep.Count == grid.Rows.Count) { checkInfo.Text = "Every row is in view and ticked: nothing to remove."; return; }
            SelectRows(keep);
        }

        void SelectRows(IEnumerable<DataGridViewRow> rs)
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            ModelItemCollection c = new ModelItemCollection();
            foreach (DataGridViewRow r in rs) { Group g = r.Tag as Group; if (g != null) c.AddRange(g.Items); }
            doc.CurrentSelection.CopyFrom(c);
            selectionFromSearch = false;   // a hand-made choice: saved as a fixed list
            cbLive.Checked = false;
            CheckSelection();
        }

        // ------------------------------------------------------------------ save

        void SaveSet()
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            string name = txtName.Text.Trim();
            if (name.Length == 0) { MessageBox.Show("Type a name for the selection set.", "Quick Find"); txtName.Focus(); return; }
            name = name.Replace(ZoneSelector.PathSep, '-');
            bool live = cbLive.Checked && lastSearch != null && selectionFromSearch;
            if (cbLive.Checked && !live && lastSearch == null)
            {
                if (MessageBox.Show("No search was run here, so the set cannot be live. Save the current selection as a fixed set?", "Quick Find",
                                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            }
            string path = Folder + ZoneSelector.PathSep + name;
            string r;
            if (grid.Rows.Count > 0 && Filtered())
            {
                // slicers / unticked rows: the set is what is in view (a fixed list)
                List<ModelItem> inView = InView();
                if (inView.Count == 0) { MessageBox.Show("No element in view.", "Quick Find"); return; }
                r = ZoneSelector.SaveSetPath(doc, path, inView);
                if (r == null) { status.Text = "Could not save the set (see the log)."; return; }
                status.Text = "Saved: " + Folder + " / " + name + " (fixed, " + inView.Count.ToString("#,0") + " items in view after the slicers)";
                Log.Info("quick find: " + status.Text);
                return;
            }
            if (live) r = ZoneSelector.SaveSearchSetPath(doc, path, lastSearch);
            else
            {
                if (doc.CurrentSelection.IsEmpty) { MessageBox.Show("Nothing is selected.", "Quick Find"); return; }
                r = ZoneSelector.SaveSetPath(doc, path, doc.CurrentSelection.SelectedItems.ToList());
            }
            if (r == null) { status.Text = "Could not save the set (see the log)."; return; }
            status.Text = "Saved: " + Folder + " / " + name + (live ? " (live search set)" : " (fixed, " + doc.CurrentSelection.SelectedItems.Count.ToString("#,0") + " items)");
            Log.Info("quick find: " + status.Text + (live ? "  [" + Describe() + "]" : ""));
        }
    }
    /// <summary>A property Quick Find knows, with the values seen in its sample (to pick the properties worth searching).</summary>
    public class AdvProp { public string Tab, Prop; public List<string> Values = new List<string>(); }

    /// <summary>
    /// Advanced search, fast: the word (or a wildcard pattern) is first matched against the values Quick Find has seen, so only the few
    /// properties that can hold it are searched (Deep search = all of them). One Navisworks search (capitals ignored, plus lower / UPPER /
    /// Title variants for the value types Navisworks compares strictly), streamed with a Stop; each found element is then read on those
    /// properties only. Results grouped by where the word is; Filter list, tick, Select on model (live), Save as selection set, or send to Quick Find.
    /// </summary>
    class AdvancedSearchDialog : ThemedDialog
    {
        readonly TextBox txtWord, txtFilter, txtSet;
        readonly CheckBox cbWild, cbNames, cbDeep, cbLive;
        readonly DataGridView grid;
        readonly Label info, summary;
        readonly Button go, stop;
        readonly List<AdvProp> props;
        readonly bool inSelection, topOnly, hidden;
        bool stopping, running, filling;
        public string Word;
        public List<ModelItem> Result;
        public int TickedGroups;
        class Hit { public string Tab, Prop, Value; public List<ModelItem> Items = new List<ModelItem>(); }

        public AdvancedSearchDialog(List<AdvProp> properties, bool selectionOnly, bool elementsOnly, bool includeHidden, Theme theme)
            : base("Advanced search", "Send to Quick Find", theme)
        {
            props = properties; inSelection = selectionOnly; topOnly = elementsOnly; hidden = includeHidden;
            Body.Controls.Add(Note("A word in ANY property (category, family, type, material, description, mark, any tab). Capitals never matter. " +
                                   "Wildcards: * = anything, ? = one character (e.g. *mud*, 2?00, fire*)."));
            FlowLayoutPanel row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
            txtWord = new TextBox { Width = 320, BackColor = T.Surface, ForeColor = T.Text, Margin = new Padding(3, 4, 6, 3) };
            go = MakeBtn("Search", true); go.Click += delegate { Search(); };
            stop = MakeBtn("Stop", false); stop.Enabled = false; stop.Click += delegate { stopping = true; };
            txtWord.KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Search(); } };
            row.Controls.Add(new Label { Text = "Word", AutoSize = true, Margin = new Padding(0, 7, 4, 0) });
            row.Controls.Add(txtWord); row.Controls.Add(go); row.Controls.Add(stop);
            Body.Controls.Add(row);
            FlowLayoutPanel opts = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 2), MaximumSize = new Size(840, 0) };
            cbWild = new CheckBox { Text = "Wildcards (* ?)", AutoSize = true, Margin = new Padding(3, 3, 10, 0) };
            cbNames = new CheckBox { Text = "Also property names", AutoSize = true, Margin = new Padding(3, 3, 10, 0) };
            cbDeep = new CheckBox { Text = "Deep search (every property, slower)", AutoSize = true, Margin = new Padding(3, 3, 10, 0) };
            cbLive = new CheckBox { Text = "Select on model while ticking", AutoSize = true, Checked = true, Margin = new Padding(3, 3, 10, 0) };
            foreach (CheckBox c in new[] { cbWild, cbNames, cbDeep, cbLive }) opts.Controls.Add(c);
            Body.Controls.Add(opts);
            info = new Label { AutoSize = true, MaximumSize = new Size(840, 0), ForeColor = T.Muted, Margin = new Padding(3, 2, 3, 4),
                               Text = (selectionOnly ? "In the current selection" : "In the whole model") + (elementsOnly ? " · elements only" : "") + (includeHidden ? " · hidden included" : "") +
                                      " · " + properties.Count + " properties known (Load properties in Quick Find on a selection reads more)" };
            Body.Controls.Add(info);

            FlowLayoutPanel frow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 2) };
            frow.Controls.Add(new Label { Text = "Filter list", AutoSize = true, Margin = new Padding(0, 7, 4, 0) });
            txtFilter = new TextBox { Width = 220, BackColor = T.Surface, ForeColor = T.Text, Margin = new Padding(3, 4, 8, 3) };
            txtFilter.TextChanged += delegate { ApplyFilter(); };
            frow.Controls.Add(txtFilter);
            Button ta = MakeBtn("Tick all", false); ta.Click += delegate { TickVisible(true); };
            Button tu = MakeBtn("Untick all", false); tu.Click += delegate { TickVisible(false); };
            frow.Controls.Add(ta); frow.Controls.Add(tu);
            Body.Controls.Add(frow);

            grid = new DataGridView
            {
                Width = 840, Height = 330, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, BackgroundColor = T.Surface,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BorderStyle = BorderStyle.None,
                EnableHeadersVisualStyles = false
            };
            grid.DefaultCellStyle.BackColor = T.Surface; grid.DefaultCellStyle.ForeColor = T.Text;
            grid.ColumnHeadersDefaultCellStyle.BackColor = T.Accent; grid.ColumnHeadersDefaultCellStyle.ForeColor = T.AccentText;
            grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Take", FillWeight = 30 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Found in (tab › property)", FillWeight = 150, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Value", FillWeight = 220, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Elements", FillWeight = 50, ReadOnly = true });
            grid.CurrentCellDirtyStateChanged += delegate { if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            grid.CellValueChanged += delegate(object o, DataGridViewCellEventArgs e) { if (!filling && e.ColumnIndex == 0) Changed(); };
            grid.CellDoubleClick += delegate(object o, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                Hit h = grid.Rows[e.RowIndex].Tag as Hit;
                if (h != null) SelectOnModel(h.Items);    // double-click: just this row on the model
            };
            Body.Controls.Add(grid);

            summary = new Label { AutoSize = true, MaximumSize = new Size(840, 0), Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(3, 6, 3, 4), Text = "Search a word." };
            Body.Controls.Add(summary);
            FlowLayoutPanel act = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 2) };
            Button sel = MakeBtn("Select on model", true); sel.Click += delegate { SelectOnModel(Ticked()); };
            act.Controls.Add(sel);
            act.Controls.Add(new Label { Text = "Set name", AutoSize = true, Margin = new Padding(14, 7, 4, 0) });
            txtSet = new TextBox { Width = 200, BackColor = T.Surface, ForeColor = T.Text, Margin = new Padding(3, 4, 6, 3) };
            act.Controls.Add(txtSet);
            Button save = MakeBtn("Save as selection set", true); save.Click += delegate { SaveSet(); };
            act.Controls.Add(save);
            Body.Controls.Add(act);
            Shown += delegate { txtWord.Focus(); };
            FormClosing += delegate { stopping = true; };
        }

        Button MakeBtn(string text, bool primary)
        {
            Button b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = primary ? T.Accent : T.Surface, ForeColor = primary ? T.AccentText : T.Text,
                                    Padding = new Padding(8, 1, 8, 1), Margin = new Padding(3) };
            b.FlatAppearance.BorderColor = primary ? T.Accent : T.Border;
            return b;
        }

        // ------------------------------------------------------------------ matching (capitals never matter)

        System.Text.RegularExpressions.Regex rx;
        string word;
        void SetPattern(string w)
        {
            word = w;
            rx = null;
            if (cbWild.Checked && w.IndexOfAny(new[] { '*', '?' }) >= 0)
                rx = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(w).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                         System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }
        bool Match(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return rx != null ? rx.IsMatch(text.Trim()) : text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ------------------------------------------------------------------ search

        void Search()
        {
            if (running) return;
            string w = txtWord.Text.Trim();
            if (w.Length == 0) { info.Text = "Type a word."; return; }
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            Word = w;
            SetPattern(w);
            if (txtSet.Text.Trim().Length == 0) txtSet.Text = w.Replace("*", "").Replace("?", "");
            // the properties worth searching: those whose seen values (or names) hold the word; Deep search = all
            List<AdvProp> use = cbDeep.Checked ? props.ToList()
                : props.Where(p => p.Values.Any(Match) || (cbNames.Checked && (Match(p.Prop) || Match(p.Tab)))).ToList();
            if (use.Count == 0)
            {
                info.Text = "'" + w + "' is not in the values seen so far. Tick Deep search (every property), or Load properties in Quick Find on elements that should have it.";
                return;
            }
            filling = true; grid.Rows.Clear(); filling = false;
            running = true; stopping = false; go.Enabled = false; stop.Enabled = true;
            System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
            System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
            DateTime t0 = DateTime.Now;
            Dictionary<string, Hit> hits = new Dictionary<string, Hit>();
            int k = 0;
            try
            {
                // spellings for the value types Navisworks compares strictly (capitals never matter)
                string bare = w.Trim('*');
                List<string> forms = new List<string> { rx != null ? w : bare, (rx != null ? w : bare).ToLowerInvariant(), (rx != null ? w : bare).ToUpperInvariant(),
                                                        CultureInfo.InvariantCulture.TextInfo.ToTitleCase((rx != null ? w : bare).ToLowerInvariant()) }.Distinct().ToList();
                // v3.41: the properties go in small batches. One search holding every property of the model
                // (Deep search: thousands of properties x 4 spellings) crashed Navisworks itself.
                const int Batch = 30;
                HashSet<ModelItem> found = new HashSet<ModelItem>();
                int batches = (use.Count + Batch - 1) / Batch, failed = 0;
                for (int bi = 0; bi < batches && !stopping; bi++)
                {
                    List<AdvProp> part = use.Skip(bi * Batch).Take(Batch).ToList();
                    info.Text = "Searching " + use.Count.ToString("#,0") + " properties" + (cbDeep.Checked ? " (deep)" : "") + " - batch " + (bi + 1) + " / " + batches + "   " +
                                found.Count.ToString("#,0") + " elements so far   (Stop = keep these)";
                    System.Windows.Forms.Application.DoEvents();
                    try
                    {
                        Search s = new Search();
                        if (inSelection && !doc.CurrentSelection.IsEmpty) s.Selection.CopyFrom(doc.CurrentSelection.SelectedItems); else s.Selection.SelectAll();
                        s.Locations = SearchLocations.DescendantsAndSelf;
                        s.PruneBelowMatch = topOnly;
                        int n = 0;
                        foreach (AdvProp p in part)
                        {
                            foreach (string f in forms)
                            {
                                SearchCondition c = SearchCondition.HasPropertyByDisplayName(p.Tab, p.Prop);
                                c = (rx != null ? c.DisplayStringWildcard(f) : c.DisplayStringContains(f)).IgnoreStringValueCase();
                                s.SearchConditions.Add(n++ == 0 ? c : c.StartGroup());
                            }
                            if (cbNames.Checked && (Match(p.Prop) || Match(p.Tab))) s.SearchConditions.Add(SearchCondition.HasPropertyByDisplayName(p.Tab, p.Prop).StartGroup());
                        }
                        foreach (ModelItem it in s.FindIncremental(doc, hidden))
                        {
                            if (stopping) break;
                            if (found.Add(it)) k++;
                            if (k % 400 == 0)
                            {
                                info.Text = "Searching " + use.Count.ToString("#,0") + " properties - batch " + (bi + 1) + " / " + batches + "   " + k.ToString("#,0") + " elements found   (Stop = keep these)";
                                System.Windows.Forms.Application.DoEvents();
                            }
                            PropertyCategoryCollection pcs;
                            try { pcs = it.PropertyCategories; } catch { continue; }
                            foreach (AdvProp p in part)
                            {
                                DataProperty dp = null;
                                try { dp = pcs.FindPropertyByDisplayName(p.Tab, p.Prop); } catch { }
                                if (dp == null) continue;
                                string val = QuickFindView.TextOf(dp.Value) ?? "";
                                bool byName = cbNames.Checked && (Match(p.Prop) || Match(p.Tab));
                                if (!Match(val) && !byName) continue;
                                string shown = val.Length > 90 ? val.Substring(0, 90) + "…" : val;
                                string key = p.Tab + "" + p.Prop + "" + shown.ToLowerInvariant();
                                Hit h;
                                if (!hits.TryGetValue(key, out h)) hits[key] = h = new Hit { Tab = p.Tab, Prop = p.Prop, Value = shown };
                                if (h.Items.Count == 0 || h.Items[h.Items.Count - 1] != it) h.Items.Add(it);
                            }
                        }
                    }
                    catch (Exception ex) { failed++; Log.Error("advanced search batch " + (bi + 1), ex); }
                }
                if (failed > 0) Log.Info("advanced search: " + failed + " batch(es) skipped (see the errors above)");
            }
            catch (Exception ex) { Log.Error("advanced search", ex); info.Text = "Search failed: " + ex.Message; }
            finally
            {
                running = false; go.Enabled = true; stop.Enabled = false;
                System.Windows.Forms.Cursor.Current = old;
            }
            filling = true;
            foreach (Hit h in hits.Values.OrderByDescending(x => x.Items.Count).ThenBy(x => x.Tab).ThenBy(x => x.Prop))
            {
                int r = grid.Rows.Add(true, h.Tab + " › " + h.Prop, h.Value, h.Items.Count);
                grid.Rows[r].Tag = h;
            }
            filling = false;
            ApplyFilter();
            info.Text = "'" + w + "' in " + use.Count + " properties: " + k.ToString("#,0") + " elements, " + hits.Count + " different places, " +
                        (DateTime.Now - t0).TotalSeconds.ToString("0.0") + " s" + (stopping ? " (stopped)" : "") + ". Untick what you do not need.";
            Log.Info("advanced search '" + w + "'" + (cbWild.Checked ? " [wildcards]" : "") + (cbDeep.Checked ? " [deep]" : "") + ": " + use.Count + " properties, " + k + " elements, " + hits.Count + " places, " +
                     (DateTime.Now - t0).TotalSeconds.ToString("0.0") + " s");
            Changed();
        }

        // ------------------------------------------------------------------ list: filter, ticks, what is taken

        void ApplyFilter()
        {
            string f = txtFilter.Text.Trim();
            grid.CurrentCell = null;
            foreach (DataGridViewRow r in grid.Rows)
            {
                Hit h = r.Tag as Hit;
                if (h == null) continue;
                string hay = h.Tab + " " + h.Prop + " " + h.Value;
                bool on = f.Length == 0 || (f.IndexOfAny(new[] { '*', '?' }) >= 0
                    ? System.Text.RegularExpressions.Regex.IsMatch(hay, "^.*" + System.Text.RegularExpressions.Regex.Escape(f.Trim('*')).Replace("\\*", ".*").Replace("\\?", ".") + ".*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                    : hay.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0);
                r.Visible = on;
            }
            Changed();
        }

        void TickVisible(bool on)
        {
            filling = true;
            foreach (DataGridViewRow r in grid.Rows) if (r.Visible) r.Cells[0].Value = on;
            filling = false;
            Changed();
        }

        /// <summary>What is taken: the ticked rows that are in view (the filter hides rows: they are not taken).</summary>
        List<ModelItem> Ticked()
        {
            HashSet<ModelItem> all = new HashSet<ModelItem>();
            TickedGroups = 0;
            foreach (DataGridViewRow r in grid.Rows)
            {
                if (!r.Visible || !(r.Cells[0].Value is bool) || !(bool)r.Cells[0].Value) continue;
                Hit h = r.Tag as Hit;
                if (h == null) continue;
                TickedGroups++;
                foreach (ModelItem it in h.Items) all.Add(it);
            }
            return all.ToList();
        }

        void Changed()
        {
            List<ModelItem> t = Ticked();
            int vis = grid.Rows.Cast<DataGridViewRow>().Count(r => r.Visible);
            summary.Text = "Taken: " + TickedGroups + " of " + vis + " rows in view → " + t.Count.ToString("#,0") + " elements. " +
                           "These go to Select on model, the selection set and Quick Find (hidden by the filter or unticked = left out).";
            if (cbLive.Checked && grid.Rows.Count > 0) SelectOnModel(t);
        }

        void SelectOnModel(List<ModelItem> items)
        {
            try
            {
                Document doc = NavisApp.ActiveDocument;
                if (doc == null) return;
                ModelItemCollection c = new ModelItemCollection();
                c.AddRange(items);
                doc.CurrentSelection.CopyFrom(c);
            }
            catch (Exception ex) { Log.Error("advanced search select", ex); }
        }

        void SaveSet()
        {
            List<ModelItem> t = Ticked();
            if (t.Count == 0) { MessageBox.Show("Tick at least one row.", "Advanced search"); return; }
            string name = txtSet.Text.Trim();
            if (name.Length == 0) { MessageBox.Show("Type a set name.", "Advanced search"); return; }
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            string r = ZoneSelector.SaveSetPath(doc, QuickFindView.Folder + ZoneSelector.PathSep + name.Replace(ZoneSelector.PathSep, '-'), t);
            summary.Text = r == null ? "Could not save the set (see the log)." : "Saved: " + QuickFindView.Folder + " / " + name + " (" + t.Count.ToString("#,0") + " elements).";
            Log.Info("advanced search set: " + summary.Text);
        }

        protected override bool Validate()
        {
            if (running) { stopping = true; return false; }
            if (grid.Rows.Count == 0) { MessageBox.Show("Search a word first.", "Advanced search"); return false; }
            Result = Ticked();
            if (Result.Count == 0) { MessageBox.Show("Tick at least one row.", "Advanced search"); return false; }
            return true;
        }
    }
}
