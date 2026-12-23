using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Reflection;

namespace LinkFlow {
    static class Ui {
        public static T Get<T>(this Window w,string name) where T:class {return (T)w.FindName(name);}
        public static T Xaml<T>(string file) {
            using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream(file))return (T)XamlReader.Load(s);
        }
        public static void Init(){
            WebFiles.Init();
            Application.Current.Resources=Xaml<ResourceDictionary>("Theme.xaml");
        }
        public static string Folder(string text){
            string v=Environment.ExpandEnvironmentVariables(text.Trim().Trim('"'));
            if(v.Length<3||!Path.IsPathRooted(v)||(!v.StartsWith(@"\\")&&v[2]!='\\'&&v[2]!='/')||v.StartsWith(@"\\?\")||v.StartsWith(@"\\.\"))
                throw new UserError("请填写完整的保存目录，例如 D:\\Downloads。");
            string path=Path.GetFullPath(v);
            if(File.Exists(path))throw new UserError("请指定文件夹，不能使用已有文件作为目录。");
            return path;
        }
        public static void ShowFolder(Window owner,string path,bool select){
            try{
                if(!select && !Directory.Exists(path))throw new UserError("该文件夹尚不存在，开始下载时会创建。");
                Process.Start(new ProcessStartInfo("explorer.exe",(select?"/select,":"")+"\""+path+"\""){UseShellExecute=false});
            }catch(Exception e){MessageBox.Show(owner,Texts.Error(e),"打开文件夹");}
        }
        [ComImport,Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class NativeDialog{}
        [ComImport,Guid("42f85136-db7e-439c-85f1-e4075d135fc8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog{
            [PreserveSig]int Show(IntPtr hwnd);
            void SetFileTypes();void SetFileTypeIndex();void GetFileTypeIndex();void Advise();void Unadvise();
            void SetOptions(uint flags);void GetOptions(out uint flags);
            void SetDefaultFolder(IShellItem it);void SetFolder(IShellItem it);
            void GetFolder();void GetCurrentSelection();void SetFileName();void GetFileName();
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)]string title);
            void SetOkButtonLabel();void SetFileNameLabel();void GetResult(out IShellItem it);
        }
        [ComImport,Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem{void BindToHandler();void GetParent();void GetDisplayName(uint type,[MarshalAs(UnmanagedType.LPWStr)]out string name);}
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
        static extern void SHCreateItemFromParsingName(string path,IntPtr ctx,ref Guid id,out IShellItem it);
        public static void Browse(Window owner,TextBox input){
            var dlg=(IFileDialog)new NativeDialog();
            try{
                dlg.SetOptions(0x20|0x40|0x800|0x2000000);dlg.SetTitle("选择保存文件夹");
                if(Directory.Exists(input.Text)){IShellItem current;Guid iid=typeof(IShellItem).GUID;
                    SHCreateItemFromParsingName(input.Text,IntPtr.Zero,ref iid,out current);dlg.SetFolder(current);Marshal.ReleaseComObject(current);}
                if(dlg.Show(new WindowInteropHelper(owner).Handle)!=0)return;
                IShellItem it;dlg.GetResult(out it);string name;it.GetDisplayName(0x80058000,out name);Marshal.ReleaseComObject(it);
                input.Text=name;input.CaretIndex=name.Length;
            }catch(COMException){MessageBox.Show(owner,"无法打开目录选择器，可以直接输入保存路径。");}
            finally{Marshal.ReleaseComObject(dlg);}
        }
    }
    internal class PickRow:INotifyPropertyChanged{
        internal Source File;internal Action Refresh;bool pick;
        public event PropertyChangedEventHandler PropertyChanged;
        public bool Pick {get{return pick;}set{pick=value;if(PropertyChanged!=null)PropertyChanged(this,new PropertyChangedEventArgs("Pick"));if(Refresh!=null)Refresh();}}
        public string Name {get{return File.Name;}}
        public string Bytes {get{return Texts.Size(File.Size);}}
        public string Detail {get{return File.Host+(File.Description!=""?"    ·    "+File.Description:File.Range?(File.Validator!=""||File.Hash!=""?"    ·    支持分段续传":"    ·    支持分段，暂停后可能重下"):"    ·    单连接，暂停后重新下载")+(File.Hash!=""?"    ·    SHA-256":"");}}
    }
    internal class Picker {
        public Window Win;public List<Source> Selection;public string Destination;
        List<PickRow> all;
        bool adjusting;
        public Picker(Window owner,List<Source> sources,string folder,string errors){
            Win=Ui.Xaml<Window>("Pick.xaml");Win.Owner=owner;
            bool single=sources.Count==1;
            var list=Win.Get<ListBox>("Results");var find=Win.Get<TextBox>("Find");
            var allCheck=Win.Get<CheckBox>("SelectAll");
            var start=Win.Get<Button>("Start");var name=Win.Get<TextBox>("NewName");
            var dest=Win.Get<TextBox>("Dest");var sha=Win.Get<TextBox>("Sha");dest.Text=folder;
            Win.Get<TextBlock>("Headline").Text=single?"确认下载":"选择文件  ·  "+sources.Count+" 项";
            if(errors!=""){var alert=Win.Get<TextBlock>("Alert");alert.Text=errors;alert.ToolTip=errors;alert.Visibility=Visibility.Visible;}
            if(single){
                name.Text=sources[0].Name;
                Win.Height=errors.Length==0?414:462;Win.MinHeight=Win.Height;
                find.Visibility=Win.Get<TextBlock>("FindLabel").Visibility=Visibility.Collapsed;
                sha.TextChanged+=(s,e)=>Win.Get<TextBlock>("ShaHint").Visibility=sha.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
                sha.Text=sources[0].Hash;sha.IsReadOnly=sha.Text!="";
                allCheck.Content="  下载文件";
            }else Win.Get<Grid>("Single").Visibility=Visibility.Collapsed;
            all=sources.Select(x=>new PickRow{File=x,Pick=single}).ToList();
            list.ItemsSource=all;
            Action update=()=>{
                if(adjusting)return;
                var items=all.Where(x=>x.Pick).ToList();
                start.Content=items.Count==0?"请选择文件":"开始下载"+(single?"":"  ("+items.Count+")");
                start.IsEnabled=items.Count>0;
                Win.Get<TextBlock>("Summary").Text=(items.Count>0&&items.All(x=>x.File.Size>=0)?Texts.Size((long)items.Sum(x=>(double)x.File.Size))+"    ·    ":"")+"同名文件将自动编号";
                allCheck.IsChecked=list.Items.Count>0&&list.Items.Cast<PickRow>().All(x=>x.Pick);
            };
            foreach(var x in all)x.Refresh=update;
            allCheck.Click+=(s,e)=>{adjusting=true;foreach(PickRow x in list.Items)x.Pick=allCheck.IsChecked==true;adjusting=false;update();};
            find.TextChanged+=(s,e)=>{list.Items.Filter=x=>((PickRow)x).Detail.IndexOf(find.Text,StringComparison.OrdinalIgnoreCase)>=0||((PickRow)x).Name.IndexOf(find.Text,StringComparison.OrdinalIgnoreCase)>=0;update();};
            Win.Get<Button>("Change").Click+=(s,e)=>Ui.Browse(Win,dest);
            start.Click+=(s,e)=>{
                try{
                    Destination=Ui.Folder(dest.Text);
                    if(single){
                        var n=name.Text.Trim();
                        if(n==""||Texts.SafeName(n)!=n)throw new UserError("请填写有效的 Windows 文件名，不含路径或特殊字符。");
                        var h=Texts.Sha(sha.Text.Trim());
                        if(sha.Text.Trim()!=""&&h=="")throw new UserError("SHA-256 应为 64 位十六进制，或留空。");
                        sources[0].Name=n;sources[0].Hash=h;
                    }
                    Selection=all.Where(x=>x.Pick).Select(x=>x.File).ToList();
                    if(Selection.Count>500)throw new UserError("每次最多添加 500 个任务，请分批勾选。");
                    Win.DialogResult=true;
                }catch(Exception ex){var warn=Win.Get<TextBlock>("Warn");warn.Text=Texts.Error(ex);warn.Visibility=Visibility.Visible;}
            };
            update();
        }
    }
    internal class Row:INotifyPropertyChanged {
        internal Record Job;
        internal Transfer Work;
        internal CancellationTokenSource Cancel;
        internal bool Removing;
        internal long Rate,Last;internal DateTime Updated=DateTime.UtcNow;
        internal bool Busy {get{return Cancel!=null;}}
        internal bool Done {get{return Job.State=="已完成";}}
        internal bool Waiting {get{return Job.State=="等待中";}}
        internal bool Failed {get{return Job.State=="失败";}}
        public event PropertyChangedEventHandler PropertyChanged;
        public void Refresh(){if(PropertyChanged!=null)PropertyChanged(this,new PropertyChangedEventArgs(""));}
        public string Name {get{return Job.Name;}}
        public string Ext {get{string x=Path.GetExtension(Name).TrimStart('.').ToUpperInvariant();return x=="SAFETENSORS"?"MODEL":x.Length>6||x==""?"FILE":x;}}
        public string Details {get{return Job.Full()+"\n"+Job.Origin+"   ·   最多 "+Job.Threads+" 个连接"+(Job.Error!=""?"\n"+Job.Error:"")+(Job.Expected!=""?"\nSHA-256   "+Job.Expected:"");}}
        public Visibility ToggleVisibility {get{return Done?Visibility.Collapsed:Visibility.Visible;}}
        public string Glyph {get{return Done?"\uE8B7":Busy||Waiting?"\uE769":Failed?"\uE72C":"\uE768";}}
        public string ActionLabel {get{return Done?"定位文件":Busy||Waiting?"暂停":Failed?"重试":"继续";}}
        public string Accent{get{return Failed?"#BA492C":Done?"#078277":Busy?"#126CB4":"#60778D";}}
        public string Tint{get{return Failed?"#FCEDE8":Done?"#E1F5F0":Busy?"#E4F1FD":"#EDF2F6";}}
        public string SubColor{get{return Failed?"#BA492C":"#62788A";}}
        public double Progress{get{return Done?100:Job.Size<=0?0:Math.Min(100,Job.Progress*100.0/Job.Size);}}
        public string Badge {get{
            if(!Busy)return Job.State;
            if(Cancel.IsCancellationRequested)return "暂停中";
            if(Work.Stage=="校验中")return "校验中  "+(Job.Size<=0?0:Work.Scanned*100/Job.Size)+"%";
            return Work.Stage+(Job.Size>0?"   "+Progress.ToString("0.0")+"%":"");
        }}
        public string Info{get{
            if(Failed)return Job.Error;
            if(Done)return Texts.Size(Job.Size)+(Job.Actual!=""?"    ·    SHA-256 已验证":"")+"    ·    "+Job.Dir;
            string info=Texts.Size(Job.Progress)+" / "+Texts.Size(Job.Size);
            if(!Busy)return info+"    ·    "+Job.Origin;
            if(Work.Stage=="校验中")return "正在核对 SHA-256    ·    "+Texts.Size(Work.Scanned)+" / "+Texts.Size(Job.Size);
            string eta="";
            if(Rate>0&&Job.Size>Job.Progress){
                double sec=(Job.Size-Job.Progress)/(double)Rate;
                eta=sec>86400?"":("    ·    剩余 "+TimeSpan.FromSeconds(sec).ToString(sec>=3600?@"h\:mm\:ss":@"m\:ss"));
            }
            return info+"    ·    "+Texts.Size(Rate)+"/s"+eta+(Work.Range?"    ·    "+Work.Active+" 连接":"")+(Work.Retries>0?"    ·    重试 "+Work.Retries+" 次":"");
        }}
        public void Update(){
            if(Work==null)return;
            long current=Interlocked.Read(ref Work.Count);DateTime now=DateTime.UtcNow;
            double seconds=(now-Updated).TotalSeconds;
            if(seconds>=0.48){
                long v=(long)(Math.Max(0,current-Last)/seconds);Rate=Rate==0?v:(Rate*2+v)/3;
                if(Work.Stage=="校验中")Rate=0;
                Last=current;Updated=now;
            }
            Job.Size=Interlocked.Read(ref Work.Length);Job.Progress=current;
            Refresh();
        }
    }
}
