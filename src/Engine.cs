// 雙螢幕自動恢復：核心引擎（不含介面）
// 原理：Windows 同時啟用三個畫面時，Hub 的影像輸出可能反覆中斷。改成先啟用「筆電螢幕＋Hub」，穩定後再加開筆電 HDMI。
// 只使用 Windows 內建的顯示設定功能，不需管理員權限，也不使用 SDC_SAVE_TO_DATABASE（不存成 Windows 預設值）。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DualDisplay
{
    public enum Phase { Watching, Step1, Step2, Retrying, Paused }

    public class Screen
    {
        public uint Id; public string Model; public int X, Y, W, H, Rot; public bool Connected, Active;
        // Model 是螢幕回報的型號，沒有時使用通稱。名稱在讀取時才決定，所以可以隨時切換語言
        public string Name { get { return Model ?? (Id == Engine.PANEL ? Lang.T("筆電螢幕", "Laptop screen") : Lang.T("外接螢幕", "External display")); } }
        public string Port { get { return Id == Engine.PANEL ? Lang.T("內建", "Built-in") : Id == Engine.HUB ? "Hub" : Lang.T("筆電 HDMI", "Laptop HDMI"); } }
        public long Adapter; public uint SourceId; public int SigW, SigH; public double Hz, PixelMHz; // 目前輸出的訊號
        public int DeskW { get { return Rot == 2 || Rot == 4 ? H : W; } }
        public int DeskH { get { return Rot == 2 || Rot == 4 ? W : H; } }
    }

    // Kind: 0 = 一般, 1 = 正常／完成, 2 = 處理中, 3 = 需要注意
    public class Entry { public DateTime Time; public string Zh, En; public int Kind; public string Text { get { return Lang.T(Zh, En); } } }

    // 狀態變化，順序為筆電、Hub、筆電 HDMI。0 = 未連接, 1 = 已連接未啟用, 2 = 使用中
    public class Change { public long Tick; public byte[] State; public bool Busy; }

    public static class Engine
    {
        // 輸出編號只適用於作者的筆電，換電腦一定要改（查詢方式見 README）。依序為：內建螢幕、先啟用的 Hub、最後啟用的筆電 HDMI
        public const uint PANEL = 8388688, HUB = 8259, NATIVE = 4145;
        const uint NONE = 0xFFFFFFFF, VALIDATE = 0x20 | 0x40 | 0x400, APPLY = 0x20 | 0x80 | 0x400;
        const double SettleSeconds = 4, ConfirmSeconds = 6;
        public const string FailedZh = "連續 3 次沒有成功，先保留筆電和 Hub 的畫面。若仍閃爍，請拔掉筆電側邊的 HDMI 線。", FailedEn = "Failed 3 times in a row, so only the laptop and hub displays stay on. If they still flicker, unplug the laptop's HDMI cable.";

        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint f, out uint np, out uint nm);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint f, ref uint np, byte[] p, ref uint nm, byte[] m, IntPtr t);
        [DllImport("user32.dll")] static extern int SetDisplayConfig(uint np, byte[] p, uint nm, byte[] m, uint flags);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] packet);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_ID_List_SizeW(out uint len, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_ID_ListW(string filter, char[] buf, uint len, uint flags);

        class P
        {
            public byte[] Path, Src, Tgt;
            public uint Id { get { return BitConverter.ToUInt32(Path, 28); } }
            public uint SrcId { get { return BitConverter.ToUInt32(Path, 8); } }
            public long Adapter { get { return BitConverter.ToInt64(Path, 20); } }
        }

        static readonly object gate = new object();
        static readonly Dictionary<uint, int[]> layout = new Dictionary<uint, int[]>(); // x, y, 寬, 高, 旋轉（1 橫向, 2 90 度, 3 180 度, 4 270 度）
        static readonly Dictionary<uint, string> names = new Dictionary<uint, string>();
        static readonly List<Entry> entries = new List<Entry>();
        static string logPath, layoutPath; static bool observe;
        static volatile bool hubHere, nativeHere, paused, cancel, force, resumed;
        static volatile int hubLost, arrivals; static long hubLostTick, arrivalTick, allSince;
        static volatile Phase phase = Phase.Watching; static volatile Screen[] screens = new Screen[0]; static volatile int version, toolFixes, windowsFixes;
        static double progress, checkMs; static long checks, recoverStart, recoverOn; static double lastRecover;
        static readonly List<Change> history = new List<Change>();

        public static Phase CurrentPhase { get { Phase p = phase; return paused && p == Phase.Watching ? Phase.Paused : p; } }
        public static Screen[] Screens { get { return screens; } }
        public static double Progress { get { return Interlocked.CompareExchange(ref progress, 0, 0); } }
        public static int Version { get { return version; } }
        public static int ToolFixes { get { return toolFixes; } }
        public static int WindowsFixes { get { return windowsFixes; } }
        public static bool Paused { get { return paused; } }
        public static bool BothConnected { get { return hubHere && nativeHere; } }
        public static DateTime AllSince { get { long t = Interlocked.Read(ref allSince); return t == 0 ? DateTime.MinValue : new DateTime(t); } }
        public static Entry[] Entries { get { lock (entries) return entries.ToArray(); } }

        public static long Checks { get { return Interlocked.Read(ref checks); } }
        public static double CheckMs { get { return Interlocked.CompareExchange(ref checkMs, 0, 0); } }
        public static double LastRecover { get { return Interlocked.CompareExchange(ref lastRecover, 0, 0); } }
        public static bool RecoverAllOn { get { return Interlocked.Read(ref recoverOn) != 0; } }
        // 從開始處理到三個畫面全亮的秒數，處理中會持續增加
        public static double RecoverSeconds { get { long a = Interlocked.Read(ref recoverStart), b = Interlocked.Read(ref recoverOn); return a == 0 ? 0 : ((b == 0 ? DateTime.Now.Ticks : b) - a) / 1e7; } }
        public static Change[] History { get { lock (history) return history.ToArray(); } }

        static void Record()
        {
            Screen[] s = screens; byte[] v = new byte[3]; for (int i = 0; i < 3; i++) { bool here = i == 0 ? s.Length == 3 && s[0].Connected : i == 1 ? hubHere : nativeHere; v[i] = (byte)(!here ? 0 : s.Length == 3 && s[i].Active ? 2 : 1); } bool busy = phase != Phase.Watching;
            lock (history)
            {
                Change l = history.Count == 0 ? null : history[history.Count - 1]; if (l != null && l.Busy == busy && l.State[0] == v[0] && l.State[1] == v[1] && l.State[2] == v[2]) return;
                Change c = new Change(); c.Tick = DateTime.Now.Ticks; c.State = v; c.Busy = busy; history.Add(c); long old = DateTime.Now.AddSeconds(-90).Ticks; while (history.Count > 2 && history[1].Tick < old) history.RemoveAt(0);
            }
        }

        public static void RecoverNow() { force = true; }
        public static void SetPaused(bool on)
        {
            if (paused == on) return; if (on) { if (phase != Phase.Watching) cancel = true; paused = true; Say("已暫停監看。", "Watching paused.", 0); } else { paused = false; resumed = true; Say("繼續監看。", "Watching resumed.", 0); }
        }

        // ---------- 紀錄 ----------
        public static void Log(string s)
        {
            if (observe) return;
            lock (gate) { try { if (File.Exists(logPath) && new FileInfo(logPath).Length > 500000) File.Delete(logPath); File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + s + "\r\n", Encoding.UTF8); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
        static void Say(string zh, string en, int kind)
        {
            Entry e = new Entry(); e.Time = DateTime.Now; e.Zh = zh; e.En = en; e.Kind = kind;
            lock (entries) { entries.Insert(0, e); if (entries.Count > 80) entries.RemoveAt(80); } version++; Log(e.Text);
        }
        static double Since(long tick) { return (DateTime.Now.Ticks - tick) / 1e7; }

        // ---------- 讀取與套用顯示設定 ----------
        static void Put(byte[] b, int o, uint v) { BitConverter.GetBytes(v).CopyTo(b, o); }
        static byte[] Cut(byte[] b, int o, int n) { byte[] r = new byte[n]; Array.Copy(b, o, r, 0, n); return r; }

        static List<P> Query(uint flag)
        {
            for (int k = 0; k < 8; k++)
            {
                uint np, nm; if (GetDisplayConfigBufferSizes(flag, out np, out nm) != 0) { Thread.Sleep(25); continue; }
                np += 4; nm += 8; byte[] p = new byte[np * 72], m = new byte[nm * 64];
                if (QueryDisplayConfig(flag, ref np, p, ref nm, m, IntPtr.Zero) != 0) { Thread.Sleep(25); continue; }
                List<P> l = new List<P>();
                for (int i = 0; i < np; i++)
                {
                    P x = new P(); x.Path = Cut(p, i * 72, 72); uint s = BitConverter.ToUInt32(x.Path, 12), t = BitConverter.ToUInt32(x.Path, 32);
                    if (s < nm) x.Src = Cut(m, (int)s * 64, 64); if (t < nm) x.Tgt = Cut(m, (int)t * 64, 64); l.Add(x);
                }
                return l;
            }
            return new List<P>();
        }

        static int Send(List<P> l, uint flags)
        {
            List<byte> p = new List<byte>(), m = new List<byte>(); uint n = 0;
            foreach (P x in l)
            {
                byte[] q = (byte[])x.Path.Clone(); Put(q, 12, NONE); Put(q, 32, NONE); Put(q, 68, 1);
                if (x.Src != null) { Put(q, 12, n++); m.AddRange(x.Src); }
                if (x.Tgt != null) { Put(q, 32, n++); m.AddRange(x.Tgt); }
                p.AddRange(q);
            }
            return SetDisplayConfig((uint)l.Count, p.ToArray(), n, m.ToArray(), flags);
        }

        static P Find(List<P> l, uint id) { foreach (P x in l) if (x.Id == id) return x; return null; }
        static bool Only(List<P> l, params uint[] ids) { if (l.Count != ids.Length) return false; foreach (uint i in ids) if (Find(l, i) == null) return false; return true; }
        static bool AllOn(List<P> l) { return Only(l, PANEL, HUB, NATIVE); }

        static int[] Spot(uint id, long adapter)
        {
            lock (layout) { int[] v; if (layout.TryGetValue(id, out v)) return (int[])v.Clone(); }
            int w = 1920, h = 1080; byte[] q = new byte[80]; Put(q, 0, 3); Put(q, 4, 80); BitConverter.GetBytes(adapter).CopyTo(q, 8); Put(q, 16, id); // 查詢螢幕的建議解析度
            if (adapter != 0 && DisplayConfigGetDeviceInfo(q) == 0 && BitConverter.ToInt32(q, 20) > 0) { w = BitConverter.ToInt32(q, 20); h = BitConverter.ToInt32(q, 24); }
            return id == HUB ? new int[] { 0, -h, w, h, 1 } : id == NATIVE ? new int[] { -w, 0, w, h, 1 } : new int[] { 0, 0, w, h, 1 };
        }

        static string NameOf(uint id, long adapter)
        {
            if (id == PANEL) return null; string s; lock (names) if (names.TryGetValue(id, out s)) return s;
            byte[] q = new byte[420]; Put(q, 0, 2); Put(q, 4, 420); BitConverter.GetBytes(adapter).CopyTo(q, 8); Put(q, 16, id);
            if (DisplayConfigGetDeviceInfo(q) != 0) return null; s = Encoding.Unicode.GetString(q, 36, 128); int z = s.IndexOf('\0'); if (z >= 0) s = s.Substring(0, z); s = s.Trim(); if (s.Length == 0) return null; if (q[28] == 0x06 && q[29] == 0xB3 && s.IndexOf("ASUS", StringComparison.OrdinalIgnoreCase) < 0) s = "ASUS " + s; // EDID 廠商代碼 AUS
            lock (names) names[id] = s; return s;
        }

        // 組出指定畫面的設定。已啟用的畫面沿用目前的訊號，避免重新啟動。rebuild 指定的畫面一律重新組（檢查用）。
        static List<P> Build(uint rebuild, params uint[] ids)
        {
            List<P> on = Query(2), all = null, r = new List<P>(); P panel = Find(on, PANEL); if (panel == null) return null; long ad = panel.Adapter;
            foreach (uint id in ids)
            {
                P x = Find(on, id); if (id == rebuild || x == null || x.Src == null) continue;
                P c = new P(); c.Path = (byte[])x.Path.Clone(); c.Src = (byte[])x.Src.Clone(); c.Tgt = x.Tgt == null ? null : (byte[])x.Tgt.Clone(); r.Add(c);
            }
            foreach (uint id in ids)
            {
                if (Find(r, id) != null) continue; if (all == null) all = Query(1); P pick = null;
                foreach (P x in all)
                {
                    if (x.Id != id || x.Adapter != ad || BitConverter.ToInt32(x.Path, 60) == 0) continue;
                    bool used = false; foreach (P y in r) if (y.SrcId == x.SrcId) used = true; if (!used) { pick = x; break; }
                }
                if (pick == null) return null; int[] s = Spot(id, ad); P c = new P(); c.Path = (byte[])pick.Path.Clone(); c.Src = new byte[64];
                Put(c.Src, 0, 1); Put(c.Src, 4, c.SrcId); Array.Copy(c.Path, 0, c.Src, 8, 8); Put(c.Src, 16, (uint)s[2]); Put(c.Src, 20, (uint)s[3]); Put(c.Src, 24, 4);
                Put(c.Path, 40, (uint)s[4]); Put(c.Path, 44, 128); Put(c.Path, 48, 60); Put(c.Path, 52, 1); Put(c.Path, 56, 1); r.Add(c);
            }
            int ox = 0, oy = 0; bool origin = false; foreach (P x in r) { int[] s = Spot(x.Id, ad); if (s[0] == 0 && s[1] == 0) origin = true; }
            if (!origin) { int[] s = Spot(PANEL, ad); ox = s[0]; oy = s[1]; }
            foreach (P x in r) { int[] s = Spot(x.Id, ad); BitConverter.GetBytes(s[0] - ox).CopyTo(x.Src, 28); BitConverter.GetBytes(s[1] - oy).CopyTo(x.Src, 32); }
            return r;
        }

        // ---------- 記住排列 ----------
        static void LoadLayout()
        {
            if (!File.Exists(layoutPath)) return;
            foreach (string line in File.ReadAllLines(layoutPath))
            {
                string[] a = line.Split(','); uint id; int[] v = { 0, 0, 0, 0, 1 }; if (a.Length < 5 || a.Length > 6 || !uint.TryParse(a[0], out id)) continue;
                bool ok = true; for (int i = 0; i < a.Length - 1; i++) ok &= int.TryParse(a[i + 1], out v[i]); if (ok && v[2] > 0 && v[3] > 0 && v[4] >= 1 && v[4] <= 4) lock (layout) layout[id] = v;
            }
        }
        static int[] Place(P x) { return new int[] { BitConverter.ToInt32(x.Src, 28), BitConverter.ToInt32(x.Src, 32), BitConverter.ToInt32(x.Src, 16), BitConverter.ToInt32(x.Src, 20), BitConverter.ToInt32(x.Path, 40) }; }
        static void LearnLayout(List<P> on)
        {
            bool changed = false; List<string> l = new List<string>(); foreach (P x in on) if (x.Src == null) return;
            lock (layout)
            {
                foreach (P x in on) { int[] v = Place(x), o; bool same = layout.TryGetValue(x.Id, out o); for (int i = 0; same && i < 5; i++) same = o[i] == v[i]; if (!same) { layout[x.Id] = v; changed = true; } }
                foreach (KeyValuePair<uint, int[]> k in layout) l.Add(k.Key + "," + String.Join(",", Array.ConvertAll<int, string>(k.Value, delegate(int n) { return n.ToString(); })));
            }
            if (!changed) return; try { File.WriteAllLines(layoutPath, l.ToArray()); Say("已記住目前的螢幕排列。", "Display arrangement saved.", 0); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        // ---------- 背景執行緒 ----------
        static bool Read(out bool h, out bool n)
        {
            h = n = false; uint len; if (CM_Get_Device_ID_List_SizeW(out len, "DISPLAY", 0x101) != 0) return false;
            char[] b = new char[len + 1024]; if (CM_Get_Device_ID_ListW("DISPLAY", b, (uint)b.Length, 0x101) != 0) return false;
            string s = new string(b); h = s.IndexOf("&UID" + HUB + "\0", StringComparison.OrdinalIgnoreCase) >= 0; n = s.IndexOf("&UID" + NATIVE + "\0", StringComparison.OrdinalIgnoreCase) >= 0; return true;
        }

        static void Note(string zh, string en) { if (phase == Phase.Watching) Say(zh, en, 0); else Log("  " + Lang.T(zh, en)); }

        static void Watch()
        {
            Stopwatch clock = new Stopwatch();
            while (true)
            {
                bool h, n; clock.Restart(); bool ok = Read(out h, out n); double ms = clock.Elapsed.TotalMilliseconds, avg = CheckMs; Interlocked.Exchange(ref checkMs, avg == 0 ? ms : avg * 0.95 + ms * 0.05); Interlocked.Increment(ref checks);
                if (ok)
                {
                    if (h != hubHere)
                    {
                        if (!h) { Interlocked.Exchange(ref hubLostTick, DateTime.Now.Ticks); hubLost++; } hubHere = h; if (h) { Interlocked.Exchange(ref arrivalTick, DateTime.Now.Ticks); arrivals++; }
                        if (h) Note("Hub 的螢幕已連接。", "Hub display connected."); else Note("Hub 的螢幕中斷。", "Hub display lost.");
                    }
                    if (n != nativeHere)
                    {
                        nativeHere = n; if (n) { Interlocked.Exchange(ref arrivalTick, DateTime.Now.Ticks); arrivals++; } else lock (names) names.Remove(NATIVE);
                        if (n) Note("筆電 HDMI 的螢幕已連接。", "Laptop HDMI display connected."); else Note("筆電 HDMI 的螢幕已移除。", "Laptop HDMI display removed.");
                    }
                }
                Record(); Thread.Sleep(50);
            }
        }

        static void Snapshot()
        {
            List<P> on = Query(2); if (on.Count == 0) return; P panel = Find(on, PANEL); long ad = panel != null ? panel.Adapter : 0; Screen[] r = new Screen[3]; uint[] ids = { PANEL, HUB, NATIVE };
            for (int i = 0; i < 3; i++)
            {
                P x = Find(on, ids[i]); Screen s = new Screen(); s.Id = ids[i]; s.Active = x != null; s.Connected = ids[i] == PANEL ? x != null : ids[i] == HUB ? hubHere : nativeHere;
                int[] v = x != null && x.Src != null ? Place(x) : Spot(ids[i], ad); s.X = v[0]; s.Y = v[1]; s.W = v[2]; s.H = v[3]; s.Rot = v[4]; s.Adapter = ad;
                if (x != null) { s.SourceId = x.SrcId; if (x.Tgt != null) { uint den = BitConverter.ToUInt32(x.Tgt, 36); s.PixelMHz = BitConverter.ToUInt64(x.Tgt, 16) / 1e6; s.Hz = den == 0 ? 0 : (double)BitConverter.ToUInt32(x.Tgt, 32) / den; s.SigW = BitConverter.ToInt32(x.Tgt, 40); s.SigH = BitConverter.ToInt32(x.Tgt, 44); } }
                s.Model = s.Connected ? NameOf(ids[i], ad) : null; r[i] = s;
            }
            if (!AllOn(on)) Interlocked.Exchange(ref allSince, 0); else Interlocked.CompareExchange(ref allSince, DateTime.Now.Ticks, 0);
            screens = r;
        }
        static void Look() { while (true) { try { Snapshot(); } catch (Exception e) { Log("snapshot error: " + e.Message); } Thread.Sleep(Meter.Enabled ? 150 : 500); } }

        static void SetProgress(double v) { Interlocked.Exchange(ref progress, Math.Max(0, Math.Min(1, v))); }

        // 0 = 三個畫面都已啟用, 1 = 失敗, 2 = 有螢幕被拔除, 3 = 使用者暫停
        static int Recover()
        {
            phase = Phase.Step1; SetProgress(0); cancel = false; DateTime t = DateTime.Now, quiet = DateTime.Now, last = DateTime.MinValue; int lost = hubLost, n = 0; bool first = true;
            while (true)
            {
                if (cancel) return 3; if (!nativeHere) return 2; if (!hubHere && Since(Interlocked.Read(ref hubLostTick)) > 8) return 2; if ((DateTime.Now - t).TotalSeconds > 45 || n >= 15) return 1;
                if (hubLost != lost || !hubHere) { lost = hubLost; quiet = DateTime.Now; }
                bool good = Only(Query(2), PANEL, HUB);
                if (hubHere && (first || !good) && (DateTime.Now - last).TotalMilliseconds > 900)
                {
                    List<P> two = Build(0, PANEL, HUB); int rc = two == null ? -1 : Send(two, APPLY); last = quiet = DateTime.Now; Log("  step 1 apply rc=" + rc); if (rc == 0) { n++; first = false; }
                }
                else if (!good) quiet = DateTime.Now;
                else if (!first && (DateTime.Now - quiet).TotalSeconds >= SettleSeconds) break;
                SetProgress(first || !good ? 0 : (DateTime.Now - quiet).TotalSeconds / SettleSeconds); Thread.Sleep(50);
            }
            phase = Phase.Step2; SetProgress(0); List<P> three = Build(0, PANEL, HUB, NATIVE); int r2 = three == null ? -1 : Send(three, APPLY); Log("  step 2 apply rc=" + r2); if (r2 != 0) return 1; Interlocked.Exchange(ref recoverOn, DateTime.Now.Ticks);
            lost = hubLost; t = DateTime.Now;
            while (true)
            {
                double e = (DateTime.Now - t).TotalSeconds; if (e >= ConfirmSeconds) return 0; SetProgress(e / ConfirmSeconds);
                if (cancel) return 3; if (!nativeHere) return 2; if (hubLost - lost >= 2 || (!hubHere && Since(Interlocked.Read(ref hubLostTick)) > 0.3)) return 1; if (e > 4 && !AllOn(Query(2))) return 1; Thread.Sleep(50);
            }
        }

        static void Loop()
        {
            int handled = arrivals, fails = 0; DateTime wait = DateTime.MinValue, nextLearn = DateTime.MinValue; Say("開始監看。", "Watching started.", 0); bool need = BothConnected && !AllOn(Query(2));
            while (true)
            {
                try
                {
                    Thread.Sleep(60);
                    if (force) { force = false; if (BothConnected) { need = true; fails = 0; wait = DateTime.MinValue; } else Say("兩台外接螢幕都接上後才能恢復。", "Connect both external displays first.", 3); }
                    if (resumed) { resumed = false; handled = arrivals; need = BothConnected && !AllOn(Query(2)); }
                    if (paused && !need) { handled = arrivals; continue; }
                    if (!nativeHere) { need = false; if (phase == Phase.Retrying) phase = Phase.Watching; } if (!hubHere || !nativeHere) continue;
                    double quiet = Since(Interlocked.Read(ref arrivalTick));
                    if (!need && arrivals != handled && quiet > 0.7)
                    {
                        handled = arrivals; List<P> q = Query(2); if (Find(q, PANEL) == null) continue;
                        if (AllOn(q)) { windowsFixes++; Say("Windows 已自行啟用三個畫面，不需處理。", "Windows turned on all three displays by itself.", 1); } else need = true;
                    }
                    if (need && DateTime.Now >= wait)
                    {
                        if (Find(Query(2), PANEL) == null) { wait = DateTime.Now.AddSeconds(2); continue; }
                        Say("開始依序啟用畫面。", "Turning on the displays one by one.", 2); if (fails == 0) Interlocked.Exchange(ref recoverStart, DateTime.Now.Ticks); Interlocked.Exchange(ref recoverOn, 0); int r = Recover(); double took = RecoverSeconds; handled = arrivals; need = false; SetProgress(0);
                        if (r == 0) { fails = 0; toolFixes++; Interlocked.Exchange(ref lastRecover, took); Say("三個畫面都已恢復，" + took.ToString("F1") + " 秒全亮。", "All three displays recovered in " + took.ToString("F1") + " s.", 1); }
                        else if (r == 2) Say("有一台螢幕被拔除，已停止處理。", "A display was unplugged, so recovery stopped.", 0);
                        else if (r == 3) Say("已停止這次恢復。", "Recovery stopped.", 0);
                        else if (++fails < 3) { need = true; wait = DateTime.Now.AddSeconds(2); phase = Phase.Retrying; Say("這次沒有成功，準備重試。", "That did not work. Trying again.", 3); continue; }
                        else { fails = 0; wait = DateTime.Now.AddSeconds(30); List<P> two = Build(0, PANEL, HUB); if (two != null) Send(two, APPLY); handled = arrivals; Say(FailedZh, FailedEn, 3); }
                        phase = Phase.Watching; Interlocked.Exchange(ref recoverStart, 0);
                    }
                    if (!need && quiet > 10 && DateTime.Now > nextLearn) { nextLearn = DateTime.Now.AddSeconds(5); List<P> q = Query(2); if (AllOn(q)) LearnLayout(q); }
                }
                catch (Exception e) { phase = Phase.Watching; need = false; Log("engine error: " + e); Say("發生錯誤，已繼續監看：" + e.Message, "An error occurred; still watching: " + e.Message, 3); Thread.Sleep(1000); }
            }
        }

        static void Spawn(ThreadStart f, string name) { Thread t = new Thread(f); t.IsBackground = true; t.Name = name; t.Start(); }

        public static void Init(string dir, bool observeOnly)
        {
            observe = observeOnly; logPath = Path.Combine(dir, "dual-display-fix.log"); layoutPath = Path.Combine(dir, "layout.txt"); LoadLayout(); bool h, n; Read(out h, out n); hubHere = h; nativeHere = n;
        }

        // observeOnly：只顯示狀態，不切換畫面、不寫檔
        public static void Start() { if (observe) paused = true; try { Snapshot(); } catch (Exception e) { Log("snapshot error: " + e.Message); } Spawn(Watch, "watch"); Spawn(Look, "look"); if (!observe) Spawn(Loop, "loop"); }

        public static string Check()
        {
            StringBuilder s = new StringBuilder(); List<P> on = Query(2); s.AppendLine("connected: hub=" + hubHere + " hdmi=" + nativeHere + "; active=" + on.Count);
            List<P> a = hubHere ? Build(0, PANEL, HUB) : null, b = BothConnected ? Build(NATIVE, PANEL, HUB, NATIVE) : null; P x = b == null ? null : Find(b, NATIVE);
            s.AppendLine("step 1: " + (a == null ? "not available" : "rc=" + Send(a, VALIDATE))); s.AppendLine("step 2: " + (x == null ? "not available" : "rc=" + Send(b, VALIDATE) + " rotation=" + BitConverter.ToInt32(x.Path, 40) + " position=" + BitConverter.ToInt32(x.Src, 28) + "," + BitConverter.ToInt32(x.Src, 32))); return s.ToString();
        }

        // 介面預覽用的假資料，不會接觸系統
        public static void Fake(Screen[] s, Phase p, double prog, DateTime since, Entry[] e, int tool, int windows) { screens = s; phase = p; paused = p == Phase.Paused; if (paused) phase = Phase.Watching; SetProgress(prog); allSince = since == DateTime.MinValue ? 0 : since.Ticks; hubHere = s[1].Connected; nativeHere = s[2].Connected; toolFixes = tool; windowsFixes = windows; long now = DateTime.Now.Ticks; recoverStart = p == Phase.Step1 || p == Phase.Step2 ? now - 63000000 : 0; recoverOn = 0; checks = 48213; checkMs = 0.41;
            byte hubNow = (byte)(!s[1].Connected ? 0 : s[1].Active ? 2 : 1), hdmiNow = (byte)(!s[2].Connected ? 0 : s[2].Active ? 2 : 1); int[] at = { 90, 41, 36, 32, 28, 24, 18, p == Phase.Watching ? 1 : 6 }; byte[] a = { 2, 0, 0, 1, 1, 2, 2, hubNow }, b = { 2, 2, 0, 0, 2, 1, 2, hdmiNow }; bool[] z = { false, false, false, false, true, true, false, p != Phase.Watching && p != Phase.Paused };
            lock (history) { history.Clear(); for (int i = 0; i < at.Length; i++) { Change c = new Change(); c.Tick = now - at[i] * 10000000L; c.State = new byte[] { 2, a[i], b[i] }; c.Busy = z[i]; history.Add(c); } }
            lock (entries) { entries.Clear(); entries.AddRange(e); } version++; }
    }
}
