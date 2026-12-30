using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Porta;
public partial class MainWindow
{
    bool syncing;
    readonly HashSet<TreeViewItem> fetching = [];
    TreeViewItem? root;
    TreeViewItem Node(string path)
    {
        var label=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(4,6,6,6)};
        label.Children.Add(new Image { Source=(ImageSource)FindResource("FolderIcon"),Width=17,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0) });
        label.Children.Add(new TextBlock{Text=path=="/" ? T("Root") : path.Split('/').Last()});
        var node=new TreeViewItem{Header=label,Tag=path,ToolTip=path};
        node.Items.Add(T("Loading"));
        node.Expanded+=Expand;
        return node;
    }
    void BeginTree()
    {
        Folders.Items.Clear();
        root=Node("/");
        Folders.Items.Add(root);
    }
    async void Expand(object sender,RoutedEventArgs e)
    {
        var node=(TreeViewItem)sender;
        if(e.OriginalSource!=node || client==null || !fetching.Add(node)) return;
        var s=client;
        string path=(string)node.Tag;
        var token=lifetime.Token;
        try
        {
            var data=await Task.Run(()=>Files.List(s,path,token),token);
            if(!token.IsCancellationRequested) SetChildren(node,data);
        }
        catch(Exception ex)
        {
            if(!token.IsCancellationRequested && !node.Items.OfType<TreeViewItem>().Any())
            { node.Items.Clear();node.Items.Add(T("Unreadable")); node.ToolTip=Ssh.Explain(ex); }
        }
        finally { fetching.Remove(node); }
    }
    void SetChildren(TreeViewItem node,List<Entry> list)
    {
        bool before=syncing;
        syncing=true;
        var existing=node.Items.OfType<TreeViewItem>().ToDictionary(x=>(string)x.Tag);
        if(node.Items.Count!=0 && node.Items[0] is string) node.Items.Clear();
        int index=0;
        foreach(var entry in list.Where(x=>x.Folder && (!x.Name.StartsWith('.') || HiddenFiles.IsChecked==true || current==x.Path || current.StartsWith(x.Path+"/",StringComparison.Ordinal))))
        {
            var child=existing.GetValueOrDefault(entry.Path) ?? Node(entry.Path);
            if(index>=node.Items.Count || node.Items[index]!=child)
            {
                node.Items.Remove(child);
                node.Items.Insert(index,child);
            }
            index++;
        }
        while(node.Items.Count>index) node.Items.RemoveAt(index);
        syncing=before;
    }
    void MatchTree()
    {
        if(root==null || client==null) return;
        syncing=true;
        var node=root;
        foreach(string part in current.Split('/',StringSplitOptions.RemoveEmptyEntries))
        {
            var path=Files.Child((string)node.Tag,part);
            var next=node.Items.OfType<TreeViewItem>().FirstOrDefault(x=>(string)x.Tag==path);
            if(next==null)
            {
                if (node.Items.Count!=0 && node.Items[0] is string) node.Items.Clear();
                next=Node(path);node.Items.Add(next);
            }
            node.IsExpanded=true;
            node=next;
        }
        SetChildren(node,entries);
        node.IsSelected=true;
        node.Expanded-=Expand;
        node.IsExpanded=true;
        node.Expanded+=Expand;
        node.BringIntoView();
        syncing=false;
    }
    void FolderChosen(object sender,RoutedPropertyChangedEventArgs<object> e)
    {
        if (!syncing && !loading && e.NewValue is TreeViewItem item && (string)item.Tag!=current) Navigate((string)item.Tag);
    }
    void Display(string path, List<Entry> data)
    {
        Listing.IsEnabled=Folders.IsEnabled=true;
        LanguageButton.IsEnabled=busy==null;
        if (current!=path) Filter.Clear();
        current=Address.Text=path;
        entries=data;
        BackButton.IsEnabled=history.Count!=0;
        Search(this,new RoutedEventArgs());
        MatchTree();
        if(Listing.Items.Count>0) Listing.ScrollIntoView(Listing.Items[0]);
    }
    void Search(object sender,RoutedEventArgs e)
    {
        if(Listing==null || HiddenFiles==null) return;
        string query=Filter.Text.Trim();
        var shown=entries.Where(x=>(HiddenFiles.IsChecked==true || !x.Name.StartsWith('.')) && x.Name.Contains(query,StringComparison.CurrentCultureIgnoreCase)).ToList();
        Listing.ItemsSource=shown;
        EmptyText.Text=shown.Count>0 ? "" : query!="" ? T("NoMatch") : T("EmptyHint");
        Selection(null,null);
        if(sender==HiddenFiles) { BeginTree();MatchTree(); }
    }
    Entry[] Selected() => Listing.SelectedItems.Cast<Entry>().ToArray();
    void Selection(object? sender,SelectionChangedEventArgs? e)
    {
        if (CountLabel==null) return;
        var selected=Selected();
        CountLabel.Text=T("Count", Listing.Items.Count);
        GetButton.IsEnabled=selected.Any(x=>x.Regular || x.Folder);
        if(selected.Length!=0) CountLabel.Text+=T("Selected", selected.Length, Files.Format(selected.Where(x=>x.Regular).Sum(x=>(long?)x.Size) ?? 0));
    }
    async void Navigate(string path,bool back=false)
    {
        var s=client;
        if(loading || s==null) return;
        var token=lifetime.Token;
        var original=current;
        loading=true;
        Error("");
        Listing.IsEnabled=Folders.IsEnabled=false;
        LanguageButton.IsEnabled=false;
        EmptyText.Text=T("Loading");
        try
        {
            if (path=="~") path=home;
            if (path.StartsWith("~/")) path=home.TrimEnd('/')+path[1..];
            if(!path.StartsWith('/')) path=current.TrimEnd('/')+"/"+path;
            var parts=new List<string>();
            foreach(var part in path.Split('/',StringSplitOptions.RemoveEmptyEntries))
            {
                if(part==".") continue;
                if(part=="..") { if(parts.Count>0) parts.RemoveAt(parts.Count-1); }
                else parts.Add(part);
            }
            var next="/"+string.Join('/',parts);
            var list=await Task.Run(()=>Files.List(s,next,token),token);
            if(token.IsCancellationRequested) return;
            if(back && history.Count>0) history.Pop();
            else if(next!=original) history.Push(original);
            Display(next,list);
        }
        catch(Exception ex)
        {
            if(!token.IsCancellationRequested)
            {
                Error(Ssh.Explain(ex));Address.Text=current;
                EmptyText.Text=Listing.Items.Count==0 ? T("Empty") : "";
                MatchTree();
            }
        }
        finally
        {
            if(!token.IsCancellationRequested) { loading=false; Listing.IsEnabled=Folders.IsEnabled=true;
        LanguageButton.IsEnabled=busy==null; }
        }
    }
    void Up(object sender,RoutedEventArgs e) => Navigate(Files.Up(current));
    void Home(object sender,RoutedEventArgs e) => Navigate(home);
    void Back(object sender,RoutedEventArgs e) { if(history.TryPeek(out var path)) Navigate(path,true); }
    void Refresh(object sender,RoutedEventArgs e) => Navigate(current);
    void Go(object sender,RoutedEventArgs e) => Navigate(Address.Text);
    void PathEnter(object sender,KeyEventArgs e) { if(e.Key==Key.Return) { Go(sender,e);e.Handled=true; } }
    static DataGridRow? Row(object? obj)
    {
        for(var child=obj as DependencyObject;child is Visual; child=VisualTreeHelper.GetParent(child))
            if(child is DataGridRow row) return row;
        return null;
    }
    void OpenRow(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton==MouseButton.Left && Row(e.OriginalSource)!=null) OpenSelected(sender,e);
    }
    void OpenSelected(object sender,RoutedEventArgs e)
    {
        var items=Selected();
        if(items.Length==1 && items[0].Folder) Navigate(items[0].Path);
        else if(items.Any(x=>!x.Folder && !x.Regular)) Error(T("Special"));
        else if(items.Length!=0) Download(sender,e);
    }
    void RightRow(object sender,MouseButtonEventArgs e)
    {
        if(Row(e.OriginalSource) is {IsSelected:false} row) Listing.SelectedItem=row.Item;
    }
    void CopyPath(object sender,RoutedEventArgs e)
    {
        try { Clipboard.SetText(Selected().Length==0 ? current : string.Join(Environment.NewLine,Selected().Select(x=>x.Path))); }
        catch(Exception ex) { Error(Ssh.Explain(ex)); }
    }
    async void NewFolder(object sender,RoutedEventArgs e)
    {
        if(client==null || loading) return;
        var text=new TextBox{Text=T("NewFolder"),MaxLength=255};
        text.Loaded+=(_,_)=>{ text.Focus();text.SelectAll(); };
        var dlg=Dialog(T("NewFolder"),text,T("Create"),()=>
        {
            if(text.Text.Trim() is not ("" or "." or "..") && text.Text.IndexOfAny(['/','\\','\0'])<0) return true;
            MessageBox.Show(this,T("FolderName"));return false;
        });
        if(dlg.ShowDialog()!=true) return;
        string path=current;
        var token=lifetime.Token;
        try
        {
            await client.CreateDirectoryAsync(Files.Child(path,text.Text.Trim()),token);
            if(!token.IsCancellationRequested && current==path) Navigate(path);
        }
        catch(Exception ex) { if(!token.IsCancellationRequested) Error(Ssh.Explain(ex)); }
    }
}
