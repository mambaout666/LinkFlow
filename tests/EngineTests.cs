using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Linq;
using LinkFlow;
class EngineTests{
 static string url,digest;
 static void Check(bool ok,string label){if(!ok)throw new Exception("FAILED "+label);Console.WriteLine("PASS "+label);}
 static Record Make(string route,string h){
    var rec=new Record{Name=Guid.NewGuid().ToString("N")+".out",Dir=Disk.Root,Expected=h,Threads=4};
    rec.SetUrl(url+route);return rec;
 }
 static void Good(string route){
    Record rec=Make(route,digest);var job=new Transfer(rec);job.Run(CancellationToken.None);
    Check(job.Calculated==digest && File.Exists(rec.Full()) && !File.Exists(rec.Part())&&(route!="/drop"||job.Retries>0),route);File.Delete(rec.Full());
 }
 static int Main(string[] args){
 try{
 WebFiles.Init();url=args[0];digest=args[1];Disk.Root=Path.GetFullPath("work/fixtures");Directory.CreateDirectory(Disk.Root);
 if(args[2]=="pause"){
    var rec=Make("/slow",digest);var token=new CancellationTokenSource();var job=new Transfer(rec);
    var t=Task.Run(()=>{try{job.Run(token.Token);}catch(OperationCanceledException){}});
    for(int i=0;i<1800&&Interlocked.Read(ref job.Count)<1024*1024*2&&!t.IsCompleted;i++)Thread.Sleep(10);
    token.Cancel();t.Wait();rec.Progress=job.Count;
    Check(job.Count>0&&job.Count<job.Length&&!File.Exists(rec.Full())&&File.Exists(Disk.Resume(rec)),"pause + persistent checkpoint");
    Disk.Store(Disk.LibraryFile,rec);
    Check(!File.ReadAllText(Disk.LibraryFile).Contains("/slow"),"protected URL");
    return 0;
 }
 Record prior=Disk.Load<Record>(Disk.LibraryFile);
 var more=new Transfer(prior);more.Run(CancellationToken.None);
 long sent=long.Parse(new WebClient().DownloadString(url+"/total"));
 Check(more.Calculated==digest&&sent<more.Length+1024*1024,"second process resumes without re-fetching the full file");
 File.Delete(prior.Full());File.Delete(Disk.LibraryFile);
 var result=Pages.Parse(url+"/html",CancellationToken.None);
 Check(result.Count==3 && result[0].Name=="x.zip","static page, relative URL, duplicates");
 var f=WebFiles.Probe(url+"/redirect",CancellationToken.None);
 Check(f.Range && f.Name=="中文 test.bin","redirect + UTF8 filename");
 Good("/redirect");Good("/range200");Good("/drop");Good("/plain");Good("/stream");
 var empty=Make("/zero","");new Transfer(empty).Run(CancellationToken.None);Check(new FileInfo(empty.Full()).Length==0,"empty file");
 var existing=new Transfer(empty);try{existing.Run(CancellationToken.None);throw new Exception("overwrite");}catch(UserError){}
 Check(Disk.Unique(empty.Dir,empty.Name,new string[0])!=empty.Name,"protect existing file");File.Delete(empty.Full());
 foreach(string path in new[]{"/wrong","/file","/html"}){
    var rec=Make(path,new string('0',64));var t=new Transfer(rec);
    try{t.Run(CancellationToken.None);throw new Exception("unwanted success");}catch(UserError e){Console.WriteLine(e.Message);}
    Check(!File.Exists(rec.Full()),"no damaged output "+path);
    Disk.RemovePartial(rec);
 }
 Check(Texts.SafeName(@"..\..\..\CON.txt")=="_CON.txt","unsafe file names");
 Check(WebFiles.Direct("https://huggingface.co/abc/def/blob/main/foo.bin").EndsWith("/resolve/main/foo.bin"),"HF files");
 Check(WebFiles.Direct("https://github.com/owner/repo/blob/main/file.zip").StartsWith("https://raw.githubusercontent.com/owner/repo/main/"),"GitHub files");
 Check(WebFiles.Direct("https://modelscope.cn/models/aaa/bbb/blob/master/file.bin").EndsWith("/resolve/master/file.bin"),"ModelScope files");
 return 0;
 }catch(Exception ex){Console.WriteLine(ex);return 1;}
 }
}
