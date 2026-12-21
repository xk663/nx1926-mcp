using System;
using System.IO;
namespace NxCad {
    // Same path code as the DLL, with a small error adapter independent of NX.
    class Fault: Exception {
        public readonly string Code;
        public Fault(string code,string message,string hint):base(message) {Code=code;}
    }
    class PathChecks {
        static void ExpectDenied(string root,string name) {
            try {Paths.Check(root,name,".prt");}
            catch(Fault e) {if(e.Code=="PATH_DENIED") return;throw;}
            throw new Exception("Path accepted: "+name);
        }
        static void Main(string[] args) {
            string normal=args[0];
            string leaf="带孔板 "+Guid.NewGuid().ToString("N")+".prt";
            if(Paths.Check(normal,leaf,".prt")!=Path.Combine(normal,leaf)) throw new Exception("Unicode path rejected");
            foreach(var name in new[]{@"..\escape.prt", @"C:\a.prt", @"\\server\file.prt", "sub/x.prt","CON.prt","LPT1.prt","NUL .prt","x:y.prt","part.prt.","wrong.stp"})
                ExpectDenied(normal,name);
            Console.WriteLine("PASS Unicode and 10 rejected path variants");
            if(args.Length>1) {
                if((File.GetAttributes(args[1]) & FileAttributes.ReparsePoint)==0) throw new Exception("Expected existing reparse point");
                ExpectDenied(args[1],leaf);
                Console.WriteLine("PASS existing junction, metadata only");
            } else Console.WriteLine("SKIP no existing junction available");
        }
    }
}
