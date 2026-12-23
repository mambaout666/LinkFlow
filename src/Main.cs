using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using System.Diagnostics;
[assembly:System.Reflection.AssemblyTitle("LinkFlow")]
[assembly:System.Reflection.AssemblyProduct("LinkFlow 下载管理器")]
[assembly:System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly:System.Reflection.AssemblyFileVersion("1.0.0.0")]

namespace LinkFlow{
    internal sealed class Manager{
        public readonly Window Win;
        readonly ObservableCollection<Row> rows=new ObservableCollection<Row>();
        readonly Library library;
        readonly ListBox jobs;
        readonly ComboBox threads;
        readonly TextBox urls,folder;
        readonly DispatcherTimer timer;
        CancellationTokenSource parser;
        bool quitting,draining;int ticks;
        T G<T>(string name) where T:class{return Win.Get<T>(name);}
        public Manager(){
            Win=Ui.Xaml<Window>("Main.xaml");
            jobs=G<ListBox>("Jobs");urls=G<TextBox>("Urls");folder=G<TextBox>("Folder");threads=G<ComboBox>("Threads");
            Directory.CreateDirectory(Disk.Root);
            library=File.Exists(Disk.LibraryFile)?Disk.Load<Library>(Disk.LibraryFile):new Library();
            threads.ItemsSource=new int[]{1,2,4,6,8,12,16,24};threads.SelectedItem=library.Threads;if(threads.SelectedIndex<0)threads.SelectedItem=12;
            folder.Text=library.Folder;
            foreach(var r in library.Jobs){
                if(r.State!="已完成"&&r.State!="失败"){
                    r.State="已暂停";
                    try{var side=Disk.Resume(r);if(File.Exists(side)&&File.Exists(r.Part()))r.Progress=Disk.Load<SpanState>(side).Offset.Sum();}catch{}
                }
                rows.Add(new Row{Job=r});
            }
            jobs.ItemsSource=rows;

            Win.Height=Math.Min(Win.Height,SystemParameters.WorkArea.Height-12);
            Win.Width=Math.Max(Win.MinWidth,Math.Min(Win.Width,SystemParameters.WorkArea.Width-16));
            jobs.AddHandler(Button.ClickEvent,new RoutedEventHandler(ActionClick));
            jobs.MouseDoubleClick+=(s,e)=>{if(jobs.SelectedItem!=null&&e.OriginalSource is TextBlock)Locate((Row)jobs.SelectedItem);};
            jobs.PreviewMouseRightButtonDown+=(s,e)=>{var item=ItemsControl.ContainerFromElement(jobs,e.OriginalSource as DependencyObject) as ListBoxItem;if(item!=null)item.IsSelected=true;else jobs.SelectedItem=null;};
            var menu=new ContextMenu();
            Action<string,Action<Row>> add=(title,fn)=>{var m=new MenuItem{Header=title};m.Click+=(s,e)=>{var row=jobs.SelectedItem as Row;if(row!=null)fn(row);};menu.Items.Add(m);};
            add("复制下载链接",r=>{try{Clipboard.SetText(r.Job.Url());}catch{Notice("无法复制该链接。");}});
            add("复制完整路径",r=>{try{Clipboard.SetText(r.Job.Full());}catch{Notice("剪贴板忙，请重试。");}});
            add("任务详情",r=>MessageBox.Show(Win,r.Details,"任务详情"));
            menu.Items.Add(new Separator());
            add("重新解析",r=>{try{urls.Text=r.Job.Url();folder.Text=r.Job.Dir;urls.Focus();}catch{Notice("无法还原此链接。");}});
            add("移除任务",Remove);
            jobs.ContextMenu=menu;jobs.ContextMenuOpening+=(s,e)=>{if(jobs.SelectedItem==null)e.Handled=true;};
            foreach(string key in new[]{"All","Ongoing","Done"})G<RadioButton>(key).Checked+=(s,e)=>Filters();
            G<Button>("PauseAll").Click+=(s,e)=>{
                bool pause=rows.Any(x=>x.Busy||x.Waiting);
                draining=true;
                foreach(var r in rows.ToList())if(pause?(r.Busy||r.Waiting):(!r.Busy&&!r.Done))Toggle(r);
                draining=false;Save();Filters();Pump();
            };
            G<Button>("Clear").Click+=(s,e)=>{foreach(var r in rows.Where(x=>x.Done).ToList())rows.Remove(r);Save();Filters();};
            G<Button>("Min").Click+=(s,e)=>Win.WindowState=WindowState.Minimized;
            G<Button>("Max").Click+=(s,e)=>Win.WindowState=Win.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
            Win.StateChanged+=(s,e)=>{bool b=Win.WindowState==WindowState.Maximized;G<Border>("Frame").Margin=new Thickness(b?7:0);G<Button>("Max").Content=b?"\uE923":"\uE922";};
            G<Button>("Quit").Click+=(s,e)=>Win.Close();
            G<Button>("Browse").Click+=(s,e)=>Ui.Browse(Win,folder);
            G<Button>("OpenFolder").Click+=(s,e)=>{try{Ui.ShowFolder(Win,Ui.Folder(folder.Text),false);}catch(Exception ex){Notice(Texts.Error(ex));}};
            G<Button>("Paste").Click+=(s,e)=>Paste();
            G<Button>("Parse").Click+=(s,e)=>Parse();
            urls.TextChanged+=(s,e)=>{G<TextBlock>("Hint").Visibility=urls.Text==""?Visibility.Visible:Visibility.Collapsed;if(parser==null)Notice("");};
            urls.GotKeyboardFocus+=(s,e)=>G<Border>("UrlFrame").BorderBrush=Win.FindResource("Teal") as System.Windows.Media.Brush;
            urls.LostKeyboardFocus+=(s,e)=>G<Border>("UrlFrame").BorderBrush=Win.FindResource("Line") as System.Windows.Media.Brush;
            Win.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Enter&&Keyboard.Modifiers==ModifierKeys.None&&(urls.IsKeyboardFocused||folder.IsKeyboardFocused)){e.Handled=true;Parse();}
                if(e.Key==Key.V&&Keyboard.Modifiers==ModifierKeys.Control&&!(Keyboard.FocusedElement is TextBox)){e.Handled=true;Paste();}
                if(e.Key==Key.L&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;urls.Focus();urls.SelectAll();}
                if(e.Key==Key.Escape&&parser!=null)parser.Cancel();
            };
            timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(400)};timer.Tick+=(s,e)=>Tick();timer.Start();
            Win.Closing+=Closing;
            Win.Loaded+=(s,e)=>{urls.Focus();if(rows.Count>0)Filters();};
            Filters();Tick();
        }
        void Notice(string text){
            var t=G<TextBlock>("Notice");t.Text=text;t.Visibility=text==""?Visibility.Collapsed:Visibility.Visible;
        }
        void Paste(){
            try{var s=Clipboard.GetText().Trim();if(s==""){Notice("剪贴板中没有文本链接。");return;}
                urls.Text=s;urls.Focus();urls.CaretIndex=s.Length;
            }catch{Notice("无法读取剪贴板，请稍后重试。");}
        }
        void Save(){
            library.Jobs=rows.Select(x=>x.Job).ToList();
            library.Threads=(int)threads.SelectedItem;
            if(!String.IsNullOrWhiteSpace(folder.Text))library.Folder=folder.Text;
            try{Disk.Store(Disk.LibraryFile,library);}
            catch(Exception){Notice("无法保存任务列表，请确认程序所在目录可写。");}
        }
        void Filters(){
            bool all=G<RadioButton>("All").IsChecked==true,done=G<RadioButton>("Done").IsChecked==true;
            jobs.Items.Filter=x=>all||((Row)x).Done==done;
            int n=rows.Count(r=>r.Done);
            G<RadioButton>("All").Content="全部  "+rows.Count;
            G<RadioButton>("Ongoing").Content="未完成  "+(rows.Count-n);
            G<RadioButton>("Done").Content="已完成  "+n;
            G<Button>("Clear").IsEnabled=n>0;
            bool any=rows.Any(r=>r.Busy||r.Waiting);
            G<Button>("PauseAll").IsEnabled=n<rows.Count;
            G<TextBlock>("PauseText").Text=any||n==rows.Count?"全部暂停":"全部继续";
            G<TextBlock>("PauseGlyph").Text=any||n==rows.Count?"\uE769":"\uE768";
            G<StackPanel>("Empty").Visibility=jobs.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
            G<TextBlock>("EmptyTitle").Text=all?"还没有下载任务":done?"暂无已完成的任务":"没有未完成的任务";
            G<TextBlock>("EmptyHelp").Text=all?"粘贴链接并解析，勾选需要的文件即可开始下载":"可切换到「全部」查看下载列表";
        }
        void Tick(){
            long speed=0;int active=0;
            foreach(var row in rows.Where(x=>x.Busy)){row.Update();active++;speed+=row.Rate;}
            G<TextBlock>("Rate").Text=Texts.Size(speed)+"/s";
            G<TextBlock>("Footer").Text=quitting?"正在保存进度…":parser!=null?"正在识别可下载的文件…":active>0?"正在下载 "+active+" 项    ·    排队 "+rows.Count(r=>r.Waiting)+" 项":rows.Any(x=>x.Failed)?"有 "+rows.Count(x=>x.Failed)+" 个任务需要重试":"就绪";
            if(++ticks%25==0 && active>0)Save();
        }
        async void Parse(){
            if(parser!=null){parser.Cancel();return;}
            var lines=urls.Text.Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Trim()).Where(x=>x.Length>0).Distinct().ToArray();
            if(lines.Length==0||lines.Length>100){Notice("请粘贴 1 至 100 条 HTTP 或 HTTPS 链接，每行一条。");urls.Focus();return;}
            string dest;
            try{dest=Ui.Folder(folder.Text);}catch(Exception e){Notice(Texts.Error(e));return;}
            Notice("");parser=new CancellationTokenSource();var token=parser.Token;
            urls.IsReadOnly=true;G<Button>("Paste").IsEnabled=false;
            G<TextBlock>("ParseText").Text="取消解析";G<TextBlock>("ParseArrow").Text="\uE8BB";
            try {
                var groups=new List<Source>[lines.Length];var problems=new string[lines.Length];
                await Task.Run(()=>Parallel.For(0,lines.Length,new ParallelOptions{MaxDegreeOfParallelism=4,CancellationToken=token},i=>{
                    try{groups[i]=Pages.Parse(lines[i],token);}
                    catch(Exception e){problems[i]="第 "+(i+1)+" 行  "+Texts.Error(e);}
                }));
                if(token.IsCancellationRequested||quitting)return;
                var files=groups.Where(x=>x!=null).SelectMany(x=>x).GroupBy(x=>x.Url).Select(g=>g.First()).Take(2001).ToList();
                string err=string.Join("\n",problems.Where(x=>x!=null).Take(3));
                if(files.Count==0){Notice(err==""?"未找到可下载的文件。":err);return;}
                if(files.Count>2000){files.RemoveAt(2000);err="仅显示前 2000 个文件，请按子目录解析。\n"+err;}
                var dlg=new Picker(Win,files,dest,err);
                if(dlg.Win.ShowDialog()!=true||quitting)return;
                var prior=rows.Select(x=>x.Job.Full()).ToList();
                var newRows=new List<Row>();
                foreach(var x in dlg.Selection){
                    string name=Disk.Unique(dlg.Destination,x.Name,prior);
                    var entry=new Record{Dir=dlg.Destination,Name=name,Size=x.Size,Expected=x.Hash,Threads=(int)threads.SelectedItem};
                    if(entry.Full().Length>=259||entry.Part().Length>=259)throw new UserError("目标路径过长，请缩短文件名或保存路径。");
                    entry.SetUrl(x.Url);prior.Add(entry.Full());newRows.Add(new Row{Job=entry});
                }
                folder.Text=dlg.Destination;
                foreach(var x in newRows)rows.Add(x);
                urls.Text=string.Join(Environment.NewLine,lines.Where((x,i)=>problems[i]!=null));
                G<RadioButton>("All").IsChecked=true;Save();Filters();Pump();
                if(newRows.Count>0)jobs.ScrollIntoView(newRows[0]);
            }catch(Exception e){if(!token.IsCancellationRequested)Notice(Texts.Error(e));}
            finally{
                parser.Dispose();parser=null;
                urls.IsReadOnly=false;G<Button>("Paste").IsEnabled=true;
                G<TextBlock>("ParseText").Text="解析链接";G<TextBlock>("ParseArrow").Text="\uE72A";
                if(quitting)Finish();
            }
        }
        void Pump(){
            if(quitting||draining)return;
            foreach(var x in rows.Where(x=>x.Waiting&&!x.Busy).Take(Math.Max(0,2-rows.Count(x=>x.Busy))).ToList())Run(x);
        }
        async void Run(Row row){
            row.Job.State="下载中";row.Job.Error="";row.Work=new Transfer(row.Job);row.Cancel=new CancellationTokenSource();
            row.Updated=DateTime.UtcNow;row.Last=row.Job.Progress;row.Rate=0;
            var ct=row.Cancel.Token;row.Refresh();
            try{
                await Task.Run(()=>row.Work.Run(ct));
                row.Job.State="已完成";row.Job.Actual=row.Work.Calculated;
            }catch(Exception e){
                if(ct.IsCancellationRequested)row.Job.State="已暂停";
                else {row.Job.State="失败";row.Job.Error=Texts.Error(e);}
            }
            row.Update();
            if(row.Work.Expected!="")row.Job.Expected=row.Work.Expected;
            row.Cancel.Dispose();row.Work=null;row.Cancel=null;
            if(row.Removing)Forget(row);
            row.Refresh();Save();Filters();Pump();if(quitting)Finish();
        }
        void ActionClick(object sender,RoutedEventArgs e){
            var button=e.OriginalSource as Button;if(button==null)return;
            var row=button.DataContext as Row;if(row==null)return;
            switch(button.Tag as string){case "toggle":Toggle(row);break;case "locate":Locate(row);break;case "remove":Remove(row);break;}
        }
        void Locate(Row r){if(File.Exists(r.Job.Full()))Ui.ShowFolder(Win,r.Job.Full(),true);else Ui.ShowFolder(Win,r.Job.Dir,false);}
        void Toggle(Row row){
            if(row.Done){Locate(row);return;}
            if(row.Busy){row.Cancel.Cancel();row.Refresh();return;}
            row.Job.State=row.Waiting?"已暂停":"等待中";row.Job.Error="";row.Refresh();
            if(!draining){Save();Filters();Pump();}
        }
        void Forget(Row r){
            try{if(!r.Done)Disk.RemovePartial(r.Job);rows.Remove(r);}
            catch(Exception e){r.Removing=false;Notice("临时文件未能清理，"+Texts.Error(e));}
        }
        void Remove(Row r){
            if(r.Removing)return;
            if(!r.Done&&MessageBox.Show(Win,"移除任务并删除此任务的未完成分段？\n"+r.Name,"移除任务",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            if(r.Busy){r.Removing=true;r.Cancel.Cancel();return;}
            Forget(r);Save();Filters();Pump();
        }
        void Closing(object sender,CancelEventArgs e){
            if(quitting && !rows.Any(x=>x.Busy) && parser==null){timer.Stop();Save();return;}
            quitting=true;Win.IsEnabled=false;
            if(parser!=null)parser.Cancel();
            foreach(var row in rows){if(row.Busy)row.Cancel.Cancel();else if(row.Waiting)row.Job.State="已暂停";}
            e.Cancel=rows.Any(x=>x.Busy)||parser!=null;
            if(!e.Cancel)timer.Stop();Save();
        }
        void Finish(){if(!rows.Any(x=>x.Busy)&&parser==null)Win.Dispatcher.BeginInvoke(new Action(Win.Close));}
    }
    internal static class Program {
        [STAThread]
#if TESTUI
        static void Unused(){
#else
        static void Main(){
#endif
            bool own;
            using(var mutex=new Mutex(true,@"Local\LinkFlow_DownloadManager_1",out own)){
                if(!own){MessageBox.Show("LinkFlow 已经在运行，请从任务栏打开。","LinkFlow");return;}
                try{
                    var app=new Application();Ui.Init();
                    var m=new Manager();
                    app.Run(m.Win);
                }catch(Exception e){
                    MessageBox.Show("无法启动，请将程序放到可写目录。若此问题仍然存在，请保留 Data 文件夹。\n"+e.GetBaseException().Message,"LinkFlow",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
            }
        }
    }
}
