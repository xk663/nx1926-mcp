using System;
using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace NxCad {
    class Fault : Exception {
        internal readonly JObject Error;
        internal Fault(string code,string message,string hint="Read nx_status and check arguments") : base(message) {
            Error = new JObject {{"code",code},{"message",message},{"hint",hint}};
        }
        internal static JObject Describe(Exception e) {
            var known = e as Fault;
            if (known != null) return known.Error;
            var nx = e as NXOpen.NXException;
            var result = new Fault(nx == null ? "BRIDGE_ERROR" : "NX_EXCEPTION",e.Message,
                "Inspect feature state, units, translator logs and licenses before retrying").Error;
            if (nx != null) result["nx_code"] = nx.ErrorCode;
            return result;
        }
    }
    class Job {
        internal string Id, Op;
        internal JObject Args, Reply;
        internal volatile bool Cancel;
        internal string Phase = "queued";
        internal int BudgetMs;
        internal int RemainingMs {get{return (int)Math.Max(0,BudgetMs-Watch.ElapsedMilliseconds);}}
        internal readonly Stopwatch Watch = Stopwatch.StartNew();
        internal readonly ManualResetEventSlim Done = new ManualResetEventSlim();
        internal void Check() {
            if (Cancel || RemainingMs==0) throw new Fault("CANCELLED","Stopped at operation boundary","Check request_status before editing");
        }
    }
    class Server {
        const int Limit = 262144;
        readonly string token;
        readonly TcpListener listener;
        readonly LinkedList<Job> queue = new LinkedList<Job>();
        readonly Dictionary<string,Job> jobs = new Dictionary<string,Job>();
        readonly SessionIds seen = new SessionIds(Entry.Home);
        Job running;
        readonly Queue<string> history = new Queue<string>();
        readonly SemaphoreSlim slots = new SemaphoreSlim(12);
        static readonly Encoding Utf8 = new UTF8Encoding(false,true);
        static readonly Regex Identifier = new Regex(@"\A[a-zA-Z0-9_-]{1,64}\z");

        internal Server(string secret,int port) {
            token=secret;
            listener=new TcpListener(IPAddress.Loopback,port);
            listener.ExclusiveAddressUse=true;
            listener.Start(12);
            new Thread(Accept){IsBackground=true, Name="NX MCP Listener"}.Start();
        }
        void Accept() {
            while(true) {
                try {
                    var client=listener.AcceptTcpClient();
                    if (!slots.Wait(0)) {client.Close();continue;}
                    ThreadPool.QueueUserWorkItem(_ => {
                        try { Serve(client); }
                        catch(Exception) { /* A lost connection never replays or undoes work. */ }
                        finally { client.Close(); slots.Release(); }
                    });
                } catch(SocketException) { Thread.Sleep(250); }
            }
        }
        static JObject Fail(string id,string code,string message,string hint="Check request fields and protocol 1") {
            return new JObject{{"id",id},{"ok",false},{"ms",0},{"error",new Fault(code,message,hint).Error}};
        }
        static JObject Success(string id,object data) {
            return new JObject{{"id",id},{"ok",true},{"ms",0},{"data",JToken.FromObject(data)}};
        }
        void Serve(TcpClient client) {
            client.NoDelay=true; client.ReceiveTimeout=Budgets.SocketIdleMs; client.SendTimeout=Budgets.SocketSendMs;
            using (var stream=client.GetStream())
            using (var frame=new MemoryStream()) {
                var buffer=new byte[8192];
                int n;
                while ((n=stream.Read(buffer,0,buffer.Length))>0) {
                    for (int i=0;i<n;i++) {
                        if (buffer[i]!=10 && frame.Length<Limit) { frame.WriteByte(buffer[i]);continue; }
                        if(buffer[i]!=10) { Send(stream,Fail(null,"TOO_LARGE","256 KiB request limit"));return; }
                        JObject msg;
                        try {
                            var line=Utf8.GetString(frame.GetBuffer(),0,(int)frame.Length);
                            using (var reader=new JsonTextReader(new StringReader(line)){MaxDepth=24, DateParseHandling=DateParseHandling.None}) {
                                msg=JObject.Load(reader);
                                if (reader.Read()) throw new JsonException();
                            }
                        } catch (Exception) {
                            Send(stream,Fail(null,"BAD_JSON","Expected one UTF-8 JSON object"));
                            frame.SetLength(0);continue;
                        }
                        frame.SetLength(0);
                        JObject reply;
                        try { reply=Handle(msg); }
                        catch(Exception) { reply=Fail(null,"BAD_REQUEST","Malformed envelope"); }
                        Send(stream,reply);
                    }
                }
            }
        }
        static void Send(NetworkStream stream,JObject reply) {
            var sw=Stopwatch.StartNew();
            var bytes=Utf8.GetBytes(reply.ToString(Formatting.None)+"\n");
            if(bytes.Length>4194304) bytes=Utf8.GetBytes(Fail((string)reply["id"],"RESULT_TOO_LARGE","Use a smaller query").ToString(Formatting.None)+"\n");
            if(reply["exec_ms"]!=null) Entry.Log(new {at=DateTime.UtcNow,id=(string)reply["id"],serialize_ms=sw.Elapsed.TotalMilliseconds,bytes=bytes.Length});
            stream.Write(bytes,0,bytes.Length);
        }
        JObject Handle(JObject msg) {
            string id=(string)msg["id"], op=(string)msg["op"];
            if (id==null || id==token || !Identifier.IsMatch(id) || msg["id"].Type!=JTokenType.String) return Fail(null,"BAD_REQUEST","Invalid id");
            if ((string)msg["token"]!=token) return Fail(id,"AUTH_FAILED","Token rejected","Run install.ps1 as the same Windows user");
            var args=msg["params"] as JObject;
            if(args==null || string.IsNullOrEmpty(op)) return Fail(id,"BAD_REQUEST","params must be an object");
            if(op=="sys.ping") return Success(id,new {protocol=1,session=Entry.SessionId});
            if(op=="sys.capabilities") return Success(id,new {protocol=1,tools=Cad.Tools});
            Job j;
            lock(queue) {
                if(op=="sys.request_status" || op=="sys.cancel") {
                    if(!jobs.TryGetValue((string)args["request_id"] ?? "",out j)) return Success(id,new {state="unknown"});
                    if(op=="sys.cancel" && j.Phase!="completed") {
                        j.Cancel=true;
                        if(j.Phase=="queued") StopQueued(j);
                    }
                    return Success(id,new {state=j.Phase,cancel_requested=j.Cancel,result=j.Reply});
                }
                if(!Cad.Known(op)) return Fail(id,"UNKNOWN_OPERATION","Use sys.capabilities");
                if (jobs.ContainsKey(id)) return Fail(id,"DUPLICATE_ID","Request already accepted","Use request_status");
                if (queue.Count>=8 || (running!=null && running.RemainingMs==0))
                    return Fail(id,"BRIDGE_BUSY","Queue full or NX operation overdue","Query the current request before editing");
                int budget=op=="sys.status" ? Budgets.StatusMs : Array.IndexOf(Cad.SolveOps,op)>=0 ? Budgets.SolveMs : Budgets.NormalMs;
                if(msg["budget_ms"]!=null) {
                    int remaining;
                    if(msg["budget_ms"].Type!=JTokenType.Integer || !int.TryParse(msg["budget_ms"].ToString(),out remaining) || remaining<=0)
                        return Fail(id,"BAD_REQUEST","Invalid operation budget");
                    budget=Math.Min(remaining,budget);
                }
                try {
                    if(!seen.Add(id)) return Fail(id,"DUPLICATE_ID","Request already accepted","Use request_status");
                } catch(IOException) {return Fail(id,"BRIDGE_BUSY","Session index unavailable","Check local storage");}
                  catch(UnauthorizedAccessException) {return Fail(id,"BRIDGE_BUSY","Session index unavailable","Check local permissions");}
                j=new Job{Id=id,Op=op,Args=args,BudgetMs=budget};
                jobs.Add(id,j);queue.AddLast(j);
            }
            if(!j.Done.Wait(j.RemainingMs)) {
                lock(queue) {
                    if(j.Phase=="queued") StopQueued(j);
                    if(j.Phase=="running") {
                        j.Cancel=true;
                        return Fail(id,"TIMEOUT","NX call still running","Query request_status. Do not repeat the request");
                    }
                }
            }
            return j.Reply;
        }
        // These transitions always hold the queue lock, including the dispatch/expiry race.
        void Complete(Job j,JObject response) {
            if(running==j) running=null;
            j.Reply=response;j.Phase="completed";j.Args=null;
            history.Enqueue(j.Id);
            if(history.Count>128) jobs.Remove(history.Dequeue());
            j.Done.Set();
        }
        void StopQueued(Job j) {
            queue.Remove(j);
            var response=Fail(j.Id,"CANCELLED",j.Cancel?"Cancelled before dispatch":"Queue wait expired","Operation did not start");
            response["error"]["rollback"]="not_started";
            response["ms"]=j.Watch.Elapsed.TotalMilliseconds;
            Complete(j,response);
        }
        // Only called by the UI thread. No network writes inside this method.
        internal void Dispatch() {
            Job j;
            lock(queue) {
                if (queue.Count==0) return;
                j=queue.First.Value;
                if(j.RemainingMs==0) {StopQueued(j);return;}
                queue.RemoveFirst();running=j;j.Phase="running";
            }
            double wait=j.Watch.Elapsed.TotalMilliseconds;
            JObject response;
            try {
                j.Check();
                response=Success(j.Id,Cad.Run(j));
            } catch(Exception e) {
                response=new JObject{{"id",j.Id},{"ok",false},{"error",Fault.Describe(e)}};
            }
            double total=j.Watch.Elapsed.TotalMilliseconds;
            response["ms"]=total;response["queue_ms"]=wait;response["exec_ms"]=total-wait;
            lock(queue) Complete(j,response);
            ThreadPool.QueueUserWorkItem(_=>Entry.Log(new {at=DateTime.UtcNow,id=j.Id,op=j.Op,ok=(bool)response["ok"],
                ms=total,queue_ms=wait,exec_ms=total-wait,code=response["error"]==null?null:response["error"]["code"],
                nx_code=response["error"]==null?null:response["error"]["nx_code"]}));
        }
    }
}
