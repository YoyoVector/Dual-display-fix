// 雙螢幕自動恢復：直接貼圖的畫面。
// 動畫區由程式自行合成後貼到子視窗，不經過 WPF 的軟體合成（那會每次重畫底圖與漸層，耗用高出數倍）。
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DualDisplay
{
    public unsafe class Surface : HwndHost
    {
        [StructLayout(LayoutKind.Sequential)] struct BMI { public int Size, Width, Height; public short Planes, Bits; public int Compression, Image, XP, YP, Used, Important, Pad; }
        [StructLayout(LayoutKind.Sequential)] struct PS { public IntPtr Dc; public int Erase, L, T, R, B, Restore, Inc; public fixed byte Reserved[32]; }
        [StructLayout(LayoutKind.Sequential)] struct RC { public int L, T, R, B; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr h, out PS p);
        [DllImport("user32.dll")] static extern bool EndPaint(IntPtr h, ref PS p);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RC r);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BMI b, uint use, out IntPtr bits, IntPtr sec, uint off);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int sx, int sy, int op);
        [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int sx, int sy, int sw, int sh, int op);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int m);

        IntPtr hwnd, dc, dib, old; public int W, H; public int* Pixels;

        public Surface() { Focusable = false; IsHitTestVisible = false; }
        protected override HandleRef BuildWindowCore(HandleRef parent) { hwnd = CreateWindowEx(0, "static", "", 0x40000000 | 0x10000000, 0, 0, 1, 1, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero); if (hwnd == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(); return new HandleRef(this, hwnd); }
        protected override void DestroyWindowCore(HandleRef h) { hwnd = IntPtr.Zero; DestroyWindow(h.Handle); Free(); }

        void Free() { if (dc != IntPtr.Zero) { SelectObject(dc, old); DeleteObject(dib); DeleteDC(dc); } dc = dib = IntPtr.Zero; Pixels = null; W = H = 0; }
        public void Fit(int w, int h)
        {
            if (w == W && h == H && Pixels != null) return; Free(); BMI b = new BMI(); b.Size = 40; b.Width = w; b.Height = -h; b.Planes = 1; b.Bits = 32; IntPtr bits; dc = CreateCompatibleDC(IntPtr.Zero); dib = CreateDIBSection(dc, ref b, 0, out bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero) { DeleteDC(dc); dc = IntPtr.Zero; throw new OutOfMemoryException("CreateDIBSection"); } old = SelectObject(dc, dib); Pixels = (int*)bits; W = w; H = h;
        }
        void Blit(IntPtr to) { if (dc == IntPtr.Zero) return; RC r; GetClientRect(hwnd, out r); if (r.R == W && r.B == H) BitBlt(to, 0, 0, W, H, dc, 0, 0, 0xCC0020); else { SetStretchBltMode(to, 3); StretchBlt(to, 0, 0, r.R, r.B, dc, 0, 0, W, H, 0xCC0020); } } // 調整視窗大小的瞬間先縮放舊圖
        // 目前在螢幕上的實際像素大小
        public void Target(out int w, out int h) { RC r; if (hwnd == IntPtr.Zero || !GetClientRect(hwnd, out r)) { w = h = 0; return; } w = r.R; h = r.B; }
        public bool Misfit { get { int w, h; Target(out w, out h); return w > 40 && h > 40 && (w != W || h != H); } }
        public void Present() { if (hwnd == IntPtr.Zero) return; IntPtr d = GetDC(hwnd); if (d == IntPtr.Zero) return; Blit(d); ReleaseDC(hwnd, d); }
        protected override IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x000F) { PS p; Blit(BeginPaint(h, out p)); EndPaint(h, ref p); handled = true; return IntPtr.Zero; } if (msg == 0x0014) { handled = true; return (IntPtr)1; } if (msg == 0x0084) { handled = true; return (IntPtr)(-1); }
            return base.WndProc(h, msg, w, l, ref handled);
        }
        public BitmapSource Shot(double dpi) { BitmapSource b = BitmapSource.Create(W, H, dpi, dpi, PixelFormats.Bgr32, null, (IntPtr)Pixels, W * H * 4, W * 4); b.Freeze(); return b; } // 供 --preview 存圖

        // 把底圖畫成像素：視窗底色加上圓角面板。area 是面板在視窗內的位置
        public static int[] Backdrop(Brush window, Size whole, Brush panel, double radius, Rect area, double s, int w, int h)
        {
            DrawingVisual v = new DrawingVisual(); using (DrawingContext g = v.RenderOpen()) { g.PushTransform(new TranslateTransform(-area.X, -area.Y)); g.DrawRectangle(window, null, new Rect(whole)); g.Pop(); g.DrawRoundedRectangle(panel, null, new Rect(0, 0, area.Width, area.Height), radius, radius); }
            RenderTargetBitmap b = new RenderTargetBitmap(w, h, 96 * s, 96 * s, PixelFormats.Pbgra32); b.Render(v); int[] p = new int[w * h]; b.CopyPixels(p, w * 4, 0); return p;
        }
        public static int Over(int top, int under) { int k = 256 - (int)((uint)top >> 24) - (((uint)top >> 24) > 127 ? 1 : 0); if (k < 0) k = 0; return top + ((((under & 0xFF00FF) * k >> 8) & 0xFF00FF) | (((under & 0xFF00) * k >> 8) & 0xFF00)); }
    }
}