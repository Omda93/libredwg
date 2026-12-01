using System;
using System.Collections.Generic;
using System.Linq;

namespace PointSpotter
{
    /// <summary>
    /// Take-off by floor: one row per item (CSI section + description + unit), one quantity column per floor, and a total.
    /// The floors come from FloorResolver (the same floor in every sheet), bottom to top.
    /// </summary>
    public static class FloorTable
    {
        public const string NoLevel = FloorResolver.NoLevel;

        public class Row
        {
            public string CsiCode, CsiTitle, Division, Description, Unit;
            public Dictionary<string, double> Qty = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, int> Count = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public double Total, FullTotal;
            public int Elements, SplitCount;
        }

        public class Table
        {
            public List<string> Floors = new List<string>();
            public List<FloorInfo> Info = new List<FloorInfo>();
            public List<Row> Rows = new List<Row>();
        }

        public static Table Build(TakeoffResult r)
        {
            FloorResolver.Ensure(r);
            if (r.Floors != null) return r.Floors;
            r.Floors = Build(r, null);
            return r.Floors;
        }

        /// <param name="filter">elements to include (e.g. one zone), null = all</param>
        public static Table Build(TakeoffResult r, Func<ElementInfo, bool> filter)
        {
            FloorResolver.Ensure(r);
            Table t = new Table();
            List<ElementInfo> els = filter == null ? r.Elements : r.Elements.Where(filter).ToList();
            HashSet<string> used = new HashSet<string>(els.Select(e => e.Floor), StringComparer.OrdinalIgnoreCase);
            foreach (FloorInfo fi in r.FloorList)
                if (used.Contains(fi.Name)) { t.Floors.Add(fi.Name); t.Info.Add(fi); }

            foreach (var g in els.GroupBy(e => string.Join("|", new[] { e.CsiCode, e.Category, e.Family, e.Type, e.Material, e.AssemblyCode, e.Unit }))
                                 .OrderBy(g => g.First().CsiCode, StringComparer.Ordinal).ThenBy(g => g.First().Category).ThenBy(g => g.First().Family).ThenBy(g => g.First().Type))
            {
                ElementInfo f = g.First();
                string desc = !string.IsNullOrEmpty(f.Family) || !string.IsNullOrEmpty(f.Type)
                    ? (f.Family + (string.IsNullOrEmpty(f.Type) || f.Type == f.Family ? "" : " - " + f.Type)).Trim(' ', '-')
                    : f.Name;
                if (!string.IsNullOrEmpty(f.Material) && (desc ?? "").IndexOf(f.Material, StringComparison.OrdinalIgnoreCase) < 0) desc += " (" + f.Material + ")";
                Row row = new Row { CsiCode = f.CsiCode, CsiTitle = f.CsiTitle, Division = f.Division, Description = desc, Unit = f.Unit };
                foreach (ElementInfo e in g)
                {
                    string fl = e.Floor ?? NoLevel;
                    double q;
                    row.Qty.TryGetValue(fl, out q);
                    row.Qty[fl] = q + e.Qty;
                    int c;
                    row.Count.TryGetValue(fl, out c);
                    row.Count[fl] = c + 1;
                    row.Total += e.Qty;
                    row.FullTotal += e.FullQty;
                    if (e.Share < 0.999) row.SplitCount++;
                    row.Elements++;
                }
                t.Rows.Add(row);
            }
            Log.Info("take-off by floor: " + t.Rows.Count + " items x " + t.Floors.Count + " floors");
            return t;
        }
    }
}
