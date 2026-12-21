using System;
using System.IO;
using NXOpen;
public class Journal {
    public static void Main(string[] args) {
        string log = Environment.GetEnvironmentVariable("NX_MCP_PROBE");
        try {
            var s = Session.GetSession();
            s.Execute(Environment.GetEnvironmentVariable("NX_MCP_DLL"),"Probe","Main",new object[]{new string[0]});
            var p = s.Parts.NewDisplay(Path.ChangeExtension(log, ".prt"), Part.Units.Millimeters);
            var b = p.Features.CreateBlockFeatureBuilder(null);
            try {
                b.SetOriginAndLengths(new Point3d(0,0,0),"100","60","20");
                var f = b.CommitFeature();
                File.AppendAllText(log, "journal " + f.JournalIdentifier + " units=" + p.PartUnits + " bodies=" + f.GetBodies().Length);
            } finally { b.Destroy(); }
        } catch(Exception e) { File.AppendAllText(log,e.ToString()); throw; }
    }
    public static int GetUnloadOption(string arg) { return (int)Session.LibraryUnloadOption.Immediately; }
}
