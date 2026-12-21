using System;
using System.IO;
using System.Text;
using System.Collections.Generic;

namespace NxCad {
    // Access is serialized by Server. Keep exact IDs even after replies expire.
    internal sealed class SessionIds : IDisposable {
        const int BucketCount=65536, MemoryLimit=4096;
        readonly string directory;
        HashSet<string> recent=new HashSet<string>(StringComparer.Ordinal);
        long[] heads;
        FileStream file;
        BinaryReader reader;
        BinaryWriter writer;

        internal SessionIds(string directory) {this.directory=directory;}
        internal bool Add(string id) {
            if(recent!=null) {
                if(recent.Count<MemoryLimit) return recent.Add(id);
                if(recent.Contains(id)) return false;
                try {
                    var path=Path.Combine(directory,"ids-"+Guid.NewGuid().ToString("N")+".tmp");
                    if((File.GetAttributes(directory) & FileAttributes.ReparsePoint)!=0) throw new IOException("Invalid session directory");
                    file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,4096,
                                        FileOptions.DeleteOnClose | FileOptions.RandomAccess);
                    reader=new BinaryReader(file,Encoding.ASCII,true);
                    writer=new BinaryWriter(file,Encoding.ASCII,true);
                    heads=new long[BucketCount];
                    foreach(var value in recent) Append(value, Bucket(value));
                    recent=null;
                } catch {Dispose();throw;}
            }
            int bucket=Bucket(id);
            // Offsets are stored plus one, so a zero-initialized bucket means empty.
            for(long next=heads[bucket];next!=0;) {
                file.Position=next-1;
                next=reader.ReadInt64();
                if(reader.ReadString()==id) return false;
            }
            Append(id,bucket);
            return true;
        }
        static int Bucket(string id) {return id.GetHashCode() & (BucketCount-1);}
        void Append(string id,int bucket) {
            long start=file.Seek(0,SeekOrigin.End);
            writer.Write(heads[bucket]);writer.Write(id);
            heads[bucket]=start+1;
        }
        public void Dispose() {if(file!=null) file.Dispose();}
    }
}
