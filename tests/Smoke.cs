using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.IO;
using LinkFlow;
class Smoke{
 static int stage=0;static Application app;static Manager m;static Window win;static string url,sha;static string file;static bool resumed=false;
 static void Click(Button b){if(!b.IsEnabled)throw new Exception(b.Name+" disabled");((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)).Invoke();}
 static Button Cmd(DependencyObject p,string tag){
    var b=p as Button;if(b!=null&&Convert.ToString(b.Tag)==tag)return b;
    for(int i=0;i<VisualTreeHelper.GetChildrenCount(p);i++){var c=Cmd(VisualTreeHelper.GetChild(p,i),tag);if(c!=null)return c;}return null;
 }
 static void Advance(string line){Console.WriteLine("PASS "+line);stage++;}
 static void Step(){
   var jobs=win.Get<ListBox>("Jobs");var r=jobs.Items.Cast<Row>().FirstOrDefault();
   if(r!=null&&r.Failed)throw new Exception(r.Job.Error);
   if(win.Get<TextBlock>("Notice").Text!="")throw new Exception(win.Get<TextBlock>("Notice").Text);
   if(stage==0){
     win.Get<TextBox>("Folder").Text=Disk.Root;
     win.Get<TextBox>("Urls").Text=url+"/slow";
     Click(win.Get<Button>("Parse"));Advance("parse from main window");
   }else if(stage==1||stage==6){
     Window dlg=app.Windows.Cast<Window>().FirstOrDefault(x=>x!=win&&x.IsVisible);
     if(dlg==null)return;
     if(stage==1){
       dlg.Get<TextBox>("NewName").Text=file;
       dlg.Get<TextBox>("Sha").Text=sha;Advance("custom file and expected SHA");
     }else{
       var ch=dlg.Get<CheckBox>("SelectAll");var list=dlg.Get<ListBox>("Results");
       if(list.Items.Count!=3)throw new Exception("candidate count");
       dlg.Get<TextBox>("Find").Text="x.zip";
       ch.IsChecked=true;ch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,ch));
       if(!dlg.Get<Button>("Start").IsEnabled)throw new Exception("select by filter");
       Advance("multiple files + filter + select");
     }
     Click(dlg.Get<Button>("Start"));
   }else if(stage==2&&r!=null&&r.Busy&&r.Work.Count>1024*256){
     Click(Cmd(jobs,"toggle"));Advance("pause button");
   }else if(stage==3&&r!=null&&!r.Busy){
     if(r.Job.State!="已暂停")throw new Exception("unexpected state "+r.Job.State);
     Click(Cmd(jobs,"toggle"));resumed=true;Advance("resume button");
   }else if(stage==4&&r!=null&&r.Done){
     if(!resumed||!File.Exists(r.Job.Full())||r.Job.Actual!=sha)throw new Exception("incomplete");
     File.Delete(r.Job.Full());
     Click(win.Get<Button>("Clear"));Advance("verified download, clear list");
   }else if(stage==5&&r==null){
     win.Get<TextBox>("Urls").Text=url+"/html";Click(win.Get<Button>("Parse"));Advance("page parser dialog");
   }else if(stage==7&&r!=null&&r.Done){
     if(jobs.Items.Count!=2)throw new Exception("filtered item count "+jobs.Items.Count);
     if(!jobs.Items.Cast<Row>().All(x=>x.Done))return;
     foreach(var row in jobs.Items.Cast<Row>()){if(!File.Exists(row.Job.Full()))throw new Exception("not on disk");File.Delete(row.Job.Full());}
     Advance("queued both, deduplicated filenames");win.Close();app.Shutdown(0);
   }
 }
 [STAThread]public static int Main(string[] args){
 try{
  app=new Application();Ui.Init();Disk.Root=Path.GetFullPath("work/uitest");Directory.CreateDirectory(Disk.Root);
  Disk.Store(Disk.LibraryFile,new Library());url=args[0];sha=args[1];file="中文 下载测试 "+Guid.NewGuid().ToString("N")+".bin";
  m=new Manager();win=m.Win;win.ShowInTaskbar=false;win.WindowStartupLocation=WindowStartupLocation.Manual;win.Left=-4000;win.Top=-3000;
  var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(45)};
  DateTime start=DateTime.UtcNow;
  timer.Tick+=(s,e)=>{try{if((DateTime.UtcNow-start).TotalSeconds>30)throw new Exception("timeout "+stage);Step();}catch(Exception error){Console.WriteLine(error);Environment.Exit(1);}};timer.Start();
  return app.Run(win);
 }catch(Exception ex){Console.WriteLine(ex);return 1;}
 }
}
