using NXOpen;
using System;
public class Journal {
    public static void Main(string[] args) {
        string output=Environment.GetEnvironmentVariable("NX_TEST_ACTIVE")+".log";
        try {
            System.IO.File.WriteAllText(output,"calling");
            Session.GetSession().Execute(Environment.GetEnvironmentVariable("NX_TEST_DLL"),"Entry","Main",new object[]{new string[0]});
            System.IO.File.AppendAllText(output," returned");
        } catch(Exception e) { System.IO.File.AppendAllText(output,e.ToString()); throw; }
    }
    public static int GetUnloadOption(string arg) { return (int)Session.LibraryUnloadOption.Immediately; }
}
