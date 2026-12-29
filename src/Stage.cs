// 雙螢幕自動恢復：螢幕排列圖的光影（有發光效果的主題使用）。
// 每個螢幕逐像素計算後畫進同一張圖：玻璃面、外框、光暈、流動的光與擴散的波紋。
// 使用中的螢幕，光的位置由實測的累計畫面數推動；量不到畫面時光會停住並變暗。
using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;

namespace DualDisplay
{
    public enum Mood { Off, Idle, Wait, Busy, On } // 未連接、未啟用、稍後啟用、啟用中、使用中

    public unsafe class Glass
    {
        struct Inner { public int At; public float Fill, Soft, Grain, Glow, Rim, Cover, Noise; public ushort U, T, Near, Far; }
        struct Plain { public int At, Fill; public float Glow, Light, Rest; public ushort U, T, Near, Far; } // 不含外框的內部像素，走較快的計算
        struct Outer { public int At; public float Glow, Noise; public ushort U, Near, Far; }

        const int Turn = 2048, Reach = 4096; public const double Rim = 21; const double SweepAhead = 16, SweepBehind = 78; // Rim：外圍光暈的寬度
        public const double SweepFrames = 240, LapFrames = 360; // 光帶每 240 個畫面掃過一次，外框的光每 360 個畫面繞一圈
        static readonly float[] comet = new float[Turn], sweep = new float[Reach * 2], ring = new float[Reach * 2];

        public Meter Source; public double Offset; public bool Demo; // Demo 只供預覽使用
        Inner[] inner, edge; Plain[] plain; Outer[] outer; readonly int[] ramp = new int[1024], halo = new int[256]; readonly float[] filled = new float[4], toned = new float[3]; bool still; float[] dash = new float[Turn]; double sc, tEnd; string shape = "";
        readonly float[] now = new float[9], goal = new float[9]; float body, bodyGoal, light, solid, live; Mood mood; bool born; // now：光、底、框的顏色
        double phase, clock, march, start = double.NaN; bool far;

        static Glass()
        {
            for (int i = 0; i < Turn; i++) { double d = (i % (Turn / 2)) / (double)Turn, a = 0.5 - d; comet[i] = (float)Math.Max(Math.Exp(-d / 0.09), Math.Exp(-a * a / (0.034 * 0.034))); } // 兩道對稱的光，頭亮尾長
            for (int i = 0; i < Reach * 2; i++) { double d = (i - Reach) / 4.0; sweep[i] = (float)Math.Exp(-(d > 0 ? d * d / (SweepAhead * SweepAhead) : d * d / (SweepBehind * SweepBehind))); ring[i] = (float)Math.Exp(-(d > 0 ? d * d / (13.0 * 13) : d * d / (46.0 * 46))); }
        }
        static double Clamp(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }

        // 依大小與螢幕縮放比例，先算好每個像素不會變動的部分。pattern：0 像素點、1 掃描線、2 極光。cx、cy 是共同波源相對於本螢幕中心的位置
        public void Shape(double w, double h, double scale, int pattern, double cx, double cy, int ox, int oy, int sw, int sh)
        {
            string key = w + "," + h + "," + scale + "," + pattern + "," + cx + "," + cy + "," + ox + "," + oy + "," + sw + "," + sh; if (key == shape) return; shape = key; sc = scale;
            int W = (int)Math.Round(w * sc), H = (int)Math.Round(h * sc), m = (int)Math.Round(Rim * sc); int pw = W + 2 * m, ph = H + 2 * m; ox -= m; oy -= m; filled[0] = toned[0] = -1; still = false;
            Inner[] a = new Inner[pw * ph]; Outer[] b = new Outer[pw * ph]; int na = 0, nb = 0; double hw = W / 2.0, hh = H / 2.0, r = 8 * sc, R = Math.Min(hw, hh) * 0.98, la = 2 * (hw - R), lb = 2 * (hh - R), lc = 2 * R, all = 2 * la + 2 * lb + 4 * lc, line = 1.7 * sc; Random rnd = new Random(7); tEnd = h + 0.32 * w;
            int q = Math.Max(4, (int)Math.Round((pattern == 1 ? 2.7 : 4.6) * sc)); double size = pattern == 1 ? q * 0.5 : Math.Max(1.6, 1.75 * sc); float[] cell = new float[1024]; for (int i = 0; i < 1024; i++) cell[i] = (float)(0.5 + 0.5 * rnd.NextDouble());
            for (int y = 0; y < ph; y++) for (int x = 0; x < pw; x++)
                {
                    if (ox + x < 0 || ox + x >= sw || oy + y < 0 || oy + y >= sh) continue;
                    double px = x + 0.5 - m - hw, py = y + 0.5 - m - hh, ax = Math.Abs(px), ay = Math.Abs(py), qx = ax - (hw - r), qy = ay - (hh - r), d = Math.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0)) + Math.Min(Math.Max(qx, qy), 0) - r; if (d >= m) continue;
                    double kx = ax - (hw - R), ky = ay - (hh - R), u; // 沿著外框的位置，0 到 all
                    if (kx > 0 && ky > 0)
                    {
                        double f = ky < kx ? ky / kx / 2 : 1 - kx / ky / 2; // 0 在側邊，1 在上下邊
                        u = px > 0 ? (py < 0 ? la + lc * (1 - f) : la + lc + lb + lc * f) : (py > 0 ? la + 2 * lc + lb + la + lc * (1 - f) : 2 * la + 3 * lc + 2 * lb + lc * f);
                    }
                    else if (kx > ky) u = px > 0 ? la + lc + py + hh - R : 2 * la + 3 * lc + lb + hh - R - py; else u = py < 0 ? px + hw - R : la + 2 * lc + lb + hw - R - px;
                    ushort iu = (ushort)((int)(u / all * Turn) & (Turn - 1)), near = (ushort)Math.Min(Reach - 1, Math.Sqrt(px * px + py * py) / sc * 4), away = (ushort)Math.Min(Reach - 1, Math.Sqrt((px / sc - cx) * (px / sc - cx) + (py / sc - cy) * (py / sc - cy)) * 4); float noise = (float)rnd.NextDouble(); double e = Math.Max(0, d) / m, halo = (0.62 * Math.Exp(-Math.Max(0, d) / (3.2 * sc)) + 0.38 * Math.Exp(-Math.Max(0, d) / (11 * sc))) * (1 - e) * (1 - e);
                    if (d >= 0.5) { if (halo < 0.002) continue; Outer z = new Outer(); z.At = (oy + y) * sw + ox + x; z.Glow = (float)halo; z.Noise = noise; z.U = iu; z.Near = near; z.Far = away; b[nb++] = z; continue; }
                    Inner p = new Inner(); double yn = (y - m) / (double)H, text = 1 - 0.78 * Math.Exp(-Math.Pow(px / (66 * sc), 4) - Math.Pow(py / (34 * sc), 4)), grain; int gx = x - m, gy = y - m;
                    if (pattern == 0) { double ex = Math.Abs(gx % q + 0.5 - q / 2.0), ey = Math.Abs(gy % q + 0.5 - q / 2.0); grain = Clamp(size / 2 + 0.5 - ex) * Clamp(size / 2 + 0.5 - ey) * cell[(gx / q * 73 + gy / q * 151) & 1023]; }
                    else if (pattern == 1) grain = Clamp(size / 2 + 0.5 - Math.Abs(gy % q + 0.5 - q / 2.0)) * 0.62;
                    else { double v = gx / sc; double c = 0.5 + 0.5 * Math.Sin(v * 0.075 + 2.1 * Math.Sin(v * 0.021 + gy / sc * 0.012)); grain = 0.12 + 0.6 * c * c; } // 直向的光幕
                    p.At = (oy + y) * sw + ox + x; p.Fill = (float)(1.28 - 0.56 * yn + 0.12 * Clamp(-(px / hw + py / hh) / 2)); p.Soft = (float)text; p.Grain = (float)(grain * text); p.Glow = (float)(0.7 * Math.Exp(Math.Min(0, d) / (4.5 * sc)) + 0.3 * Math.Exp(Math.Min(0, d) / (13 * sc))); p.Rim = (float)Clamp(0.5 + line / 2 - Math.Abs(d + line / 2)); p.Cover = (float)Clamp(0.5 - d); p.Noise = noise; p.U = iu; p.T = (ushort)Math.Min(Reach - 1, ((y - m) / sc + 0.32 * (x - m) / sc) * 4 < 0 ? 0 : ((y - m) / sc + 0.32 * (x - m) / sc) * 4); p.Near = near; p.Far = away; a[na++] = p;
                }
            Array.Resize(ref a, na); Array.Resize(ref b, nb); inner = a; outer = b; edge = Array.FindAll(a, delegate(Inner v) { return v.Rim > 0 || v.Cover < 1; }); Inner[] rest = Array.FindAll(a, delegate(Inner v) { return !(v.Rim > 0 || v.Cover < 1); }); plain = new Plain[rest.Length];
            for (int i = 0; i < rest.Length; i++) { Inner v = rest[i]; Plain z = new Plain(); z.At = v.At; z.Glow = v.Glow; z.Light = 0.17f * v.Soft + 0.62f * v.Grain; z.U = v.U; z.T = v.T; z.Near = v.Near; z.Far = v.Far; plain[i] = z; }
            int n = (int)Math.Round(all / sc / 9); for (int i = 0; i < Turn; i++) { double f = i * n / (double)Turn % 1; dash[i] = (float)Clamp(0.5 + (0.29 - Math.Abs(f - 0.5)) * 9 * sc); }
        }

        static void Put(float[] to, int at, Color c) { to[at] = c.R; to[at + 1] = c.G; to[at + 2] = c.B; }
        public void Set(Mood m, Color tone, Color fill, Color rim, double delay)
        {
            Put(goal, 0, tone); Put(goal, 3, fill); Put(goal, 6, rim); still = false; bodyGoal = m == Mood.Off ? 0 : 1; bool on = m == Mood.On && mood != Mood.On; mood = m;
            if (!born) { born = true; Array.Copy(goal, now, 9); body = bodyGoal; solid = m >= Mood.Busy ? 1 : 0; } if (on) { far = false; start = clock + delay; }
        }
        public void Wave() { far = true; start = clock; still = false; } // 從筆電螢幕出發，依實際位置穿過三台螢幕

        // 沒有動畫時（Windows 已關閉動畫效果）：直接畫出最後的樣子
        public void Still() { Array.Copy(goal, now, 9); body = bodyGoal; solid = mood >= Mood.Busy ? 1 : 0; light = mood >= Mood.Busy ? 1 : 0; live = 0; start = double.NaN; still = true; }
        public bool Quiet { get { return still || outer == null; } }

        public void Step(double dt)
        {
            if (outer == null || still) return; clock += dt; double hz = Source == null ? 0 : Source.Hz; bool lit = mood >= Mood.Busy;
            if (hz > 0) { phase += hz * dt; if (!Demo) { double real = Source.Position(), miss = real - phase; phase = Math.Abs(miss) > 30 ? real : phase + miss * Math.Min(1, dt * 4); } }
            float k = (float)(1 - Math.Exp(-dt / 0.16)), slow = (float)(1 - Math.Exp(-dt / 0.45)); for (int i = 0; i < 9; i++) now[i] += (goal[i] - now[i]) * k; body += (bodyGoal - body) * k; light += ((lit ? 1 : 0) - light) * slow; solid += ((lit ? 1 : 0) - solid) * k; live += ((mood == Mood.Busy || (mood == Mood.On && hz > 0) ? 1 : 0) - live) * slow; if (mood == Mood.Wait) march += dt * 9;
            if (mood < Mood.Wait && light < 0.002f && solid < 0.002f && Math.Abs(body - bodyGoal) < 0.002f) still = true; // 沒有光的螢幕，變化結束後就不必再重畫
        }

        public void Draw(int* pix)
        {
            if (outer == null) return; bool busy = mood == Mood.Busy; double turn = busy ? clock / 1.5 : (phase + Offset) / LapFrames, c = ((phase + Offset) / SweepFrames) % 1; c = 0.45 * c + 0.55 * c * c * (3 - 2 * c);
            int head = (int)((turn - Math.Floor(turn)) * Turn), at = (int)((-SweepAhead * 2.4 + c * (tEnd + SweepAhead * 2.4 + SweepBehind * 2.4)) * 4), step = (int)march; float sweepUp = busy ? 0 : light * live, ringUp = 0, flash = 0; int wave = 0; bool away = far;
            double t = clock - start; if (t >= 0) { double life = far ? 1.7 : 1.0; if (t < life) { ringUp = (float)Math.Pow(1 - t / life, 1.4); wave = (int)(t * (far ? 380 : 260) * 4); if (!far) flash = (float)(0.13 * Math.Exp(-t / 0.2)); } else start = double.NaN; }
            if (busy) { double b = clock % 1.35 / 1.35; ringUp = (float)(0.75 * Math.Sin(Math.PI * Math.Min(1, b * 1.15))); wave = (int)(b * 210 * 4); away = false; } // 啟用中：由中心向外擴散
            float tr = now[0], tg = now[1], tb = now[2], fr = now[3] * body, fg = now[4] * body, fb = now[5] * body, er = now[6], eg = now[7], eb = now[8], run = light * live, breath = (float)(0.9 + 0.1 * Math.Cos(c * Math.PI * 2)), gBase = light * (0.24f + 0.10f * live) * breath, gRun = run * 0.72f, iBase = light * 0.2f, iRun = run * 0.42f, faint = light * 0.075f, white = run * 0.62f, dashes = 1 - solid; if (wave > Reach) { wave = Reach; ringUp = 0; }
            bool any = ringUp > 0.002f; ringUp = any ? ringUp : 0; if (Math.Abs(tr - toned[0]) + Math.Abs(tg - toned[1]) + Math.Abs(tb - toned[2]) > 0.3f) // 光的強度對應的顏色，先算成表
            {
                toned[0] = tr; toned[1] = tg; toned[2] = tb; for (int i = 0; i < 1024; i++) { float l = i / 640f, hot = l > 0.6f ? (l - 0.6f) * 120 : 0; ramp[i] = Math.Min(255, (int)(tr * l + hot)) << 16 | Math.Min(255, (int)(tg * l + hot)) << 8 | Math.Min(255, (int)(tb * l + hot)); }
                for (int i = 0; i < 256; i++) { float g = i / 255f; halo[i] = i << 24 | (int)(tr * g) << 16 | (int)(tg * g) << 8 | (int)(tb * g); }
            }
            bool quick = body > 0.998f; if (quick && Math.Abs(fr - filled[0]) + Math.Abs(fg - filled[1]) + Math.Abs(fb - filled[2]) + Math.Abs(light - filled[3]) * 80 > 0.3f)
            {
                filled[0] = fr; filled[1] = fg; filled[2] = fb; filled[3] = light; int n = 0; for (int i = 0; i < inner.Length; i++) { if (inner[i].Rim > 0 || inner[i].Cover < 1) continue; float f = inner[i].Fill, z = inner[i].Noise; plain[n].Rest = (faint * inner[i].Grain + inner[i].Glow * iBase) * 640 + z * 2.5f; plain[n++].Fill = Math.Min(255, (int)(fr * f + z)) << 16 | Math.Min(255, (int)(fg * f + z)) << 8 | Math.Min(255, (int)(fb * f + z)); }
            }
            {
                fixed (float* cp = comet, sp = sweep, rp = ring) fixed (int* rm = ramp, hl = halo)
                {
                    float* sw0 = sp + Reach - at, rg0 = rp + Reach - wave; gRun *= 255; gBase *= 255; float gRing = ringUp * 0.55f * 255; int top = 242;
                    if (outer.Length > 0) fixed (Outer* first = outer) for (Outer* p = first, end = first + outer.Length; p < end; p++)
                        { float g = p->Glow * (gBase + gRun * cp[(head - p->U) & (Turn - 1)] + (any ? gRing * rg0[away ? p->Far : p->Near] : 0)) + p->Noise; int i = (int)g; if (i == 0) continue; if (i > top) i = top; int u = pix[p->At], k = 256 - i; pix[p->At] = hl[i] + ((((u & 0xFF00FF) * k >> 8) & 0xFF00FF) | (((u & 0xFF00) * k >> 8) & 0xFF00)); }
                    gRun /= 255; gBase /= 255;
                    if (quick && plain.Length > 0) fixed (Plain* first = plain) for (Plain* p = first, end = first + plain.Length; p < end; p++)
                        {
                            float l = sweepUp * sw0[p->T]; if (any) l += ringUp * rg0[away ? p->Far : p->Near]; l = l * p->Light + p->Glow * iRun * cp[(head - p->U) & (Turn - 1)] + flash;
                            int i = (int)(l * 640 + p->Rest), c1 = rm[i > 1023 ? 1023 : i], c2 = p->Fill, rb = (c1 & 0xFF00FF) + (c2 & 0xFF00FF), gg = (c1 & 0xFF00) + (c2 & 0xFF00); // 分量相加並限制在 255 以內
                            if (((rb & 0x1000100) | (gg & 0x10000)) != 0) { if ((rb & 0x1000000) != 0) rb = rb & 0xFFFF | 0xFF0000; if ((rb & 0x100) != 0) rb = rb & 0xFF0000 | 0xFF; if ((gg & 0x10000) != 0) gg = 0xFF00; } pix[p->At] = unchecked((int)0xFF000000) | rb | gg;
                        }
                    Inner[] list = quick ? edge : inner; if (list.Length > 0) fixed (Inner* first = list) for (Inner* p = first, end = first + list.Length; p < end; p++)
                        {
                            float cm = cp[(head - p->U) & (Turn - 1)], mv = sweepUp * sw0[p->T] + ringUp * rg0[away ? p->Far : p->Near];
                            float l = p->Glow * (iBase + iRun * cm) + mv * (0.17f * p->Soft + 0.62f * p->Grain) + faint * p->Grain + flash, hot = l > 0.6f ? (l - 0.6f) * 120 : 0, f = p->Fill, r = fr * f + tr * l + hot, g = fg * f + tg * l + hot, b = fb * f + tb * l + hot, a = body + l * (1 - body), e = p->Rim;
                            if (e > 0) { if (dashes > 0.01f) e *= solid + dashes * dash[(p->U + step) & (Turn - 1)]; float v = cm * white, s = 1 - e; r = r * s + (er + (255 - er) * v) * e; g = g * s + (eg + (255 - eg) * v) * e; b = b * s + (eb + (255 - eb) * v) * e; a = a * s + e; }
                            float w = p->Cover; if (w < 1) { float h = (1 - w) * (gBase + gRun * cm); r = r * w + tr * h; g = g * w + tg * h; b = b * w + tb * h; a = a * w + h; }
                            a = a > 1 ? 255 : a * 255; float n = p->Noise; int A = (int)(a + n), X = (int)(r + n), Y = (int)(g + n), Z = (int)(b + n); if (A > 255) A = 255; if (X > A) X = A; if (Y > A) Y = A; if (Z > A) Z = A; pix[p->At] = Surface.Over(A << 24 | X << 16 | Y << 8 | Z, pix[p->At]);
                        }
                }
            }
        }
    }

    // 整塊排列圖：底圖、三個螢幕與文字合成一張，再貼到視窗上
    public unsafe class Stage
    {
        public readonly Surface View = new Surface(); public readonly Glass[] Glass = { new Glass(), new Glass(), new Glass() }; int[] back = new int[0], letterAt = new int[0], letter = new int[0]; bool drawn;

        // words 只含文字，沒有背景
        public void Compose(int w, int h, double s, int[] backdrop, Visual words)
        {
            View.Fit(w, h); back = backdrop; RenderTargetBitmap b = new RenderTargetBitmap(w, h, 96 * s, 96 * s, PixelFormats.Pbgra32); b.Render(words); int[] p = new int[w * h]; b.CopyPixels(p, w * 4, 0); int n = 0; for (int i = 0; i < p.Length; i++) if (p[i] != 0) n++;
            letterAt = new int[n]; letter = new int[n]; n = 0; for (int i = 0; i < p.Length; i++) if (p[i] != 0) { letterAt[n] = i; letter[n++] = p[i]; } drawn = false;
        }
        public void Step(double dt)
        {
            if (View.Pixels == null || back.Length != View.W * View.H) return; bool quiet = drawn; foreach (Glass g in Glass) quiet &= g.Quiet; if (quiet) return; foreach (Glass g in Glass) if (dt > 0) g.Step(dt);
            System.Runtime.InteropServices.Marshal.Copy(back, 0, (IntPtr)View.Pixels, back.Length); foreach (Glass g in Glass) g.Draw(View.Pixels); for (int i = 0; i < letter.Length; i++) View.Pixels[letterAt[i]] = Surface.Over(letter[i], View.Pixels[letterAt[i]]); drawn = true; View.Present();
        }
    }
}
