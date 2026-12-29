// 雙螢幕自動恢復：主題
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace DualDisplay
{
    public class Look
    {
        public string Key, Zh, En; public string Name { get { return Lang.T(Zh, En); } } public bool Dark, Grid, Fade; public double Glow; public int Pattern; public string Num = "Segoe UI"; public string[] Back, Colors, Lanes, LaneFills;

        static readonly string[] Keys = { "Stage", "Well", "Line", "Surface", "Ink", "Muted", "Edge", "Track", "Accent", "OnAccent", "Busy", "BusyFill", "Alert" };

        public static readonly Look[] All =
        {
            new Look { Key = "neon", Zh = "霓虹", En = "Neon", Dark = true, Grid = true, Fade = true, Glow = 1, Back = new string[] { "#0A0720", "#150A2E", "#06142A" },
                Colors = new string[] { "#110D2A", "#0C0920", "#1D1745", "#1B1540", "#F3F0FF", "#A9A1D0", "#4F4390", "#241D4C", "#2DE2FF", "#06121C", "#FFC247", "#3D2C10", "#FF6B81" },
                Lanes = new string[] { "#2DE2FF", "#FF55CF", "#A6FF5C" }, LaneFills = new string[] { "#0D2A42", "#391038", "#1E3517" } },
            new Look { Key = "scope", Zh = "示波器", En = "Oscilloscope", Dark = true, Grid = true, Fade = true, Glow = 0.9, Pattern = 1, Num = "Cascadia Mono, Consolas", Back = new string[] { "#07120C" },
                Colors = new string[] { "#08170F", "#06130C", "#123322", "#0E2417", "#D9FFE6", "#74BA8E", "#2F7049", "#12301F", "#59FF93", "#04140A", "#FFB627", "#33270A", "#FF7A6B" },
                Lanes = new string[] { "#59FF93", "#59FF93", "#59FF93" }, LaneFills = new string[] { "#0C301D", "#0C301D", "#0C301D" } },
            new Look { Key = "aurora", Zh = "極光", En = "Aurora", Dark = true, Fade = true, Glow = 0.6, Pattern = 2, Back = new string[] { "#06202A", "#0E2140", "#24123F" },
                Colors = new string[] { "#0C2434", "#0A1D2C", "#16384A", "#17324A", "#ECF8FF", "#9DBBCB", "#3F6A82", "#1B3B50", "#5DF2C2", "#04201A", "#FFCB6B", "#3B3018", "#FF8A8A" },
                Lanes = new string[] { "#5DF2C2", "#62B6FF", "#C79BFF" }, LaneFills = new string[] { "#0E3B3C", "#123455", "#2E2755" } },
            new Look { Key = "dark", Zh = "深色", En = "Dark", Dark = true, Back = new string[] { "#14191F" },
                Colors = new string[] { "#1C232B", "#1C232B", "#2C3640", "#232C35", "#E8EDF2", "#9BA8B5", "#3B4752", "#2C3640", "#43B8A4", "#0C1F1C", "#F0AA52", "#40321D", "#F28B82" },
                Lanes = new string[] { "#43B8A4", "#43B8A4", "#43B8A4" }, LaneFills = new string[] { "#1D3B39", "#1D3B39", "#1D3B39" } },
            new Look { Key = "light", Zh = "淺色", En = "Light", Back = new string[] { "#F7F8FA" },
                Colors = new string[] { "#E9EDF1", "#E9EDF1", "#DCE2E8", "#FFFFFF", "#17212B", "#5B6875", "#C3CCD5", "#DCE2E8", "#0B7468", "#FFFFFF", "#B25A00", "#FCEBD3", "#B3261E" },
                Lanes = new string[] { "#0B7468", "#0B7468", "#0B7468" }, LaneFills = new string[] { "#D7ECE8", "#D7ECE8", "#D7ECE8" } }
        };
        public static Look Find(string key) { foreach (Look l in All) if (l.Key == key) return l; return null; }

        public static Color Rgb(string s) { return (Color)ColorConverter.ConvertFromString(s); }
        public static SolidColorBrush Solid(string s) { SolidColorBrush b = new SolidColorBrush(Rgb(s)); b.Freeze(); return b; }

        public void Apply(ResourceDictionary r)
        {
            for (int i = 0; i < Keys.Length; i++) r[Keys[i]] = Solid(Colors[i]); for (int i = 0; i < 3; i++) { r["Lane" + i] = Solid(Lanes[i]); r["LaneFill" + i] = Solid(LaneFills[i]); } r["NumFont"] = new FontFamily(Num + ", Segoe UI, Microsoft JhengHei UI");
            if (Back.Length == 1) r["Bg"] = Solid(Back[0]);
            else { LinearGradientBrush g = new LinearGradientBrush(); g.StartPoint = new Point(0, 0); g.EndPoint = new Point(1, 1); for (int i = 0; i < Back.Length; i++) g.GradientStops.Add(new GradientStop(Rgb(Back[i]), i / (double)(Back.Length - 1))); g.Freeze(); r["Bg"] = g; }
            if (Grid) // 舞台背景的刻度格線
            {
                DrawingGroup d = new DrawingGroup(); d.Children.Add(new GeometryDrawing(Solid(Colors[0]), null, new RectangleGeometry(new Rect(0, 0, 28, 28)))); GeometryGroup l = new GeometryGroup(); l.Children.Add(new RectangleGeometry(new Rect(0, 0, 28, 1))); l.Children.Add(new RectangleGeometry(new Rect(0, 0, 1, 28))); d.Children.Add(new GeometryDrawing(Solid(Colors[2]), null, l));
                DrawingBrush b = new DrawingBrush(d); b.TileMode = TileMode.Tile; b.Viewport = new Rect(0, 0, 28, 28); b.ViewportUnits = BrushMappingMode.Absolute; b.Viewbox = new Rect(0, 0, 28, 28); b.ViewboxUnits = BrushMappingMode.Absolute; b.Freeze(); r["Stage"] = b;
            }
        }
    }
}