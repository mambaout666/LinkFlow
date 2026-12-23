using System;
using System.Windows;
using System.Windows.Controls;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Linq;
using LinkFlow;
class Preview {
 static void Snap(Window w,string name){
  w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-4000;w.Top=-3000;w.Show();
  w.UpdateLayout();w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));
  var v=(FrameworkElement)w;
  var bmp=new RenderTargetBitmap((int)v.ActualWidth,(int)v.ActualHeight,96,96,PixelFormats.Pbgra32);
  bmp.Render(v);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));using(var file=File.Create("work/"+name+".png"))enc.Save(file);
 }
 [STAThread]public static int Main(){
 try{
 var app=new Application();Ui.Init();Disk.Root=Path.GetFullPath(@"work\preview-data");
 var data=new Library();
 Disk.Store(Disk.LibraryFile,data);
 var m=new Manager();Snap(m.Win,"home");
 string[] samples={"MiniMax-H3_Ref2VA-Pruned-int8.safetensors","LinkFlow-v1.0-x64.zip","demo_1080p.mp4","assets_02.tar.gz"};
 var files=samples.Select((n,i)=>new Source{Name=n,Size=(long)(Math.Pow(8,4-i)*4477101),Url="https://example.org/"+n,Description="models/"+n,Range=true}).ToList();
 var p=new Picker(m.Win,files,data.Folder,"");Snap(p.Win,"picker");p.Win.Close();
 var p2=new Picker(m.Win,files.Take(1).ToList(),data.Folder,"");Snap(p2.Win,"single");p2.Win.Close();
 int j=0;
 foreach(var file in files){var r=new Record{Name=file.Name,Dir=data.Folder,Size=file.Size,Progress=file.Size*4/7,State=new[]{"已暂停","已完成","失败","已完成"}[j++]};if(r.State=="已完成")r.Progress=r.Size;if(r.State=="失败")r.Error="连接超时，请检查网络后重试。";r.SetUrl(file.Url);data.Jobs.Add(r);}
 Disk.Store(Disk.LibraryFile,data);
 var m2=new Manager();m2.Win.Get<TextBox>("Urls").Text="https://example.org/models/weights.bin";Snap(m2.Win,"jobs");
 m2.Win.Close();m.Win.Close();Console.WriteLine("preview OK");return 0;
 }catch(Exception e){Console.WriteLine(e);return 1;}
 }
}
