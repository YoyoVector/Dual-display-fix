// 雙螢幕自動恢復：即時量測與波形。所有數字都是實測值，沒有模擬資料（--preview 產生的圖片除外）。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DualDisplay
{
    // 等待顯示卡的垂直同步訊號，計算每個螢幕實際的更新率、畫面數與畫面間隔偏差。唯讀，不影響輸出。
    public class Meter
    {
        [StructLayout(LayoutKind.Sequential)] struct OPEN { public uint LuidLow; public int LuidHigh; public uint Adapter; }
        [StructLayout(LayoutKind.Sequential)] struct WAIT { public uint Adapter, Device, Source; }
        [StructLayout(LayoutKind.Sequential)] struct CLOSE { public uint Adapter; }
        [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromLuid(ref OPEN o);
        [DllImport("gdi32.dll")] static extern int D3DKMTWaitForVerticalBlankEvent(ref WAIT w);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref CLOSE c);

        public const int Keep = 4096; // 約 68 秒的畫面
        public static volatile bool Enabled; // 視窗看得到時才量測
        public readonly uint Id; readonly object gate = new object(); readonly long[] ticks = new long[Keep]; readonly float[] off = new float[Keep]; int head, count; long frames; double hz;

        public Meter(uint id) { Id = id; }
        public void Start() { Thread t = new Thread(Loop); t.IsBackground = true; t.Name = "meter" + Id; t.Priority = ThreadPriority.AboveNormal; t.Start(); }
        public double Hz { get { lock (gate) return hz; } }
        public long Frames { get { lock (gate) return frames; } }

        public double Position() { lock (gate) return count == 0 ? 0 : frames + Math.Min(3, (DateTime.Now.Ticks - ticks[(head - 1 + Keep) % Keep]) / 1e7 * hz); } // 累計畫面數，加上距離最近一個畫面的時間

        static Screen Mine(uint id) { foreach (Screen s in Engine.Screens) if (s.Id == id) return s; return null; }

        void Add(long tick, double offMs, int n) { lock (gate) { ticks[head] = tick; off[head] = (float)offMs; head = (head + 1) % Keep; if (count < Keep) count++; frames += n; } }
        void Clear() { lock (gate) hz = 0; }

        // 把最近的偏差值分到各個水平位置，每個位置保留絕對值最大的一筆
        public void Fill(float[] bins, long from, long to)
        {
            for (int i = 0; i < bins.Length; i++) bins[i] = float.NaN; if (to <= from) return;
            lock (gate) for (int k = 0; k < count; k++)
                {
                    int i = (head - 1 - k + Keep) % Keep; if (ticks[i] < from) break; int b = (int)((ticks[i] - from) * bins.Length / (to - from)); if (b < 0 || b >= bins.Length) continue;
                    if (float.IsNaN(bins[b]) || Math.Abs(off[i]) > Math.Abs(bins[b])) bins[b] = off[i];
                }
        }

        void Loop()
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (true)
            {
                Screen s = Enabled ? Mine(Id) : null; if (s == null || !s.Active || s.Adapter == 0) { Clear(); Thread.Sleep(120); continue; }
                OPEN o = new OPEN(); o.LuidLow = (uint)(s.Adapter & 0xFFFFFFFF); o.LuidHigh = (int)(s.Adapter >> 32); if (D3DKMTOpenAdapterFromLuid(ref o) != 0) { Clear(); Thread.Sleep(500); continue; }
                try
                {
                    WAIT w = new WAIT(); w.Adapter = o.Adapter; w.Source = s.SourceId; double nominal = 1000.0 / (s.Hz > 1 ? s.Hz : 60), last = -1, fit = 0; long index = 0; int seen = 0; Queue<double> at = new Queue<double>(); Queue<long> no = new Queue<long>(); double lastAt = 0;
                    while (Enabled)
                    {
                        if (D3DKMTWaitForVerticalBlankEvent(ref w) != 0) break; double now = clock.Elapsed.TotalMilliseconds;
                        if (last < 0) fit = now;
                        else
                        {
                            // 以平滑後的畫面時刻判斷這是第幾個畫面，程式較晚被喚醒時不會重複計數；更新率由最近約 5 秒的畫面編號與時間算出
                            if (now - last > 250) break; int n = (int)Math.Round((now - fit) / nominal); if (n < 1) { last = now; continue; }
                            double late = now - (fit + n * nominal); fit += n * nominal + late * 0.08; index += n; Add(DateTime.Now.Ticks, late, n); at.Enqueue(now); no.Enqueue(index); lastAt = now; if (at.Count > 300) { at.Dequeue(); no.Dequeue(); }
                            if (at.Count >= 60) lock (gate) hz = (index - no.Peek()) * 1000.0 / (lastAt - at.Peek());
                        }
                        last = now; if (++seen % 15 == 0) { Screen q = Mine(Id); if (q == null || !q.Active || q.SourceId != s.SourceId) break; }
                    }
                }
                finally { CLOSE c = new CLOSE(); c.Adapter = o.Adapter; D3DKMTCloseAdapter(ref c); }
                Clear(); Thread.Sleep(60);
            }
        }

        // 只供 --preview 使用
        public void Fake(double value, int seed) { Random r = new Random(seed); long now = DateTime.Now.Ticks; for (int i = Keep - 1; i >= 0; i--) Add(now - (long)(i * 1e7 / 60), (r.NextDouble() - 0.5) * (r.Next(40) == 0 ? 1.4 : 0.35), 1); lock (gate) { hz = value; frames = 214000 + seed * 137; } }
    }

    // 三條軌道的捲動波形：高＝使用中，中＝已連接未啟用，低＝未連接。使用中時的抖動是畫面間隔的實測偏差。
    // 每前進一個像素，就把舊圖往左移，只重畫最右邊的一小段；前端的光點每次更新都重畫。
    public unsafe class Timeline
    {
        public const double Seconds = 60; const double Lead = 14, Tail = 44; // 右側留白與每次重畫的寬度
        public readonly Surface View = new Surface(); public Meter[] Meters; public Func<string, Brush> Paint; public double Glow; public bool Fade;
        readonly DrawingVisual sheet = new DrawingVisual(); RenderTargetBitmap whole, strip; int[] back = new int[0], ink, flat, part, fade; float[] bins = new float[0]; double sc = 1; int wide; long lastCol = -1; readonly double[] heads = new double[3];

        public void Fit(int w, int h, double s, int[] backdrop)
        {
            View.Fit(w, h); sc = s; back = backdrop; ink = new int[w * h]; flat = new int[w * h]; int n = Math.Min(w, (int)(Tail * s)); part = new int[n * h]; whole = new RenderTargetBitmap(w, h, 96 * s, 96 * s, PixelFormats.Pbgra32); strip = new RenderTargetBitmap(n, h, 96 * s, 96 * s, PixelFormats.Pbgra32); wide = w - (int)(Lead * s); lastCol = -1;
            fade = new int[w]; for (int x = 0; x < w; x++) fade[x] = Fade ? (int)(256 * (1 - 0.84 * Math.Max(0, 1 - x / (wide * 0.75)))) : 256; // 較舊的訊號逐漸變暗
        }

        static Pen Stroke(Color c, double alpha, double width) { SolidColorBrush b = new SolidColorBrush(Color.FromArgb((byte)(255 * Math.Min(1, alpha)), c.R, c.G, c.B)); b.Freeze(); Pen p = new Pen(b, width); p.LineJoin = PenLineJoin.Round; p.Freeze(); return p; }
        static double Level(byte v, double h) { return v == 2 ? h * 0.36 : v == 1 ? h * 0.62 : h * 0.86; }

        public void Frame()
        {
            if (View.Pixels == null || ink == null || back.Length != View.W * View.H || Meters == null) return; int w = View.W, h = View.H; long unit = (long)(Seconds * 1e7) / wide, col = DateTime.Now.Ticks / unit, step = col - lastCol; int* p = View.Pixels; bool moved = step != 0;
            if (moved)
            {
                if (lastCol < 0 || step < 0 || step > 20 || w < part.Length / h + 24) { Render(whole, 0, col * unit, unit); whole.CopyPixels(ink, w * 4, 0); }
                else
                {
                    int n = part.Length / h, at = w - n; Render(strip, at, col * unit, unit); strip.CopyPixels(part, n * 4, 0);
                    for (int y = 0; y < h; y++) { Array.Copy(ink, y * w + (int)step, ink, y * w, at); Array.Copy(part, y * n, ink, y * w + at, n); }
                }
                lastCol = col; for (int y = 0, i = 0; y < h; y++) for (int x = 0; x < w; x++, i++)
                    { int c = ink[i]; if (c == 0) { p[i] = flat[i] = back[i]; continue; } int k = fade[x]; if (k < 256) c = (int)((((uint)c >> 8 & 0xFF00FF) * (uint)k & 0xFF00FF00) | (((uint)c & 0xFF00FF) * (uint)k >> 8 & 0xFF00FF)); p[i] = flat[i] = Surface.Over(c, back[i]); }
            }
            Change[] log = Engine.History; if (log.Length == 0) { View.Present(); return; } byte[] state = log[log.Length - 1].State; bool pulse = false; for (int k = 0; k < 3; k++) pulse |= state[k] == 2 && Glow > 0; if (!moved && !pulse) return;
            int left = Math.Max(0, wide - (int)(13 * sc)); if (!moved) for (int y = 0; y < h; y++) for (int x = left; x < w; x++) p[y * w + x] = flat[y * w + x];
            for (int k = 0; k < 3; k++)
            {
                bool live = state[k] == 2; Color c = ((SolidColorBrush)Paint(live ? "Lane" + k : "Muted")).Color; if (live && Glow > 0) { double beat = 0.5 + 0.5 * Math.Cos(Meters[k].Position() % 60 / 60 * Math.PI * 2); Disc(p, w, h, heads[k] * sc, (7 + 4 * beat) * sc, c, 0.16 + 0.2 * beat); } Disc(p, w, h, heads[k] * sc, 3.2 * sc, c, 1);
            }
            View.Present();
        }

        void Disc(int* p, int w, int h, double cy, double r, Color c, double alpha)
        {
            for (int y = Math.Max(0, (int)(cy - r - 1)); y < Math.Min(h, cy + r + 1); y++) for (int x = Math.Max(0, (int)(wide - r - 1)); x < Math.Min(w, wide + r + 1); x++)
                { double dx = x + 0.5 - wide, dy = y + 0.5 - cy, a = Math.Min(1, r + 0.5 - Math.Sqrt(dx * dx + dy * dy)) * alpha; if (a > 0) p[y * w + x] = Surface.Over((int)(a * 255) << 24 | (int)(c.R * a) << 16 | (int)(c.G * a) << 8 | (int)(c.B * a), p[y * w + x]); }
        }

        void Render(RenderTargetBitmap to, int at, long now, long unit)
        {
            double full = View.W / sc, w = wide / sc, h = View.H / sc, lane = h / 3, per = 1.0 / unit / sc; long from = now - unit * wide, begin = at == 0 ? from : from + unit * Math.Max(0, at - 24), cell = unit * Math.Max(2, (int)Math.Round(2 * sc)), first = begin / cell; // 分格固定在時間軸上，波形捲動時不會變形
            using (DrawingContext g = sheet.RenderOpen())
            {
                g.PushTransform(new TranslateTransform(-at / sc, 0)); Change[] all = Engine.History; Pen grid = new Pen(Paint("Line"), 1), idle = new Pen(Paint("Muted"), 1.5); grid.Freeze(); idle.Freeze();
                for (int i = 0; i < all.Length; i++) if (all[i].Busy) { long a = Math.Max(begin, all[i].Tick), b = i + 1 < all.Length ? all[i + 1].Tick : now; if (b > a) g.DrawRectangle(Paint("BusyFill"), null, new Rect((a - from) * per, 0, (b - a) * per + (b == now ? full - w : 0), h)); }
                long tenth = (long)1e8; for (long q = begin / tenth * tenth + tenth; q <= now; q += tenth) { double x = (q - from) * per; g.DrawLine(grid, new Point(x, 0), new Point(x, h)); }
                for (int k = 1; k < 3; k++) g.DrawLine(grid, new Point(0, lane * k), new Point(full, lane * k));
                int n = (int)(now / cell - first) + 1; if (bins.Length != n) bins = new float[n];
                for (int k = 0; k < 3; k++)
                {
                    Color tone = ((SolidColorBrush)Paint("Lane" + k)).Color; Pen on = Stroke(tone, 1, Glow > 0 ? 1.7 : 1.5), halo = Stroke(tone, 0.13 * Glow, 9), mist = Stroke(tone, 0.24 * Glow, 4.5); double top = lane * k, prevY = double.NaN; Meters[k].Fill(bins, first * cell, (first + n) * cell);
                    for (int i = 0; i < all.Length; i++)
                    {
                        long a = Math.Max(begin, all[i].Tick), b = i + 1 < all.Length ? all[i + 1].Tick : now; if (b <= a) continue; byte v = all[i].State[k]; double xa = (a - from) * per, xb = (b - from) * per, y = top + Level(v, lane);
                        if (!double.IsNaN(prevY) && prevY != y) g.DrawLine(v == 2 ? on : idle, new Point(xa, prevY), new Point(xa, y)); prevY = y; if (v != 2) { g.DrawLine(idle, new Point(xa, y), new Point(xb, y)); continue; }
                        StreamGeometry line = new StreamGeometry(); using (StreamGeometryContext c = line.Open())
                        {
                            c.BeginFigure(new Point(xa, y), false, false); for (int j = (int)(a / cell - first) + 1; j < n && (first + j) * cell < b; j++) { double d = float.IsNaN(bins[j]) ? 0 : Math.Max(-1, Math.Min(1, bins[j])); c.LineTo(new Point(((first + j) * cell - from) * per, y - d * lane * 0.27), true, false); }
                            c.LineTo(new Point(xb, y), true, false);
                        }
                        line.Freeze(); if (Glow > 0) { g.DrawGeometry(null, halo, line); g.DrawGeometry(null, mist, line); } g.DrawGeometry(null, on, line);
                    }
                    heads[k] = prevY;
                }
                g.Pop();
            }
            to.Clear(); to.Render(sheet);
        }
    }
}
