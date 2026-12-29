// Read-only high-rate recorder: root-port 2 of both USB controllers (the USB-C connector), the ports of the hub's
// USB 2.0 half while it exists, active display paths and DISPLAY PnP nodes. Status queries only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class FastWatch
{
    static readonly IntPtr BAD = new IntPtr(-1);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_Interface_List_SizeW(out uint len, ref Guid g, string id, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_Interface_ListW(ref Guid g, string id, char[] buf, uint len, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_ID_List_SizeW(out uint len, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern uint CM_Get_Device_ID_ListW(string filter, char[] buf, uint len, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFileW(string n, uint acc, uint share, IntPtr sa, uint disp, uint fl, IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(IntPtr h, uint code, byte[] i, int il, byte[] o, int ol, out int ret, IntPtr ov);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint f, out uint np, out uint nm);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint f, ref uint np, byte[] p, ref uint nm, byte[] m, IntPtr t);
    static readonly string[] ST = { "none", "CONNECTED", "FAILED_ENUM", "GENERAL_FAILURE", "OVERCURRENT", "NOT_ENOUGH_POWER", "NO_BANDWIDTH", "TOO_DEEP", "LEGACY_HUB", "ENUMERATING", "RESET" };

    static List<string> Hubs()
    {
        List<string> r = new List<string>(); Guid g = new Guid("f18a0e88-c30c-11d0-8815-00a0c906bed8"); uint n;
        if (CM_Get_Device_Interface_List_SizeW(out n, ref g, null, 0) != 0) return r; char[] b = new char[n + 1024];
        if (CM_Get_Device_Interface_ListW(ref g, null, b, (uint)b.Length, 0) != 0) return r;
        foreach (string x in new string(b).Split('\0')) if (x.Length > 0) r.Add(x); return r;
    }

    static string Port(IntPtr h, int i)
    {
        byte[] c = new byte[35 + 720]; BitConverter.GetBytes(i).CopyTo(c, 0); int got;
        if (!DeviceIoControl(h, 0x220448, c, c.Length, c, c.Length, out got, IntPtr.Zero)) return "err" + Marshal.GetLastWin32Error();
        int s = BitConverter.ToInt32(c, 31); if (s == 0) return "none";
        return String.Format("{0} {1:X4}:{2:X4} addr={3} cfg={4}", s < ST.Length ? ST[s] : s.ToString(), BitConverter.ToUInt16(c, 12), BitConverter.ToUInt16(c, 14), BitConverter.ToUInt16(c, 25), c[22]);
    }

    static string Displays()
    {
        uint np, nm; if (GetDisplayConfigBufferSizes(2, out np, out nm) != 0) return "query failed";
        byte[] p = new byte[(np + 2) * 72], m = new byte[(nm + 4) * 64]; np += 2; nm += 4; int rc = QueryDisplayConfig(2, ref np, p, ref nm, m, IntPtr.Zero); if (rc != 0) return "rc=" + rc;
        List<string> l = new List<string>();
        for (int i = 0; i < np; i++)
        {
            int o = i * 72; uint id = BitConverter.ToUInt32(p, o + 28), si = BitConverter.ToUInt32(p, o + 12), num = BitConverter.ToUInt32(p, o + 48), den = BitConverter.ToUInt32(p, o + 52);
            string res = si < nm ? BitConverter.ToUInt32(m, (int)si * 64 + 16) + "x" + BitConverter.ToUInt32(m, (int)si * 64 + 20) : "?";
            l.Add(String.Format("{0}:{1}@{2:F1}", id == 4145 ? "HDMI-native" : id == 8259 ? "USB-C" : id == 8388688 ? "panel" : id.ToString(), res, den == 0 ? 0 : (double)num / den));
        }
        l.Sort(); return "[" + String.Join(", ", l.ToArray()) + "]";
    }

    static SortedSet<string> Mon()
    {
        SortedSet<string> s = new SortedSet<string>(); uint n; if (CM_Get_Device_ID_List_SizeW(out n, null, 0x100) != 0) return null;
        char[] b = new char[n + 4096]; if (CM_Get_Device_ID_ListW(null, b, (uint)b.Length, 0x100) != 0) return null;
        foreach (string x in new string(b).Split('\0')) if (x.StartsWith("DISPLAY\\")) s.Add(x); return s;
    }

    public static string Run(string logFile, string stopFile, int maxSec)
    {
        StringBuilder buf = new StringBuilder(); DateTime lastFlush = DateTime.Now, t0 = DateTime.Now, lastHub = DateTime.MinValue, lastMon = DateTime.MinValue;
        Action<string> log = delegate(string x) { buf.Append(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + x + "\r\n"); };
        string ssP = null, hsP = null; foreach (string h in Hubs()) { if (h.IndexOf("4&3a25ecfe", StringComparison.OrdinalIgnoreCase) >= 0) ssP = h; if (h.IndexOf("4&11661388", StringComparison.OrdinalIgnoreCase) >= 0) hsP = h; }
        if (ssP == null || hsP == null) return "root hubs not found";
        IntPtr ss = CreateFileW(ssP, 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero), hs = CreateFileW(hsP, 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero), dn = BAD;
        if (ss == BAD || hs == BAD) return "open failed";
        string a = "", b2 = "", d = "", dsp = ""; string[] dp = new string[5]; SortedSet<string> mon = new SortedSet<string>(); long loops = 0; log("FAST START");
        try
        {
            while ((DateTime.Now - t0).TotalSeconds < maxSec && !File.Exists(stopFile))
            {
                loops++; string x = Port(hs, 2); if (x != b2) { log("USB2 root p2: " + b2 + " => " + x); b2 = x; }
                x = Port(ss, 2); if (x != a) { log("USB3 root p2: " + a + " => " + x); a = x; }
                DateTime n = DateTime.Now;
                if ((n - lastHub).TotalMilliseconds >= 60)
                {
                    lastHub = n; string f = null; foreach (string h in Hubs()) if (h.IndexOf("vid_05e3&pid_0610", StringComparison.OrdinalIgnoreCase) >= 0) f = h;
                    if (f != null && dn == BAD) { dn = CreateFileW(f, 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); log("USB2 hub half interface available, open=" + (dn != BAD)); }
                    if (f == null && dn != BAD) { CloseHandle(dn); dn = BAD; log("USB2 hub half interface gone"); dp = new string[5]; }
                    d = Displays(); if (d != dsp) { log("active displays: " + dsp + " => " + d); dsp = d; }
                }
                if (dn != BAD) for (int i = 1; i <= 4; i++) { x = Port(dn, i); if (x != dp[i]) { log("   USB2 hub port " + i + ": " + dp[i] + " => " + x); dp[i] = x; } }
                if ((n - lastMon).TotalMilliseconds >= 150)
                {
                    lastMon = n; SortedSet<string> q = Mon(); if (q != null) { foreach (string s in mon) if (!q.Contains(s)) log("- " + s); foreach (string s in q) if (!mon.Contains(s)) log("+ " + s); mon = q; }
                }
                if (buf.Length > 0 && (n - lastFlush).TotalMilliseconds > 500) { File.AppendAllText(logFile, buf.ToString(), Encoding.UTF8); buf.Length = 0; lastFlush = n; }
                Thread.Sleep(15);
            }
        }
        finally { log("FAST END loops=" + loops + " avg ms=" + ((DateTime.Now - t0).TotalMilliseconds / Math.Max(1, loops)).ToString("F1")); File.AppendAllText(logFile, buf.ToString(), Encoding.UTF8); CloseHandle(ss); CloseHandle(hs); if (dn != BAD) CloseHandle(dn); }
        return "done";
    }
}
