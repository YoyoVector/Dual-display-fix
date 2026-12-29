// Read-only USB topology probe + change recorder.
// Uses the same documented hub IOCTLs as Microsoft's USBView sample. Only GET_DESCRIPTOR (standard, device-to-host)
// requests are ever issued; there is no set/vendor/reset/cycle-port path in this file.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class UsbProbe
{
    static readonly Guid HUB = new Guid("f18a0e88-c30c-11d0-8815-00a0c906bed8");
    static readonly IntPtr BAD = new IntPtr(-1);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_Interface_List_SizeW(out uint len, ref Guid g, string id, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_Interface_ListW(ref Guid g, string id, char[] buf, uint len, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_ID_List_SizeW(out uint len, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_ID_ListW(string filter, char[] buf, uint len, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFileW(string n, uint acc, uint share, IntPtr sa, uint disp, uint fl, IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(IntPtr h, uint code, byte[] i, int il, byte[] o, int ol, out int ret, IntPtr ov);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);

    const uint NODE_INFO = 0x220408, CONN_EX = 0x220448, CONN_V2 = 0x22045C, GET_DESC = 0x220410;
    static readonly string[] ST = { "none", "CONNECTED", "FAILED_ENUMERATION", "GENERAL_FAILURE", "OVERCURRENT", "NOT_ENOUGH_POWER", "NOT_ENOUGH_BANDWIDTH", "NESTED_TOO_DEEP", "LEGACY_HUB", "ENUMERATING", "RESET" };
    static readonly string[] SP = { "Low", "Full", "High", "Super" };

    static List<string> Split(char[] b) { List<string> r = new List<string>(); foreach (string x in new string(b).Split('\0')) if (x.Length > 0) r.Add(x); return r; }

    public static List<string> Hubs()
    {
        Guid g = HUB; uint n; if (CM_Get_Device_Interface_List_SizeW(out n, ref g, null, 0) != 0) return new List<string>();
        char[] b = new char[n + 1024]; if (CM_Get_Device_Interface_ListW(ref g, null, b, (uint)b.Length, 0) != 0) return new List<string>();
        return Split(b);
    }

    public static SortedSet<string> Present()
    {
        SortedSet<string> s = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int t = 0; t < 5; t++)
        {
            uint n; if (CM_Get_Device_ID_List_SizeW(out n, null, 0x100) != 0) { Thread.Sleep(30); continue; }
            char[] b = new char[n + 4096]; if (CM_Get_Device_ID_ListW(null, b, (uint)b.Length, 0x100) != 0) { Thread.Sleep(30); continue; }
            foreach (string x in Split(b)) s.Add(x); return s;
        }
        return s;
    }

    static IntPtr Open(string p) { return CreateFileW(p, 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); }
    static string Hex(byte[] b, int o, int n) { return BitConverter.ToString(b, o, n).Replace("-", " "); }
    static string Short(string p) { string[] a = p.Split('#'); return a.Length > 2 ? a[1] + "\\" + a[2] : p; }

    public class Port { public int Index, Status; public string Text; public ushort Vid, Pid, Bcd; public byte[] Desc; public bool Ss; }

    public static List<Port> Ports(string hub, StringBuilder info)
    {
        List<Port> r = new List<Port>(); IntPtr h = Open(hub);
        if (h == BAD) { info.Append("open failed err=" + Marshal.GetLastWin32Error()); return r; }
        try
        {
            int got; byte[] ni = new byte[76];
            if (!DeviceIoControl(h, NODE_INFO, ni, ni.Length, ni, ni.Length, out got, IntPtr.Zero)) { info.Append("node info err=" + Marshal.GetLastWin32Error()); return r; }
            int np = ni[6]; info.Append(String.Format("ports={0} hubChars=0x{1:X4} pwrOn2Good={2}ms ctrlCurrent={3} busPowered={4}", np, ni[7] | ni[8] << 8, ni[9] * 2, ni[10], ni[4 + 71]));
            for (int i = 1; i <= np; i++)
            {
                byte[] c = new byte[35 + 30 * 24]; BitConverter.GetBytes(i).CopyTo(c, 0);
                if (!DeviceIoControl(h, CONN_EX, c, c.Length, c, c.Length, out got, IntPtr.Zero)) { Port e = new Port(); e.Index = i; e.Status = -1; e.Text = "query err=" + Marshal.GetLastWin32Error(); r.Add(e); continue; }
                Port p = new Port(); p.Index = i; p.Status = BitConverter.ToInt32(c, 31); if (p.Status == 0) { p.Text = "none"; r.Add(p); continue; }
                byte[] v = new byte[16]; BitConverter.GetBytes(i).CopyTo(v, 0); BitConverter.GetBytes(16).CopyTo(v, 4); BitConverter.GetBytes(7).CopyTo(v, 8);
                bool v2 = DeviceIoControl(h, CONN_V2, v, 16, v, 16, out got, IntPtr.Zero); int fl = v2 ? BitConverter.ToInt32(v, 12) : 0;
                p.Desc = new byte[18]; Array.Copy(c, 4, p.Desc, 0, 18); p.Vid = BitConverter.ToUInt16(c, 12); p.Pid = BitConverter.ToUInt16(c, 14); p.Bcd = BitConverter.ToUInt16(c, 16); p.Ss = (fl & 1) != 0;
                p.Text = String.Format("{0} VID_{1:X4}&PID_{2:X4} bcdDevice={3:X4} speed={4}{5}{6} isHub={7} addr={8} pipes={9}", p.Status < ST.Length ? ST[p.Status] : p.Status.ToString(), p.Vid, p.Pid, p.Bcd, c[23] < SP.Length ? SP[c[23]] : c[23].ToString(), (fl & 4) != 0 ? "+" : "", (fl & 1) == 0 && (fl & 2) != 0 ? "(SS-capable, running slower)" : "", c[24] != 0, BitConverter.ToUInt16(c, 25), BitConverter.ToInt32(c, 27));
                r.Add(p);
            }
        }
        finally { CloseHandle(h); }
        return r;
    }

    public static List<string> Topology()
    {
        List<string> o = new List<string>();
        foreach (string hub in Hubs())
        {
            StringBuilder i = new StringBuilder(); List<Port> ps = Ports(hub, i); o.Add("[" + Short(hub) + "] " + i);
            foreach (Port p in ps) if (p.Status != 0) o.Add(String.Format("    port {0}: {1}", p.Index, p.Text));
        }
        return o;
    }

    // Standard GET_DESCRIPTOR only.
    static byte[] Desc(IntPtr h, int port, byte type, byte index, ushort lang, int len, out int err)
    {
        byte[] b = new byte[12 + len]; BitConverter.GetBytes(port).CopyTo(b, 0); b[4] = 0x80; b[5] = 0x06; b[6] = index; b[7] = type;
        BitConverter.GetBytes(lang).CopyTo(b, 8); BitConverter.GetBytes((ushort)len).CopyTo(b, 10);
        int got; err = 0; if (!DeviceIoControl(h, GET_DESC, b, b.Length, b, b.Length, out got, IntPtr.Zero)) { err = Marshal.GetLastWin32Error(); return null; }
        if (got <= 12) return null; byte[] r = new byte[got - 12]; Array.Copy(b, 12, r, 0, r.Length); return r;
    }

    public static List<string> Describe(string vidFilter, byte[] extraStringIndexes)
    {
        List<string> o = new List<string>();
        foreach (string hub in Hubs())
        {
            StringBuilder i = new StringBuilder(); foreach (Port p in Ports(hub, i))
            {
                if (p.Desc == null || (vidFilter.IndexOf(p.Vid.ToString("X4"), StringComparison.OrdinalIgnoreCase) < 0)) continue;
                o.Add(String.Format("== {0} port {1}: {2}", Short(hub), p.Index, p.Text)); o.Add("   device desc: " + Hex(p.Desc, 0, 18));
                IntPtr h = Open(hub); if (h == BAD) { o.Add("   open failed"); continue; }
                try
                {
                    int e; byte[] d = Desc(h, p.Index, 2, 0, 0, 512, out e); o.Add("   config: " + (d == null ? "err " + e : Hex(d, 0, d.Length)));
                    d = Desc(h, p.Index, 15, 0, 0, 512, out e); o.Add("   BOS: " + (d == null ? "err " + e : Hex(d, 0, d.Length)));
                    List<byte> idx = new List<byte>(); for (int k = 14; k <= 16; k++) if (p.Desc[k] != 0) idx.Add(p.Desc[k]); idx.AddRange(extraStringIndexes);
                    foreach (byte s in idx)
                    {
                        int used = 0; d = null; e = 0;
                        foreach (int len in new int[] { 255, 64, 4 }) { d = Desc(h, p.Index, 3, s, 0x0409, len, out e); used = len; if (d != null && d.Length >= 2) break; }
                        if (d == null || d.Length < 2) { o.Add(String.Format("   string 0x{0:X2}: err {1}", s, e)); continue; }
                        int n = Math.Min(d[0], d.Length); StringBuilder t = new StringBuilder(); for (int k = 2; k + 1 < n; k += 2) { char ch = (char)(d[k] | d[k + 1] << 8); t.Append(ch >= 32 && ch < 127 ? ch.ToString() : String.Format("<{0:X4}>", (int)ch)); }
                        o.Add(String.Format("   string 0x{0:X2}: \"{1}\" (len {2}, asked {3})", s, t, d[0], used));
                    }
                }
                finally { CloseHandle(h); }
            }
        }
        return o;
    }

    // Logs every PnP, port-status and desktop-layout change until stopFile exists or maxSec passes.
    public static string Record(string logFile, string stopFile, int maxSec)
    {
        Action<string> log = delegate(string m) { File.AppendAllText(logFile, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + m + "\r\n", Encoding.UTF8); };
        SortedSet<string> prev = Present(); Dictionary<string, string> pp = PortMap(); string desk = Desk(); DateTime t0 = DateTime.Now, lastPort = t0;
        log("RECORDER START devices=" + prev.Count + " " + desk); foreach (KeyValuePair<string, string> k in pp) log("  baseline " + k.Key + " " + k.Value);
        while ((DateTime.Now - t0).TotalSeconds < maxSec)
        {
            if (File.Exists(stopFile)) { log("RECORDER STOP requested"); return "stopped"; }
            Thread.Sleep(150); SortedSet<string> now = Present(); bool ch = false;
            foreach (string x in prev) if (!now.Contains(x)) { log("- " + x); ch = true; }
            foreach (string x in now) if (!prev.Contains(x)) { log("+ " + x); ch = true; }
            prev = now; string d2 = Desk(); if (d2 != desk) { log("desktop " + desk + " -> " + d2); desk = d2; }
            if (ch || (DateTime.Now - lastPort).TotalSeconds >= 2)
            {
                lastPort = DateTime.Now; Dictionary<string, string> q = PortMap();
                foreach (KeyValuePair<string, string> k in q) { string old; if (!pp.TryGetValue(k.Key, out old)) log("port " + k.Key + " : " + k.Value); else if (old != k.Value) log("port " + k.Key + " : " + old + "  =>  " + k.Value); }
                foreach (string k in pp.Keys) if (!q.ContainsKey(k)) log("port " + k + " : cleared (was " + pp[k] + ")");
                pp = q;
            }
        }
        log("RECORDER END (time limit)"); return "time limit";
    }

    static string Desk() { return String.Format("monitors={0} virtual={1}x{2}", GetSystemMetrics(80), GetSystemMetrics(78), GetSystemMetrics(79)); }

    static Dictionary<string, string> PortMap()
    {
        Dictionary<string, string> m = new Dictionary<string, string>();
        foreach (string hub in Hubs()) { StringBuilder i = new StringBuilder(); foreach (Port p in Ports(hub, i)) if (p.Status != 0) m[Short(hub) + " p" + p.Index] = p.Text; }
        return m;
    }
}
