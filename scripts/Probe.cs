using System;
using System.IO;
using NXOpen;
public class Probe {
    public static void Main(string[] args) {
        Session s = Session.GetSession();
        File.AppendAllText(Environment.GetEnvironmentVariable("NX_MCP_PROBE"),
            "dll session=" + s.ReleaseName + " release=" + s.ReleaseNumber +
            " thread=" + System.Threading.Thread.CurrentThread.ManagedThreadId + " x64=" + Environment.Is64BitProcess + "\r\n");
    }
    public static int GetUnloadOption(string arg) { return (int)Session.LibraryUnloadOption.Immediately; }
}
