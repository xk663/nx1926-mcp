using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using System.IO;

namespace NxCad {
    // Partial hook is absent from production builds, including the call sites.
    internal static partial class Cad {
        static partial void Checkpoint(Newtonsoft.Json.Linq.JObject args,string stage) {
            string requested=(string)args["test_fault"];
            if(requested=="pause" && stage=="commit") Thread.Sleep(800);
            if(requested==stage || (requested=="rollback" && stage=="read"))
                throw new Fault("INJECTED_FAILURE",stage);
        }
    }
    public class Harness {
        public static void Run(string[] args) {
            File.AppendAllText(Environment.GetEnvironmentVariable("NX_TEST_ACTIVE")+".log"," inside");
            if (Entry.Startup()!=0) throw new Exception("Bridge did not start");
            var sw=Stopwatch.StartNew();
            string path=Environment.GetEnvironmentVariable("NX_TEST_ACTIVE");
            while (sw.Elapsed.TotalMinutes<12 && File.Exists(path)) {
                Application.DoEvents();
                Thread.Sleep(5);
            }
        }
    }
}
