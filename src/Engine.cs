using System;
using System.IO;
using System.Net;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Diagnostics;
using System.Web.Script.Serialization;
using System.Text;
using System.Security.Cryptography;

namespace LinkFlow {
    internal sealed class Record {
        public string Id=Guid.NewGuid().ToString("N"),Link="",Name="",Dir="",Expected="",Actual="",Origin="",State="等待中",Error="";
        public long Size=-1,Progress=0;
        public int Threads=12;
        public string Full(){return Path.Combine(Dir,Name);}
        public string Part(){return Path.Combine(Dir,".lf-"+Id+".part");}
        public void SetUrl(string url){
            Origin=new Uri(url).Host;
            Link=Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(url),null,DataProtectionScope.CurrentUser));
        }
        public string Url(){return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Link),null,DataProtectionScope.CurrentUser));}
    }
    internal sealed class Library{
        public string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
        public int Threads=12;
        public List<Record> Jobs=new List<Record>();
    }
    internal static class Disk{
        public static string Root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Data");
        public static string Resume(Record r){return Path.Combine(Root,r.Id+".state");}
        public static string LibraryFile {get{return Path.Combine(Root,"tasks.json");}}
        public static void Store(string path,object value){
            Directory.CreateDirectory(Root);
            string scratch=path+".new";
            var data=Encoding.UTF8.GetBytes(new JavaScriptSerializer{MaxJsonLength=32*1024*1024}.Serialize(value));
            using(var f=new FileStream(scratch,FileMode.Create,FileAccess.Write,FileShare.None)){f.Write(data,0,data.Length);f.Flush(true);}
            if(File.Exists(path))File.Replace(scratch,path,null);else File.Move(scratch,path);
        }
        public static T Load<T>(string path){return new JavaScriptSerializer{MaxJsonLength=32*1024*1024}.Deserialize<T>(File.ReadAllText(path,Encoding.UTF8));}
        public static string Unique(string directory,string file,IEnumerable<string> pending){
            string name=Texts.SafeName(file),stem=Path.GetFileNameWithoutExtension(name),ext=Path.GetExtension(name);
            var taken=new HashSet<string>(pending,StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<100000;i++){
                string candidate=i==0?name:stem+" ("+i+")"+ext;
                string full=Path.Combine(directory,candidate);
                if(!File.Exists(full)&&!Directory.Exists(full)&&!taken.Contains(full))return candidate;
            }
            throw new UserError("同名文件过多，换一个名称再试。");
        }
        public static void RemovePartial(Record r){
            Guid id;if(!Guid.TryParseExact(r.Id,"N",out id))return;
            File.Delete(r.Part());File.Delete(Resume(r));
        }
    }
    internal sealed class SpanState {
        public long Size,Chunk;
        public string Validator="",Hash="";
        public long[] Offset;
    }
    internal sealed class Transfer {
        const int BufferSize=128*1024;
        readonly Record job;
        readonly object disk=new object();
        SpanState map;
        string url;
        public volatile string Stage="连接中";
        public long Count,Length=-1,Scanned;
        public int Retries,Active;
        public bool Range;
        public string Calculated="",Expected="";
        public Transfer(Record job){this.job=job;Length=job.Size;Count=job.Progress;}
        private static void Wait(int ms,CancellationToken token){if(token.WaitHandle.WaitOne(ms))token.ThrowIfCancellationRequested();}
        static bool Again(Exception e,int retry,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            if(retry>=8 || e is UserError || e is UnauthorizedAccessException)return false;
            var http=e as HttpFailure;
            if(http!=null&&!http.Transient)return false;
            if(!(e is IOException || e is WebException || e is TimeoutException))return false;
            int ms=Math.Min(12000,650*(1<<retry));
            if(http!=null&&http.RetryDelay>0)ms=Math.Max(ms,http.RetryDelay*1000);
            Wait(ms,ct);return true;
        }
        Source Inspect(CancellationToken ct){
            for(int attempt=0;;attempt++){
                try{
                    var s=WebFiles.Probe(url,ct);
                    if(s==null)throw new UserError("下载地址返回了网页，请重新解析或提供已授权的文件直链。");
                    return s;
                }catch(Exception e){
                    if(attempt>=3 ||!Again(e,attempt,ct))throw;
                    Interlocked.Increment(ref Retries);
                }
            }
        }
        static void EnsureSpace(string file,long need){
            if(need<=0)return;
            var root=Path.GetPathRoot(file);
            if(root.StartsWith(@"\\"))return;
            var drive=new DriveInfo(root);
            if(drive.IsReady&&drive.AvailableFreeSpace<need)throw new UserError("保存盘剩余空间不足，需要约 "+Texts.Size(need)+"。");
        }
        public void Run(CancellationToken ct){
            url=job.Url();
            if(File.Exists(job.Full()))throw new UserError("目标文件已经存在，已停止以保护原文件。");
            Directory.CreateDirectory(job.Dir);
            var info=Inspect(ct);
            ct.ThrowIfCancellationRequested();
            if(job.Expected!=""&&info.Hash!=""&&job.Expected!=info.Hash)throw new UserError("来源的 SHA-256 已发生变化，请重新解析。");
            Expected=string.IsNullOrEmpty(job.Expected)?info.Hash:job.Expected;
            Length=info.Size;
            Range=info.Range&&Length>0;
            if(Range)Segments(info,ct);else Serial(ct);
            ct.ThrowIfCancellationRequested();
            if(new FileInfo(job.Part()).Length!=Length||Count!=Length)throw new UserError("文件长度不一致，未生成最终文件。");
            if(Expected.Length>0){
                Stage="校验中";
                using(var f=new FileStream(job.Part(),FileMode.Open,FileAccess.Read,FileShare.Read,1024*1024,FileOptions.SequentialScan))
                using(var sha=SHA256.Create()){
                    var block=new byte[2*1024*1024];int read;
                    while((read=f.Read(block,0,block.Length))>0){ct.ThrowIfCancellationRequested();sha.TransformBlock(block,0,read,null,0);Interlocked.Add(ref Scanned,read);}
                    sha.TransformFinalBlock(block,0,0);
                    Calculated=BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
                }
                if(Calculated!=Expected){
                    File.Delete(Disk.Resume(job));Count=0;
                    throw new UserError("SHA-256 校验失败，未保存为正式文件。请核对来源和校验值，重试会重新下载。");
                }
            }
            ct.ThrowIfCancellationRequested();
            File.Move(job.Part(),job.Full());
            try{File.Delete(Disk.Resume(job));}catch(IOException){}
            Stage="已完成";
        }
        void Serial(CancellationToken ct){
            Stage="单流下载";
            File.Delete(Disk.Resume(job));
            for(int retry=0;;retry++){
                ct.ThrowIfCancellationRequested();Count=0;
                try{
                    using(var c=Connection.Open(url,-1,-1,null,ct)){
                        if(c.Response.StatusCode!=HttpStatusCode.OK||c.Ranged||WebFiles.Html(c.Response))throw new UserError("服务器没有返回完整文件。");
                        Length=c.Compressed?-1:c.Response.ContentLength;
                        using(var output=new FileStream(job.Part(),FileMode.Create,FileAccess.Write,FileShare.Read,BufferSize)){
                            EnsureSpace(job.Part(),Length);
                            using(var input=c.Body()){
                                byte[] block=new byte[BufferSize];int n;
                                while((n=input.Read(block,0,block.Length))>0){
                                    ct.ThrowIfCancellationRequested();
                                    output.Write(block,0,n);Interlocked.Add(ref Count,n);
                                }
                            }
                            if(Length>=0&&Count!=Length)throw new EndOfStreamException();
                            Length=Count;output.Flush(true);
                        }
                    }
                    return;
                }catch(Exception e){if(retry>=3||!Again(e,retry,ct))throw;Interlocked.Increment(ref Retries);}
            }
        }
        void Segments(Source meta,CancellationToken ct){
            string side=Disk.Resume(job);
            long chunk=Length<64L*1024*1024?2L<<20:(Length<1024L*1024*1024?8L<<20:32L<<20);
            chunk=Math.Max(chunk,Length/60000+1);
            int n=(int)((Length-1)/chunk+1);
            map=new SpanState{Size=Length,Chunk=chunk,Validator=meta.Validator,Hash=Expected,Offset=new long[n]};
            bool previous=File.Exists(job.Part());
            if(previous&&File.Exists(side)&&new FileInfo(job.Part()).Length==Length){
                SpanState old=null;try{old=Disk.Load<SpanState>(side);}catch(ArgumentException){}catch(InvalidOperationException){}
                if(old!=null&&old.Chunk==chunk&&old.Size==Length&&old.Offset!=null&&old.Offset.Length==n&&
                   ((Expected.Length>0&&Expected==old.Hash)||(!String.IsNullOrEmpty(meta.Validator)&&old.Validator==meta.Validator&&old.Hash==Expected))){
                    for(int i=0;i<n;i++)if(old.Offset[i]>=0&&old.Offset[i]<=Math.Min(chunk,Length-i*chunk))map.Offset[i]=old.Offset[i];
                }
            }
            Count=map.Offset.Sum();Stage="准备空间";
            if(previous&&Count==0)File.Delete(side);
            using(var output=new FileStream(job.Part(),previous?FileMode.Open:FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read,BufferSize,FileOptions.RandomAccess)){
                EnsureSpace(job.Part(),Length-output.Length);
                output.SetLength(Length);
                Disk.Store(side,map);
                int index=-1;Exception first=null;var last=Stopwatch.StartNew();
                Stage="下载中";
                using(var failed=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                    var token=failed.Token;
                    var workers=Enumerable.Range(0,Math.Min(n,Math.Max(1,Math.Min(24,job.Threads)))).Select(w=>Task.Run(()=>{
                        try{
                            byte[] buffer=new byte[BufferSize];int i;
                            while((i=Interlocked.Increment(ref index))<n){
                                token.ThrowIfCancellationRequested();
                                long origin=i*chunk,end=Math.Min(Length,origin+chunk)-1;
                                int retry=0;
                                while(origin+map.Offset[i]<=end){
                                    token.ThrowIfCancellationRequested();
                                    long start=origin+map.Offset[i];
                                    try{
                                        using(var c=Connection.Open(url,start,end,meta.Validator,token)){
                                            if(!c.Ranged||c.Compressed||WebFiles.Html(c.Response))
                                                throw new UserError("服务器改变了文件或停止分段服务。请重试，或重新解析新地址。");
                                            WebFiles.CheckRange(c.Response,start,end,Length);
                                            if((Expected!=""&&c.Hash!=""&&Expected!=c.Hash)||
                                                (meta.ETag!=""&&c.Response.Headers["ETag"]!=null&&meta.ETag!=c.Response.Headers["ETag"]))
                                                throw new UserError("服务器上的文件已变化，请重新解析。");
                                            var speed=Stopwatch.StartNew();long before=map.Offset[i];long pos=start;
                                            using(var input=c.Body()){
                                                Interlocked.Increment(ref Active);
                                                try{
                                                    while(pos<=end){
                                                        token.ThrowIfCancellationRequested();
                                                        int k=input.Read(buffer,0,(int)Math.Min(end+1-pos,buffer.Length));
                                                        if(k==0)throw new EndOfStreamException();
                                                        lock(disk){
                                                            output.Position=pos;output.Write(buffer,0,k);
                                                            pos+=k;map.Offset[i]+=k;Interlocked.Add(ref Count,k);
                                                            if(last.ElapsedMilliseconds>=4000){output.Flush(true);Disk.Store(side,map);last.Restart();}
                                                        }
                                                        if(speed.ElapsedMilliseconds>24000){
                                                            if(map.Offset[i]-before<3*1024*1024&&retry<3&&end-pos>2*1024*1024&&Active>1)throw new TimeoutException();
                                                            before=map.Offset[i];speed.Restart();
                                                        }
                                                    }
                                                }finally{Interlocked.Decrement(ref Active);}
                                            }
                                        }
                                    }catch(Exception ex){if(!Again(ex,retry++,token))throw;Interlocked.Increment(ref Retries);}
                                }
                            }
                        }catch(Exception e){
                            if(Interlocked.CompareExchange(ref first,e,null)==null)failed.Cancel();
                        }
                    })).ToArray();
                    try{Task.WaitAll(workers);}
                    finally{output.Flush(true);Disk.Store(side,map);}
                    ct.ThrowIfCancellationRequested();
                    if(first!=null)throw first;
                }
            }
        }
    }
}
