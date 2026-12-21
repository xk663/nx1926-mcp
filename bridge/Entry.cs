using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using NXOpen;
using Newtonsoft.Json.Linq;
using Timer = System.Windows.Forms.Timer;

namespace NxCad {
    public class Entry {
        static Timer timer;
        static Server server;
        static bool executing;
        internal static int Owner, Port;
        internal static long StartupMs;
        internal static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "nx-ai-bridge");
        internal static readonly string Output = Path.Combine(Home, "parts");
        internal static readonly string SessionId = Guid.NewGuid().ToString("N");
        internal static void Log(object record) {
            try {
                lock (Home) File.AppendAllText(Path.Combine(Home, "bridge.log"),
                    Newtonsoft.Json.JsonConvert.SerializeObject(record) + Environment.NewLine);
            } catch (Exception) { /* Logging must never change a committed result. */ }
        }
        public static void Main(string[] args) {
#if TEST_HARNESS
            Harness.Run(args);
#else
            Startup();
#endif
        }
        public static int Startup() {
            if (timer != null) return 0;
            var watch = Stopwatch.StartNew();
            try {
                var json = System.Reflection.Assembly.LoadFrom(Path.Combine(Environment.GetEnvironmentVariable("UGII_BASE_DIR"), "NXBIN", "managed", "Newtonsoft.Json.dll"));
                AppDomain.CurrentDomain.AssemblyResolve += (sender,args) => args.Name == json.FullName ? json : null;
                CheckJson();
                Directory.CreateDirectory(Output);
                Owner = Thread.CurrentThread.ManagedThreadId;
                var session = Session.GetSession();
                if (session.ReleaseNumber != 1926 || !Environment.Is64BitProcess) throw new Exception("Requires NX 1926 x64");
                string token = File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "nx-ai-bridge", "token")).Trim();
                if (token.Length != 64) throw new Exception("Run install.ps1");
                Port = int.Parse(Environment.GetEnvironmentVariable("NX_BRIDGE_PORT") ?? "49527");
                server = new Server(token, Port);
                timer = new Timer { Interval = 20 };
                timer.Tick += Pump;
                timer.Start();
                StartupMs = watch.ElapsedMilliseconds;
                Log(new {at=DateTime.UtcNow, started=Port, session=SessionId, thread=Owner, startup_ms=StartupMs, pid=Process.GetCurrentProcess().Id});
                return 0;
            } catch(Exception e) {
                if(timer!=null) {timer.Stop();timer.Dispose();timer=null;}
                try {File.AppendAllText(Path.Combine(Home,"startup.log"),DateTime.UtcNow+" "+e+"\r\n");} catch(Exception) {}
                return 1;
            }
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void CheckJson() { JObject.Parse("{}"); }
        static void Pump(object sender, EventArgs e) {
            if (executing || Thread.CurrentThread.ManagedThreadId != Owner) return;
            executing = true;
            try { server.Dispatch(); }
            catch(Exception ex) {timer.Stop();Log(new {dispatch_error=ex.Message});}
            finally { executing = false; }
        }
        public static int GetUnloadOption(string arg) { return (int)Session.LibraryUnloadOption.AtTermination; }
    }
}



