using Microsoft.Win32;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Porta;
public partial class MainWindow
{
    readonly Queue<Transfer> queue=new();
    readonly Stopwatch timer=new();
    readonly DispatcherTimer ticker=new() {Interval=TimeSpan.FromMilliseconds(150)};
    CancellationTokenSource? busy;
    volatile Meter? latest;
    string operation="";
    Point? start;
    Entry? held;
    bool dragging;

    void Upload(object sender,RoutedEventArgs e)
    {
        if(loading) return;
        var choose=new OpenFileDialog{Title=T("ChooseUpload"),Multiselect=true};
        if(choose.ShowDialog(this)==true) Enqueue(new(true,choose.FileNames,current));
    }
    void Download(object sender,RoutedEventArgs e)
    {
        var items=Selected();
        if(items.Length==0 || loading) return;
        if(items.Any(x=>!x.Regular && !x.Folder)) { Error(T("Deselect"));return; }
        var choose=new OpenFolderDialog{ Title=T("ChooseTarget"),Multiselect=false };
        if(choose.ShowDialog(this)==true) Enqueue(new(false,items.Select(x=>x.Path).ToArray(),choose.FolderName));
    }
    void DragOverBrowser(object sender,DragEventArgs e)
    {
        e.Handled=true;
        e.Effects=DragDropEffects.None;
        if(dragging || loading || client==null || !e.Data.GetDataPresent(DataFormats.FileDrop) || !e.AllowedEffects.HasFlag(DragDropEffects.Copy)) return;
        e.Effects=DragDropEffects.Copy;
        DropPath.Text=current;
        DropZone.Visibility=Visibility.Visible;
    }
    void DragLeaveBrowser(object sender,DragEventArgs e) => DropZone.Visibility=Visibility.Collapsed;
    void Dropped(object sender,DragEventArgs e)
    {
        DropZone.Visibility=Visibility.Collapsed;
        e.Handled=true;
        e.Effects=DragDropEffects.None;
        if(dragging || loading || client==null || !e.AllowedEffects.HasFlag(DragDropEffects.Copy)) return;
        try
        {
            if(e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length>0)
            {
                e.Effects=DragDropEffects.Copy;
                Enqueue(new(true,paths,current));
            }
        }
        catch(Exception ex) { Error(Ssh.Explain(ex)); }
    }
    void DownRow(object sender,MouseButtonEventArgs e)
    {
        held=null;start=null;
        if(Row(e.OriginalSource) is not {Item:Entry item} row || e.ClickCount!=1) return;
        start=e.GetPosition(Listing);
        if(row.IsSelected && Keyboard.Modifiers==ModifierKeys.None && Listing.SelectedItems.Count>1)
        { held=item; e.Handled=true; }
    }
    void UpRow(object sender,MouseButtonEventArgs e)
    {
        if(held!=null) Listing.SelectedItem=held;
        held=null;start=null;
    }
    async void MoveRow(object sender,MouseEventArgs e)
    {
        if(!start.HasValue || e.LeftButton!=MouseButtonState.Pressed || client==null || dragging) return;
        var delta=e.GetPosition(Listing)-start.Value;
        if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance) return;
        start=null;held=null;
        var items=Selected();
        if(items.Length==0) return;
        Mouse.Capture(null);
        if(busy!=null) { Error(T("BusyDrag"));return; }
        if(items.Any(x=>!x.Regular)) { Error(T("FilesOnly"));return; }
        dragging=true;
        Begin(T("ToExplorer"));
        try
        {
            var data=new ExplorerDrag(items,client,m=>latest=m,busy!.Token);
            ProgressTitle.Text=T("Place");
            int result=await data.Start();
            if(busy.IsCancellationRequested) throw new OperationCanceledException();
            if(data.Error!=null) throw data.Error;
            if(result<0) throw new IOException(T("DropError"));
            if(result==0) IdleStatus();
            else Complete(T("DropDone"),T("Names"));
        }
        catch(Exception ex) { Failure(ex); }
        finally { dragging=false; Finish(); }
    }

    void Begin(string title)
    {
        busy=new();
        LanguageButton.IsEnabled=false;
        operation=title;
        latest=null;
        timer.Restart();
        ticker.Tick-=ProgressTick;
        ticker.Tick+=ProgressTick;
        ticker.Start();
        Error("");
        Idle.Visibility=Visibility.Collapsed;
        Status.Visibility=Visibility.Visible;
        Bar.Visibility=Visibility.Visible;
        Bar.IsIndeterminate=true;
        ProgressTitle.Text=T("Preparation", title);
        ProgressInfo.Text=ProgressNumbers.Text="";
        Stop.Content=T("Cancel"); Stop.ToolTip=T("CancelAll"); Stop.IsEnabled=true;
    }
    void ProgressTick(object? sender,EventArgs e)
    {
        var m=latest;
        if(m==null || busy==null) return;
        bool scanning=m.Index==0;
        double ratio=m.Total==0 ? 0 : Math.Clamp((double)m.Done/m.Total,0,1);
        Bar.IsIndeterminate=scanning;
        Bar.Value=ratio*100;
        string wait=queue.Count==0 ? "" : T("Queued", queue.Count);
        ProgressTitle.Text=$"{operation}    {m.Name}";
        ProgressNumbers.Text=scanning ? "" : $"{ratio:P0}    ·    {m.Index} / {m.Count}";
        double rate=m.Done / Math.Max(.1,timer.Elapsed.TotalSeconds);
        string eta="";
        if(!scanning && timer.Elapsed.TotalSeconds>2 && rate>0)
        {
            double remaining=Math.Max(0,(m.Total-m.Done)/rate);
            eta=T("Eta", TimeSpan.FromSeconds(Math.Floor(Math.Min(remaining,8640000))).ToString());
        }
        ProgressInfo.Text=(scanning ? T("Checking") : $"{Files.Format(m.Done)} / {Files.Format(m.Total)}     ·     {Files.Format((long)rate)}/s") + eta + wait;
    }
    void Finish()
    {
        ticker.Stop();
        busy?.Dispose();
        busy=null;
        LanguageButton.IsEnabled=true;
        timer.Stop();
        Stop.IsEnabled=true;
        Stop.Content=T("Close"); Stop.ToolTip=null;
    }
    void IdleStatus() { Idle.Visibility=Visibility.Visible; Status.Visibility=Visibility.Collapsed; }
    void Complete(string title,string detail)
    {
        ticker.Stop();
        ProgressTitle.Text=title;
        ProgressNumbers.Text="";
        ProgressInfo.Text=detail;

        Bar.IsIndeterminate=false;
        Bar.Visibility=Visibility.Collapsed;
    }
    void Failure(Exception ex)
    {
        bool cancel=busy?.IsCancellationRequested==true || ex is OperationCanceledException;
        string message=cancel ? T("Retained") : Ssh.Explain(ex);
        if(!cancel) Error(message);
        Complete(cancel ? T("Canceled") : T("Failed"),message);
    }
    void StopTransfers(object sender,RoutedEventArgs e)
    {
        if(busy==null) { IdleStatus();return; }
        queue.Clear();
        busy.Cancel();
        Stop.IsEnabled=false;
        Stop.Content=T("Canceling");
    }
    void RequestStop()
    {
        if(MessageBox.Show(this,T("StopPrompt"),T("InProgress"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            StopTransfers(this,new RoutedEventArgs());
    }
    async void Enqueue(Transfer job)
    {
        if(client==null) return;
        if(dragging || busy?.IsCancellationRequested==true) { Error(T("Wait"));return; }
        queue.Enqueue(job);
        if(busy!=null) return;
        var s=client;
        int completed=0;
        int conflicts=0,skips=0;
        while(queue.TryDequeue(out var next))
        {
            Begin(next.Upload ? T("Upload") : T("Download"));
            var token=busy!.Token;
            try
            {
                var result=await Task.Run(()=>new Copier(s,m=>latest=m,token).Run(next),token);
                completed++;
                conflicts+=result.Renamed;skips+=result.Skipped;
                var summary=T("Done", operation, result.Files, result.Folders);
                if(completed>1) summary=T("Completed", completed);
                if(conflicts>0) summary+=T("Renamed", conflicts);
                if(skips>0) summary+=T("Skipped", skips);
                Complete(summary,result.LastDestination ?? next.Destination);
            }
            catch(Exception ex)
            {
                int remaining=queue.Count;
                queue.Clear();
                Failure(ex);
                if(remaining>0) ProgressInfo.Text+=T("QueueCanceled", remaining);
            }
            finally
            {
                Finish();
                if(next.Upload && next.Destination==current && !loading) Navigate(current);
            }
        }
    }
}
