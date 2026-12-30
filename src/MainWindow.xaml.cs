using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Renci.SshNet;

namespace Porta;

public partial class MainWindow : Window
{
    Settings settings;
    readonly string settingsFile;
    readonly bool writable = true;
    Profile? editing, connected;
    bool applying;
    CancellationTokenSource? connecting;
    CancellationTokenSource lifetime = new();
    SftpClient? client;
    string current = "/", home = "/";
    bool loading;

    List<Entry> entries = [];
    readonly Stack<string> history = new();

    public MainWindow() : this(Settings.Location) { }
    public MainWindow(string file)
    {
        settingsFile = file;
        InitializeComponent();
        Width = Math.Min(Width,SystemParameters.WorkArea.Width);
        Height = Math.Min(Height,SystemParameters.WorkArea.Height);
        try { settings = Settings.Load(file); }
        catch
        {
            settings = new();
            writable = false;
            LoginMessage(T("BadSettings") + file);
            Connect.IsEnabled=false;
        }
        SetLanguage(settings.Language,false);
        ShowFavorites();
        Loaded += (_,_) => { if (ShowActivated && IsActive) Host.Focus(); };
    }

    void Minimize(object sender, RoutedEventArgs e) => WindowState=WindowState.Minimized;
    void Maximize(object sender, RoutedEventArgs e) => WindowState=WindowState==WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void ChangeState(object? sender,EventArgs e)
    {
        if (Frame==null) return;
        bool full=WindowState==WindowState.Maximized;
        Frame.Margin=new Thickness(full ? 8 : 0);
        MaxButton.Content=full ? "\uE923" : "\uE922";
    }
    void ExitApp(object sender,RoutedEventArgs e) => Close();
    void ClosingWindow(object? sender,CancelEventArgs e)
    {
        if (busy != null) { e.Cancel=true; RequestStop(); return; }
        connecting?.Cancel();
        lifetime.Cancel();

        client?.Dispose();
        Password.Clear();
    }
    void Notices(object sender,RoutedEventArgs e)
    {
        using var reader=new StreamReader(typeof(App).Assembly.GetManifestResourceStream("Porta.Notices")!);
        using var license=new StreamReader(typeof(App).Assembly.GetManifestResourceStream("Porta.License")!);
        var text=new TextBox { Text=license.ReadToEnd()+"\n\n"+reader.ReadToEnd(), IsReadOnly=true, FontFamily=new FontFamily("Consolas"), FontSize=12, TextWrapping=TextWrapping.Wrap, VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Style=null, Padding=new Thickness(18) };
        new Window { Owner=this, WindowStartupLocation=WindowStartupLocation.CenterOwner, Title=T("NoticeTitle"), Width=720,Height=Math.Min(580,SystemParameters.WorkArea.Height),Content=text }.ShowDialog();
    }
    void Help(object sender,RoutedEventArgs e) => MessageBox.Show(this,
        T("HelpLogin") +
        T("HelpTrust") +
        T("HelpDrag") +
        T("HelpNames") +
        T("HelpKeys"),
        T("HelpTitle"),MessageBoxButton.OK,MessageBoxImage.Information);
    void ShowFavorites()
    {
        Favorites.ItemsSource=settings.Profiles.ToArray();
        SavedCount.Text=settings.Profiles.Count.ToString();
        EmptyFavorites.Visibility=settings.Profiles.Count==0 ? Visibility.Visible : Visibility.Collapsed;
    }
    void Save(Action<Settings> change)
    {
        if(!writable) return;
        try
        {
            using var mutex=new Mutex(false,@"Local\Porta-Sftp-Settings-1");
            try { if(!mutex.WaitOne(TimeSpan.FromSeconds(3))) throw new IOException(T("Saving")); }
            catch(AbandonedMutexException) { }
            try
            {
                var next=Settings.Load(settingsFile);
                change(next);
                next.Save(settingsFile);
                settings=next;
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch(Exception ex) { MessageBox.Show(this,T("SaveError")+ex.Message, "Porta"); }
        ShowFavorites();
    }
    void LoginMessage(string message)
    {
        LoginError.Text=message;
        LoginError.Visibility=message=="" ? Visibility.Collapsed : Visibility.Visible;
    }
    void Error(string message)
    {
        AlertText.Text=message;
        Alert.Visibility=message=="" ? Visibility.Collapsed : Visibility.Visible;
    }
    void Dismiss(object sender,RoutedEventArgs e) => Error("");
    void Fresh(object sender,RoutedEventArgs e) => Fill(null);
    void Fill(Profile? p)
    {
        if (!writable) return;
        applying=true;
        LoginMessage("");
        editing=p;
        Heading.Text=p == null ? T("New") : T("Saved");
        Remove.Visibility=p==null ? Visibility.Collapsed : Visibility.Visible;
        Host.Text=p?.Host ?? "";
        Port.Text=(p?.Port ?? 22).ToString();
        Account.Text=p?.User ?? "";
        Alias.Text=p?.Title ?? "";
        Bookmark.IsChecked=p!=null;
        Bookmark.IsEnabled=p==null;
        Password.Clear();
        try { if(p?.Secret!=null) Password.Password=p.Password(); }
        catch { LoginMessage(T("NoSecret")); }
        Remember.IsChecked=Password.Password.Length>0;
        applying=false;
        if (p==null) Host.Focus(); else Password.Focus();
    }
    void EndpointChanged(object sender,TextChangedEventArgs e)
    {
        if (!applying && editing?.Secret!=null && Password!=null)
        {
            Password.Clear();
            Remember.IsChecked=false;
        }
    }
    void BookmarkChanged(object sender,RoutedEventArgs e)
    {
        if (Remember==null) return;
        Remember.IsEnabled=Bookmark.IsChecked==true;
        if (!Remember.IsEnabled) Remember.IsChecked=false;
        AliasSection.Visibility=Remember.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
    }
    void Pick(object sender,RoutedEventArgs e) => Fill((Profile)((Button)sender).DataContext);
    void Quick(object sender,RoutedEventArgs e)
    {
        Pick(sender,e);
        if (Password.Password.Length>0) ConnectClick(sender,e);
    }
    void Reveal(object sender,MouseButtonEventArgs e) { Revealed.Text=Password.Password; PeekText.Visibility=Visibility.Visible; }
    void Conceal(object sender,MouseEventArgs e) { Revealed.Text=""; PeekText.Visibility=Visibility.Collapsed; }
    void DeleteFavorite(object sender,RoutedEventArgs e)
    {
        if(editing==null || MessageBox.Show(this,T("ConfirmRemove", editing.Title),T("Remove"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        Save(data=>data.Profiles.RemoveAll(item=>item.Id==editing.Id));
        Fill(null);
    }

    Window Dialog(string title, FrameworkElement body, string action,Func<bool> accept)
    {
        var panel=new StackPanel { Margin=new Thickness(24) };
        var dialog=new Window { Title=title,Content=panel,Owner=this,ShowInTaskbar=false,Width=480,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=FontFamily,FontSize=14,Foreground=Foreground };
        var buttons=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,22,0,0) };
        var ok=new Button { Content=action, IsDefault=true, Style=(Style)FindResource("Primary"), Margin=new Thickness(8,0,0,0),MinWidth=85 };
        ok.Click+=(_,_)=>{ if(accept()) dialog.DialogResult=true; };
        buttons.Children.Add(new Button{ Content=T("Close"), IsCancel=true, MinWidth=75 });
        buttons.Children.Add(ok);
        panel.Children.Add(body);
        panel.Children.Add(buttons);
        return dialog;
    }
    void KnownHosts(object sender,RoutedEventArgs e)
    {
        if(settings.Hosts.Count==0) { MessageBox.Show(this,T("NoKeys"),T("Keys"));return; }
        var panel=new StackPanel();
        panel.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Text=T("KeyWarning"),Margin=new Thickness(0,0,0,16)});
        var list=new ListBox { ItemsSource=settings.Hosts.Keys.Order().ToArray(),Height=145,SelectedIndex=0 };
        var detail=new TextBlock{ TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,15,0,0),FontFamily=new FontFamily("Consolas"),FontSize=13 };
        void Display() => detail.Text=settings.Hosts[(string)list.SelectedItem];
        list.SelectionChanged+=(_,_)=>Display();
        Display();
        panel.Children.Add(list);panel.Children.Add(detail);
        Dialog(T("Keys"),panel,T("RemoveKey"),()=>
        {
            var key=(string)list.SelectedItem;
            if(MessageBox.Show(this,T("ConfirmKey", key),T("DeleteKey"),MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return false;
            Save(data=>data.Hosts.Remove(key)); return true;
        }).ShowDialog();
    }
    async void ConnectClick(object sender,RoutedEventArgs e)
    {
        if(connecting!=null) { connecting.Cancel();return; }
        if(client!=null || !writable) return;
        LoginMessage("");
        string host=Host.Text.Trim(),user=Account.Text.Trim(),password=Password.Password;
        if(host.StartsWith('[') && host.EndsWith(']')) host=host[1..^1];
        if(host.Length==0 || host.Any(char.IsWhiteSpace) || host.IndexOfAny(['/', '\\', '@'])>=0 ||
           (host.Contains(':') && !System.Net.IPAddress.TryParse(host,out _)))
        { LoginMessage(T("InvalidHost"));Host.Focus();return; }
        if(!int.TryParse(Port.Text,out int port) || port is <1 or >65535) { LoginMessage(T("InvalidPort"));Port.Focus();return; }
        if(user=="" || password=="") { LoginMessage(T("MissingLogin"));if(user=="") Account.Focus();else Password.Focus();return; }
        var p=new Profile(editing?.Id ?? Guid.NewGuid().ToString("N"),Alias.Text.Trim()=="" || Bookmark.IsChecked!=true ? host : Alias.Text.Trim(),host,port,user,null);
        Form.IsEnabled=SavedPane.IsEnabled=Remove.IsEnabled=LanguageButton.IsEnabled=false;
        ConnectLabel.Text=T("Connecting");
        connecting=new();
        var token=connecting.Token;
        SftpClient? fresh=null;
        try
        {
            settings=Settings.Load(settingsFile);
            string? pin=settings.Hosts.GetValueOrDefault(p.Key);
            try { fresh=await Task.Run(()=>Ssh.Connect(p,password,pin,token),token); }
            catch(KeyCheck k)
            {
                token.ThrowIfCancellationRequested();
                if (k.Changed)
                {
                    LoginMessage(k.Message+"\n"+T("KeyChanged", k.Fingerprint));
                    return;
                }
                if(MessageBox.Show(this,T("Trust", p.Key, k.Algorithm, k.Fingerprint),T("NewHost"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                pin=k.Fingerprint;
                fresh=await Task.Run(()=>Ssh.Connect(p,password,pin,token),token);
            }
            var start=fresh.WorkingDirectory;
            var list=await Task.Run(()=>Files.List(fresh,start,token),token);
            token.ThrowIfCancellationRequested();
            if(Bookmark.IsChecked==true && Remember.IsChecked==true) p=p.WithPassword(password);
            Save(data=>
            {
                if(data.Hosts.TryGetValue(p.Key,out var known) && known!=pin)
                    throw new IOException(T("KeyConflict"));
                data.Hosts[p.Key]=pin!;
                if(Bookmark.IsChecked==true)
                {
                    data.Profiles.RemoveAll(item=>item.Id==p.Id);
                    data.Profiles.Insert(0,p);
                }
            });
            connected=p;
            client=fresh;fresh=null;
            StateText.Text=T("Connected");
            StateText.Foreground=new SolidColorBrush(Color.FromRgb(20,129,104));
            StateDot.Fill=new SolidColorBrush(Color.FromRgb(22,184,137));
            client.ErrorOccurred+=(source,args)=>Dispatcher.InvokeAsync(()=>
            {
                if(client==null || !ReferenceEquals(client,source) || lifetime.IsCancellationRequested) return;
                StateText.Text=T("ConnectionError");
                StateDot.Fill=StateText.Foreground=Brushes.IndianRed;
                Error(Ssh.Explain(args.Exception));
            });
            Password.Clear();
            Login.Visibility=Visibility.Collapsed;
            Browser.Visibility=Visibility.Visible;
            ServerTitle.Text=p.Title;
            ServerAddress.Text=p.Endpoint;
            ServerAddress.ToolTip=p.Endpoint;
            home=start;
            HiddenFiles.IsChecked=false;
            Filter.Clear();
            history.Clear();
            BeginTree();
            Display(start,list);
            Listing.Focus();
        }
        catch(Exception ex) { LoginMessage(Ssh.Explain(ex)); }
        finally
        {
            fresh?.Dispose();
            connecting.Dispose();connecting=null;
            Form.IsEnabled=SavedPane.IsEnabled=Remove.IsEnabled=LanguageButton.IsEnabled=true;
            ConnectLabel.Text=T("Connect");
        }
    }
    void Disconnect(object sender,RoutedEventArgs e)
    {
        if(busy!=null) { RequestStop();return; }

        lifetime.Cancel();
        lifetime=new();
        var previous=client;
        client=null;loading=false;
        _=Task.Run(()=>previous?.Dispose());
        Browser.Visibility=Visibility.Collapsed;
        Login.Visibility=Visibility.Visible;
        Listing.ItemsSource=null;
        Folders.Items.Clear();
        entries.Clear();
        Error(""); IdleStatus();
        var profile=settings.Profiles.FirstOrDefault(p=>p.Id==connected?.Id);
        connected=null;
        Fill(profile);
    }

    void Shortcuts(object sender,KeyEventArgs e)
    {
        if (e.Key==Key.F1) { Help(this,e);e.Handled=true;return; }
        if (client==null) return;
        if(e.Key==Key.F5) Refresh(this,e);
        else if(e.Key==Key.L && Keyboard.Modifiers==ModifierKeys.Control) { Address.Focus();Address.SelectAll(); }
        else if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control) { Filter.Focus();Filter.SelectAll(); }
        else if(e.SystemKey==Key.Left && Keyboard.Modifiers==ModifierKeys.Alt) Back(this,e);
        else if(e.Key==Key.Back && Listing.IsKeyboardFocusWithin) Up(this,e);
        else if(e.Key==Key.Enter && Listing.IsKeyboardFocusWithin) OpenSelected(this,e);
        else if(e.Key==Key.Escape && Filter.IsKeyboardFocusWithin) { Filter.Clear();Listing.Focus(); }
        else return;
        e.Handled=true;
    }
}
