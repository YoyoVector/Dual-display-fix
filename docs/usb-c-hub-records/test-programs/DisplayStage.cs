// Stage G: temporary display switching, approved by the user. Uses only QueryDisplayConfig / SetDisplayConfig with a
// supplied configuration and WITHOUT SDC_SAVE_TO_DATABASE, so no test setting is stored as the default.
// Check() validates only and changes nothing. Run() waits for the native HDMI monitor, runs the steps, then restores.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class DisplayStage
{
    const uint PANEL = 8388688, HUB = 8259, NATIVE = 4145, NONE = 0xFFFFFFFF;
    const uint VALIDATE = 0x20 | 0x40 | 0x400, APPLY = 0x20 | 0x80 | 0x400; // supplied config | validate or apply | allow changes
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint f, out uint np, out uint nm);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint f, ref uint np, byte[] p, ref uint nm, byte[] m, IntPtr t);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint np, byte[] p, uint nm, byte[] m, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_ID_List_SizeW(out uint len, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_ID_ListW(string filter, char[] buf, uint len, uint flags);

    class P { public byte[] Path; public byte[] Src; public byte[] Tgt; public uint Id { get { return BitConverter.ToUInt32(Path, 28); } } public uint SrcId { get { return BitConverter.ToUInt32(Path, 8); } } }

    static readonly object gate = new object(); static string logPath;
    static volatile bool stopWatch; static volatile int hubLost; static long lostTick; static volatile bool hubHere, nativeHere;

    static void Log(string s) { lock (gate) { File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s + "\r\n", Encoding.UTF8); } }
    static void Put(byte[] b, int o, uint v) { BitConverter.GetBytes(v).CopyTo(b, o); }
    static byte[] Cut(byte[] b, int o, int n) { byte[] r = new byte[n]; Array.Copy(b, o, r, 0, n); return r; }
    static P Copy(P x) { P r = new P(); r.Path = (byte[])x.Path.Clone(); r.Src = x.Src == null ? null : (byte[])x.Src.Clone(); r.Tgt = x.Tgt == null ? null : (byte[])x.Tgt.Clone(); return r; }

    static List<P> Query(uint flag)
    {
        for (int k = 0; k < 5; k++)
        {
            uint np, nm; if (GetDisplayConfigBufferSizes(flag, out np, out nm) != 0) { Thread.Sleep(20); continue; }
            np += 4; nm += 8; byte[] p = new byte[np * 72], m = new byte[nm * 64];
            if (QueryDisplayConfig(flag, ref np, p, ref nm, m, IntPtr.Zero) != 0) { Thread.Sleep(20); continue; }
            List<P> l = new List<P>();
            for (int i = 0; i < np; i++)
            {
                P x = new P(); x.Path = Cut(p, i * 72, 72); uint s = BitConverter.ToUInt32(x.Path, 12), t = BitConverter.ToUInt32(x.Path, 32);
                if (s < nm) x.Src = Cut(m, (int)s * 64, 64); if (t < nm) x.Tgt = Cut(m, (int)t * 64, 64); l.Add(x);
            }
            return l;
        }
        return null;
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

    static string Name(uint id) { return id == PANEL ? "panel" : id == HUB ? "hub" : id == NATIVE ? "native" : id.ToString(); }
    static string Set(List<P> l) { if (l == null) return "?"; List<string> s = new List<string>(); foreach (P x in l) s.Add(Name(x.Id)); s.Sort(); return String.Join("+", s.ToArray()); }
    static string Show(List<P> l)
    {
        if (l == null) return "query failed"; List<string> s = new List<string>();
        foreach (P x in l)
        {
            string a = Name(x.Id); if (x.Src != null) a += String.Format(" desktop {0}x{1} at ({2},{3})", BitConverter.ToUInt32(x.Src, 16), BitConverter.ToUInt32(x.Src, 20), BitConverter.ToInt32(x.Src, 28), BitConverter.ToInt32(x.Src, 32));
            if (x.Tgt != null) a += String.Format(" signal {0}x{1} {2:F2}MHz", BitConverter.ToUInt32(x.Tgt, 40), BitConverter.ToUInt32(x.Tgt, 44), BitConverter.ToUInt64(x.Tgt, 16) / 1e6); s.Add(a);
        }
        return "[" + String.Join(" | ", s.ToArray()) + "]";
    }
    static P Find(List<P> l, uint id) { if (l != null) foreach (P x in l) if (x.Id == id) return x; return null; }
    static void Place(P x, int px, int py) { BitConverter.GetBytes(px).CopyTo(x.Src, 28); BitConverter.GetBytes(py).CopyTo(x.Src, 32); }

    static List<P> PanelOnly(List<P> o) { P a = Copy(Find(o, PANEL)); Place(a, 0, 0); return new List<P>(new P[] { a }); }
    static List<P> Hub720(List<P> o)
    {
        P a = Copy(Find(o, PANEL)), h = Copy(Find(o, HUB)); Place(a, 0, 0); int right = (int)BitConverter.ToUInt32(a.Src, 16);
        Put(h.Src, 16, 1280); Put(h.Src, 20, 720); Place(h, right, 0);
        Put(h.Path, 44, 1); Put(h.Path, 48, 60); Put(h.Path, 52, 1); Put(h.Path, 56, 1); // scaling identity, 60 Hz progressive
        BitConverter.GetBytes((ulong)74250000).CopyTo(h.Tgt, 16); Put(h.Tgt, 24, 45000); Put(h.Tgt, 28, 1); Put(h.Tgt, 32, 60); Put(h.Tgt, 36, 1);
        Put(h.Tgt, 40, 1280); Put(h.Tgt, 44, 720); Put(h.Tgt, 48, 1650); Put(h.Tgt, 52, 750); Put(h.Tgt, 56, 255); Put(h.Tgt, 60, 1);
        return new List<P>(new P[] { a, h });
    }
    static List<P> AddNative(List<P> two)
    {
        List<P> r = new List<P>(); foreach (P x in two) r.Add(Copy(x)); P found = null;
        foreach (P x in Query(1) ?? new List<P>())
        {
            if (x.Id != NATIVE || BitConverter.ToInt32(x.Path, 60) == 0) continue; bool used = false;
            foreach (P y in two) if (y.SrcId == x.SrcId && BitConverter.ToInt64(y.Path, 0) == BitConverter.ToInt64(x.Path, 0)) used = true;
            if (!used) { found = Copy(x); break; }
        }
        if (found == null) return null;
        found.Tgt = null; found.Src = new byte[64]; Put(found.Src, 0, 1); Put(found.Src, 4, found.SrcId); Array.Copy(found.Path, 0, found.Src, 8, 8);
        Put(found.Src, 16, 1920); Put(found.Src, 20, 1080); Put(found.Src, 24, 4); Place(found, -1920, 0);
        Put(found.Path, 40, 1); Put(found.Path, 44, 128); Put(found.Path, 48, 60); Put(found.Path, 52, 1); Put(found.Path, 56, 1);
        r.Add(found); return r;
    }

    static bool Present(string all, uint id) { return all.IndexOf("&UID" + id + "\0", StringComparison.OrdinalIgnoreCase) >= 0; }
    static string Nodes() { uint n; if (CM_Get_Device_ID_List_SizeW(out n, null, 0x100) != 0) return null; char[] b = new char[n + 4096]; return CM_Get_Device_ID_ListW(null, b, (uint)b.Length, 0x100) != 0 ? null : new string(b); }
    static void Watch()
    {
        while (!stopWatch)
        {
            string s = Nodes();
            if (s != null)
            {
                bool h = Present(s, HUB), n = Present(s, NATIVE);
                if (h != hubHere) { if (!h) { Interlocked.Exchange(ref lostTick, DateTime.Now.Ticks); hubLost++; } hubHere = h; Log("   hub display " + (h ? "present" : "LOST")); }
                if (n != nativeHere) { nativeHere = n; Log("   native HDMI display " + (n ? "present" : "removed")); }
            }
            Thread.Sleep(20);
        }
    }

    public static string Check()
    {
        StringBuilder r = new StringBuilder(); List<P> o = Query(2); r.AppendLine("current: " + Show(o));
        if (Set(o) != "hub+panel") return r + "expected exactly the panel and the hub display";
        r.AppendLine("validate restore (current config): rc=" + Send(o, VALIDATE)); r.AppendLine("validate panel only: rc=" + Send(PanelOnly(o), VALIDATE)); r.AppendLine("validate hub 1280x720: rc=" + Send(Hub720(o), VALIDATE));
        string s = Nodes(); r.AppendLine("nodes: hub=" + Present(s, HUB) + " native=" + Present(s, NATIVE)); r.AppendLine("after check: " + Show(Query(2))); return r.ToString();
    }

    // Applies a config and holds it. Returns null when it stayed stable, otherwise the reason it did not.
    static string Hold(string title, List<P> cfg, int seconds)
    {
        int lost0 = hubLost; string want = Set(cfg); Log("STEP " + title); int rc = Send(cfg, APPLY); Log("   apply rc=" + rc); if (rc != 0) return "Windows refused the setting, rc=" + rc;
        DateTime t = DateTime.Now; bool shown = false;
        while ((DateTime.Now - t).TotalSeconds < seconds)
        {
            double e = (DateTime.Now - t).TotalSeconds; if (hubLost != lost0) return "hub display lost after " + e.ToString("F1") + " s"; if (!nativeHere) return "native HDMI unplugged";
            List<P> q = Query(2); if (!shown && e > 2) { shown = true; Log("   now " + Show(q)); }
            if (e > 4 && Set(q) != want) return "active displays became " + Set(q) + " after " + e.ToString("F1") + " s"; Thread.Sleep(60);
        }
        Log("   stable for " + seconds + " s: " + Show(Query(2))); return null;
    }

    // Repeats a config until it has been undisturbed for quietSec. Used for step 1 and for restoring.
    static bool Settle(List<P> cfg, double quietSec, double limitSec, int maxApply)
    {
        string want = Set(cfg); DateTime t = DateTime.Now, quiet = DateTime.Now, last = DateTime.MinValue; int n = 0, lost = hubLost;
        while ((DateTime.Now - t).TotalSeconds < limitSec)
        {
            string cur = Set(Query(2));
            if (hubLost != lost || !hubHere) { lost = hubLost; quiet = DateTime.Now; }
            if (n == 0 || cur != want)
            {
                quiet = DateTime.Now;
                if ((DateTime.Now - last).TotalMilliseconds > 900) { if (n >= maxApply) return false; n++; int rc = Send(cfg, APPLY); last = DateTime.Now; quiet = last; Log("   apply #" + n + " (was " + cur + ") rc=" + rc); }
            }
            else if ((DateTime.Now - quiet).TotalSeconds >= quietSec) { Log("   undisturbed for " + quietSec + " s: " + Show(Query(2))); return true; }
            Thread.Sleep(50);
        }
        return false;
    }

    static List<P> TwoExternals(List<P> o) { P h = Copy(Find(o, HUB)); Place(h, 0, 0); List<P> r = AddNative(new List<P>(new P[] { h })); return r; }

    public static string Check2()
    {
        StringBuilder r = new StringBuilder(); List<P> o = Query(2); string s = Nodes(); r.AppendLine("current: " + Show(o)); r.AppendLine("nodes: hub=" + Present(s, HUB) + " native=" + Present(s, NATIVE));
        if (Set(o) != "hub+panel" || !Present(s, NATIVE)) return r + "unexpected start state";
        List<P> a = AddNative(Hub720(o)), b = TwoExternals(o); r.AppendLine("validate hub720: rc=" + Send(Hub720(o), VALIDATE));
        r.AppendLine("validate hub720+panel+native: " + (a == null ? "no path" : "rc=" + Send(a, VALIDATE) + " " + Show(a))); r.AppendLine("validate hub+native, panel off: " + (b == null ? "no path" : "rc=" + Send(b, VALIDATE) + " " + Show(b)));
        r.AppendLine("after check: " + Show(Query(2))); return r.ToString();
    }

    // Like Hold, but a node blink shorter than 0.3 s is logged and tolerated once; a longer loss or a second one stops the step.
    static string Hold2(string title, List<P> cfg, int seconds)
    {
        int lost0 = hubLost; string want = Set(cfg), shown = ""; Log("STEP " + title); int rc = Send(cfg, APPLY); Log("   apply rc=" + rc); if (rc != 0) return "Windows refused the setting, rc=" + rc;
        DateTime t = DateTime.Now;
        while ((DateTime.Now - t).TotalSeconds < seconds)
        {
            double e = (DateTime.Now - t).TotalSeconds; if (!nativeHere) return "native HDMI unplugged";
            if (hubLost - lost0 >= 2) return "hub display lost twice, " + e.ToString("F1") + " s after apply";
            if (!hubHere && DateTime.Now.Ticks - Interlocked.Read(ref lostTick) > 3000000) return "hub display lost, " + e.ToString("F1") + " s after apply";
            List<P> q = Query(2); string now = Show(q); if (now != shown) { shown = now; Log("   now " + now); }
            if (e > 4 && Set(q) != want) return "active displays became " + Set(q) + " after " + e.ToString("F1") + " s"; Thread.Sleep(50);
        }
        Log("   stable for " + seconds + " s"); return null;
    }

    // Adds the native HDMI display while the hub display keeps its original mode. Keeps the result when stable, restores otherwise.
    public static string Run3(string log, int seconds)
    {
        logPath = log; List<P> orig = Query(2); Log("START3 " + Show(orig)); string s0 = Nodes(); hubHere = Present(s0, HUB); nativeHere = Present(s0, NATIVE); hubLost = 0; stopWatch = false;
        if (Set(orig) != "hub+panel" || !nativeHere) { Log("END not started"); return "not started: unexpected start state " + Set(orig); }
        List<P> three = AddNative(orig); if (three == null) return "no free path"; int v = Send(three, VALIDATE); Log("validate rc=" + v); if (v != 0) return "validation failed rc=" + v;
        Thread w = new Thread(Watch); w.IsBackground = true; w.Start(); string f = "unexpected end";
        try { f = Hold2("C panel + hub 1920x1080 + native", three, seconds); }
        catch (Exception e) { f = "error: " + e.Message; }
        finally
        {
            Log("RESULT C " + (f ?? "SUCCESS")); if (f != null) { Log("RESTORE"); bool ok = Settle(orig, 6, 45, 15); Log("RESTORE " + (ok ? "ok" : "NOT stable") + " " + Show(Query(2))); }
            stopWatch = true; w.Join(1000); Log("END3");
        }
        return f == null ? "SUCCESS: stable for " + seconds + " s, left on" : "failed and restored: " + f;
    }
    // Waits for the native HDMI display, lets the fault loop establish itself, then recovers: panel + hub first, native added last.
    public static string Run4(string log, string stopFile, int waitSec, int holdSec)
    {
        logPath = log; List<P> orig = Query(2); Log("START4 " + Show(orig)); string s0 = Nodes(); hubHere = Present(s0, HUB); nativeHere = Present(s0, NATIVE); hubLost = 0; stopWatch = false;
        if (Set(orig) != "hub+panel" || nativeHere) { Log("END not started"); return "not started: unexpected start state " + Set(orig) + " native=" + nativeHere; }
        Thread w = new Thread(Watch); w.IsBackground = true; w.Start(); string f = "unexpected end"; bool touched = false;
        try
        {
            DateTime t = DateTime.Now; while (!nativeHere) { if (File.Exists(stopFile) || (DateTime.Now - t).TotalSeconds > waitSec) { f = "native HDMI was not connected in time"; return f; } Thread.Sleep(20); }
            t = DateTime.Now; while (hubLost < 2 && (DateTime.Now - t).TotalSeconds < 12) Thread.Sleep(20);
            Log("fault loop seen: hub losses=" + hubLost + " in " + (DateTime.Now - t).TotalSeconds.ToString("F1") + " s, active=" + Set(Query(2)));
            touched = true; DateTime r0 = DateTime.Now; Log("RECOVER 1 back to panel + hub"); if (!Settle(orig, 4, 45, 15)) { f = "could not get back to panel + hub"; return f; }
            Log("RECOVER 2 add native, " + (DateTime.Now - r0).TotalSeconds.ToString("F1") + " s after recovery began"); List<P> three = AddNative(orig); f = three == null ? "no free path" : Hold2("three displays", three, holdSec);
            return f == null ? "SUCCESS: recovered, three displays stable for " + holdSec + " s, left on" : "failed: " + f;
        }
        catch (Exception e) { f = "error: " + e.Message; return f; }
        finally
        {
            Log("RESULT " + (f ?? "SUCCESS")); if (f != null && touched) { Log("RESTORE"); bool ok = Settle(orig, 6, 45, 15); Log("RESTORE " + (ok ? "ok" : "NOT stable") + " " + Show(Query(2))); }
            stopWatch = true; w.Join(1000); Log("END4");
        }
    }
    public static string Run2(string log, string stopFile)
    {
        logPath = log; List<P> orig = Query(2); Log("START2 " + Show(orig)); string s0 = Nodes(); hubHere = Present(s0, HUB); nativeHere = Present(s0, NATIVE); hubLost = 0; stopWatch = false;
        if (Set(orig) != "hub+panel" || !nativeHere) { Log("END not started"); return "not started: unexpected start state " + Set(orig); }
        Thread w = new Thread(Watch); w.IsBackground = true; w.Start(); string a = "not run", b = "not run";
        try
        {
            string f = Hold2("A1 hub at 1280x720", Hub720(orig), 8);
            if (f != null) a = "failed at 1280x720 alone: " + f;
            else { List<P> three = AddNative(Query(2)); f = three == null ? "no free path" : Hold2("A2 panel + hub 1280x720 + native", three, 60); a = f == null ? "SUCCESS: three displays stable for 60 s" : "failed: " + f; }
            Log("RESULT A " + a); if (f == null) { b = "not needed"; return "A=" + a + "; B=" + b; }
            Log("RESTORE before B"); if (!Settle(orig, 8, 45, 15)) { b = "skipped: could not get back to a stable state"; return "A=" + a + "; B=" + b; }
            if (File.Exists(stopFile) || !nativeHere) { b = "skipped"; return "A=" + a + "; B=" + b; }
            List<P> two = TwoExternals(orig); f = two == null ? "no free path" : Hold2("B hub 1920x1080 + native, panel off", two, 30); b = f == null ? "SUCCESS: both external displays stable for 30 s" : "failed: " + f; Log("RESULT B " + b);
            return "A=" + a + "; B=" + b;
        }
        catch (Exception e) { Log("ERROR " + e.Message); return "error: " + e.Message + " A=" + a + "; B=" + b; }
        finally { Log("RESTORE"); bool ok = Settle(orig, 6, 45, 15); Log("RESTORE " + (ok ? "ok" : "NOT stable") + " " + Show(Query(2))); stopWatch = true; w.Join(1000); Log("END2"); }
    }

    public static string Run(string log, string stopFile, int waitSec)
    {
        logPath = log; List<P> orig = Query(2); Log("START " + Show(orig)); if (Set(orig) != "hub+panel") { Log("END not started"); return "not started: unexpected displays " + Set(orig); }
        string s0 = Nodes(); hubHere = Present(s0, HUB); nativeHere = Present(s0, NATIVE); hubLost = 0; stopWatch = false; Thread w = new Thread(Watch); w.IsBackground = true; w.Start();
        string result = "unexpected end"; bool touched = false;
        try
        {
            if (nativeHere) return result = "not started: native HDMI is already connected";
            DateTime t = DateTime.Now; while (!nativeHere) { if (File.Exists(stopFile) || (DateTime.Now - t).TotalSeconds > waitSec) return result = "native HDMI was not connected in time"; Thread.Sleep(20); }
            touched = true; Log("STEP 1 panel only"); if (!Settle(PanelOnly(orig), 12, 50, 12)) return result = "step 1: the loop did not stop with the panel only";
            string f = Hold("2 panel + hub at the original resolution", orig, 15); if (f != null) return result = "step 2: " + f;
            f = Hold("3 hub at 1280x720", Hub720(orig), 10); if (f != null) return result = "step 3: " + f;
            List<P> three = AddNative(Query(2)); if (three == null) return result = "step 4: no free path for the native HDMI display";
            f = Hold("4 panel + hub 1280x720 + native", three, 60); return result = f != null ? "step 4: " + f : "SUCCESS: three displays stable for 60 s";
        }
        catch (Exception e) { return result = "error: " + e.Message; }
        finally
        {
            Log("RESULT " + result);
            if (touched) { Log("RESTORE"); bool ok = Settle(orig, 6, 40, 12); Log("RESTORE " + (ok ? "ok" : "NOT stable") + " " + Show(Query(2))); }
            stopWatch = true; w.Join(1000); Log("END");
        }
    }
}
