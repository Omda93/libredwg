using System;
using System.Collections.Generic;
using System.Drawing;

namespace PointSpotter
{
    public class Theme
    {
        public string Key, Name;
        public Color Bg, Surface, Surface2, Border, Text, Muted, Accent, AccentText, HeaderBg, HeaderText, Pos, Neg, Warn;
        /// <summary>Second accent (secondary grid headers, header band details, highlights). QS Core: cyan next to the amber accent.</summary>
        public Color Accent2;
        /// <summary>Text on an Accent2 fill (black or white, whichever reads better).</summary>
        public Color Accent2Text { get { return Accent2.GetBrightness() > 0.55f ? Color.FromArgb(20, 20, 20) : Color.White; } }
        public bool IsDark { get { return Bg.GetBrightness() < 0.35f; } }
        public string Font = "Segoe UI";
    }

    /// <summary>
    /// The palettes of the user's other tools (see Desktop\cash flow\Variance Tool\themes.py), plus QS Core: the look of his QS CORE
    /// desktop app (dark charcoal, amber-orange accent, cyan second accent).
    /// </summary>
    public static class Themes
    {
        /// <summary>A 100 % width at the screen's scaling, never wider than 92 % of the screen (laptops, 125 / 150 % scaling).</summary>
        public static int FitWidth(int px)
        {
            int w = SpotterPanel.S(px);
            try { w = Math.Min(w, (int)(System.Windows.Forms.Screen.PrimaryScreen.WorkingArea.Width * 0.92)); } catch { }
            return w;
        }

        public static int FitHeight(int px)
        {
            int h = SpotterPanel.S(px);
            try { h = Math.Min(h, (int)(System.Windows.Forms.Screen.PrimaryScreen.WorkingArea.Height * 0.9)); } catch { }
            return h;
        }

        /// <summary>
        /// Tabs drawn in the theme (Windows draws a TabControl's tabs white whatever the theme): the selected tab in the accent,
        /// the others on the surface, the strip on the background.
        /// </summary>
        public static void StyleTabs(System.Windows.Forms.TabControl tabs, Theme t)
        {
            tabs.DrawMode = System.Windows.Forms.TabDrawMode.OwnerDrawFixed;
            tabs.SizeMode = System.Windows.Forms.TabSizeMode.Fixed;
            using (System.Drawing.Graphics g = tabs.CreateGraphics())
            {
                int w = 60;
                foreach (System.Windows.Forms.TabPage p in tabs.TabPages)
                    w = Math.Max(w, (int)g.MeasureString(p.Text, tabs.Font).Width + SpotterPanel.S(28));
                tabs.ItemSize = new Size(w, SpotterPanel.S(28));
            }
            tabs.DrawItem += delegate(object o, System.Windows.Forms.DrawItemEventArgs e)
            {
                System.Windows.Forms.TabControl tc = (System.Windows.Forms.TabControl)o;
                if (e.Index < 0 || e.Index >= tc.TabPages.Count) return;
                bool sel = e.Index == tc.SelectedIndex;
                Rectangle r = e.Bounds;
                // the strip behind the tabs
                if (e.Index == tc.TabPages.Count - 1)
                    using (SolidBrush bg = new SolidBrush(t.Bg))
                        e.Graphics.FillRectangle(bg, r.Right + 2, 0, Math.Max(0, tc.Width - r.Right), r.Bottom + 3);
                using (SolidBrush b = new SolidBrush(sel ? t.Accent : t.Surface2)) e.Graphics.FillRectangle(b, r);
                if (sel) using (SolidBrush a2 = new SolidBrush(t.Accent2)) e.Graphics.FillRectangle(a2, r.Left, r.Bottom - SpotterPanel.S(3), r.Width, SpotterPanel.S(3));
                System.Windows.Forms.TextRenderer.DrawText(e.Graphics, tc.TabPages[e.Index].Text, tc.Font, r, sel ? t.AccentText : t.Text,
                    System.Windows.Forms.TextFormatFlags.HorizontalCenter | System.Windows.Forms.TextFormatFlags.VerticalCenter | System.Windows.Forms.TextFormatFlags.EndEllipsis);
            };
        }

        public static readonly List<Theme> All = new List<Theme>
        {
            //   key        name                    Bg         Surface    Surface2   Border     Text       Muted      Accent     AccentTxt  HeaderBg   HeaderTxt  Pos        Neg        Warn       Accent2
            Make("qscore", "QS Core",              "#17191D", "#1F2228", "#262A31", "#363B45", "#E9ECEF", "#9AA3AF", "#F59E0B", "#17191D", "#101215", "#F3F4F6", "#34D399", "#F87171", "#FBBF24", "#22D3EE"),
            Make("dark",   "Dark Professional",    "#0F1623", "#182131", "#202B3E", "#2C3A52", "#E6EAF2", "#93A0B5", "#4F8DF7", "#FFFFFF", "#141C2A", "#E6EAF2", "#34C47C", "#F0605D", "#F2B33D", "#2DD4BF"),
            Make("light",  "Light Professional",   "#F2F4F7", "#FFFFFF", "#F7F8FA", "#DDE2E8", "#17202E", "#5F6B7C", "#1F5FD1", "#FFFFFF", "#FFFFFF", "#17202E", "#1E8A4C", "#C23B37", "#B7791F", "#0F9D8A"),
            Make("mint",   "Light Grey & Mint",    "#E9EDEF", "#F7F9F9", "#EEF2F3", "#CDD6DA", "#22313A", "#5E7280", "#14907A", "#FFFFFF", "#F7F9F9", "#22313A", "#14907A", "#C8504B", "#C08A2A", "#2F6FB3"),
            Make("najdi",  "Najdi Inspired",       "#EFE5D5", "#F8F2E8", "#EFE4D3", "#D3BE9E", "#3A2A1E", "#77624F", "#9A4A27", "#FFFFFF", "#5B3F2C", "#F6EBDB", "#5D7D35", "#A8331F", "#B7791F", "#B8901E"),
            Make("hacker", "Hacker",               "#000000", "#0B0B0B", "#151515", "#2B2B2B", "#F2F2F2", "#9A9A9A", "#00E1FF", "#000000", "#000000", "#F2F2F2", "#00E1FF", "#FF3B3B", "#FF9E9E", "#FF3B3B", "Consolas"),
            Make("banking","Banking & Finance",    "#F3F5F8", "#FFFFFF", "#F6F8FB", "#D8DEE7", "#13213C", "#5A6A82", "#16365F", "#FFFFFF", "#0E2546", "#F1F4F9", "#1B7A4A", "#B3261E", "#A87B12", "#B8901E"),
            Make("sport",  "Sportive",             "#F4F5F7", "#FFFFFF", "#F1F3F6", "#DADDE3", "#111318", "#5D6470", "#FF5A1F", "#FFFFFF", "#111318", "#FFFFFF", "#00A86B", "#E3173E", "#F5A400", "#0E7C66"),
        };

        public static Theme Get(string key)
        {
            foreach (Theme t in All) if (t.Key == key) return t;
            foreach (Theme t in All) if (t.Key == "light") return t;
            return All[0];
        }

        static Theme Make(string key, string name, string bg, string surface, string surface2, string border, string text, string muted,
                          string accent, string accentText, string headerBg, string headerText, string pos, string neg, string warn,
                          string accent2, string font = "Segoe UI")
        {
            return new Theme
            {
                Key = key, Name = name, Bg = C(bg), Surface = C(surface), Surface2 = C(surface2), Border = C(border),
                Text = C(text), Muted = C(muted), Accent = C(accent), AccentText = C(accentText),
                HeaderBg = C(headerBg), HeaderText = C(headerText), Pos = C(pos), Neg = C(neg), Warn = C(warn), Accent2 = C(accent2), Font = font
            };
        }

        static Color C(string hex) { return ColorTranslator.FromHtml(hex); }
    }
}
