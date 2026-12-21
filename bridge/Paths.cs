using System;
using System.IO;
using System.Text.RegularExpressions;

namespace NxCad {
    internal static class Paths {
        internal static string Check(string output,string leaf,string extension,bool input=false) {
            bool exists;
            string path=ValidatedPath(output,leaf,extension,out exists);
            if(input && !exists) throw new Fault("FILE_NOT_FOUND",leaf,"Use a file under nx_status.output");
            if(!input && exists) throw new Fault("FILE_EXISTS",leaf,"Choose a new filename");
            return path;
        }
        // A loaded NX part can have a FullPath before its first save. Never use this for disk I/O.
        internal static string LoadedPart(string output,string leaf,out bool exists) {
            return ValidatedPath(output,leaf,".prt",out exists);
        }
        static string ValidatedPath(string output,string leaf,string extension,out bool exists) {
            if (string.IsNullOrWhiteSpace(leaf) || leaf.Length>100) throw UnsafePath();
            string root=Path.GetFullPath(output);
            if(!Regex.IsMatch(leaf,@"\A[\p{L}\p{Nd}_-][\p{L}\p{Nd}_ -]{0,79}"+Regex.Escape(extension)+@"\z",RegexOptions.IgnoreCase)
                || Regex.IsMatch(leaf,@"\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9]) *\.",RegexOptions.IgnoreCase)) throw UnsafePath();
            for (var dir=new DirectoryInfo(root);dir!=null;dir=dir.Parent)
                if(!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint)!=0) throw UnsafePath();
            string path=Path.GetFullPath(Path.Combine(root,leaf));
            if(!string.Equals(Path.GetDirectoryName(path),root,StringComparison.OrdinalIgnoreCase)) throw UnsafePath();
            FileAttributes? attributes=null;
            try {attributes=File.GetAttributes(path);} catch(FileNotFoundException) {}
            if(attributes.HasValue && (attributes.Value & (FileAttributes.ReparsePoint|FileAttributes.Directory))!=0) throw UnsafePath();
            exists=attributes.HasValue;
            return path;
        }
        internal static Fault UnsafePath() { return new Fault("PATH_DENIED","Unsafe filename or reparse point","Use a simple filename without directories under nx_status.output"); }
    }
}
