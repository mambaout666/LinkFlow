using System;using LinkFlow;using System.Linq;using System.Threading;using System.IO;
class Probe{
 public static void Main(string[] args){WebFiles.Init();Disk.Root=Path.GetFullPath(@"work\probe");Directory.CreateDirectory(Disk.Root);
 System.Threading.Tasks.Parallel.ForEach(args,x=>{try{
 var result=Pages.Parse(x,CancellationToken.None);
 Console.WriteLine("{0}: {1} => {2}",new Uri(x).Host,result.Count,string.Join(", ", result.Take(3).Select(y=>y.Name+" "+y.Size)));
 if(result.Count==1 && result[0].Size>0 && result[0].Size<1024*1024*10){
 var rec=new Record{Name=Guid.NewGuid().ToString("N")+"-test.dat",Dir=Disk.Root,Expected=result[0].Hash};
 rec.SetUrl(result[0].Url);
 var job=new Transfer(rec);job.Run(CancellationToken.None);
 Console.WriteLine("{0} downloaded={1} hash={2}",result[0].Name,job.Count,job.Calculated);
 File.Delete(rec.Full());
 }
 }catch(Exception e){Console.WriteLine(new Uri(x).Host+" "+e.GetType().Name+" "+e.Message.Substring(0,Math.Min(150,e.Message.Length)));Environment.ExitCode=1;}});
 }
}
