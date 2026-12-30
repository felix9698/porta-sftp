using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Porta;

[ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellItem
{
    void BindToHandler(IntPtr context, ref Guid handler,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out IDropTarget target);
}
[ComImport,Guid("00000122-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDropTarget
{
    void DragEnter(System.Runtime.InteropServices.ComTypes.IDataObject data,uint key,long pt,ref uint effect);
    void DragOver(uint key,long pt,ref uint effect);
    void DragLeave();
    void Drop(System.Runtime.InteropServices.ComTypes.IDataObject data,uint key,long pt,ref uint effect);
}


class Program
{
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern int SHCreateItemFromParsingName(string path,IntPtr ctx,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out IShellItem item);
    [DllImport("ole32.dll")] static extern int OleInitialize(IntPtr unused);
    static string dir="", password="";
    static int port;
    static string PathFor(string path)=>Path.Combine(dir,path);
    static void Check(bool test,string label)
    {
        if(!test) throw new Exception("FAILED  "+label);
        Console.WriteLine("PASS  "+label);
    }
    static byte[] Hash(string path)
    {
        using var file=File.OpenRead(PathFor(path));
        return SHA256.HashData(file);
    }
    static bool Same(string a,string b)=>Hash(a).SequenceEqual(Hash(b));
    static void Shot(Window window,string name)
    {
        window.UpdateLayout();
        var visual=(FrameworkElement)window.Content;
        var image=new RenderTargetBitmap((int)visual.ActualWidth,(int)visual.ActualHeight,96,96,PixelFormats.Pbgra32);
        image.Render(visual);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream=File.Create(Path.Combine(Directory.GetParent(dir)!.FullName,name+".png"));
        encoder.Save(stream);
    }
    [STAThread]
    static int Main(string[] args)
    {
        Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
        dir=args[0]; port=int.Parse(args[1]);
        password=Environment.GetEnvironmentVariable("PORTA_TEST_PASSWORD")!;
        var app=new App { OpenMainWindow=false };
        app.InitializeComponent();

        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException+=(_,e)=>{Console.WriteLine(e.Exception);e.Handled=true;app.Shutdown(2);};
        app.Dispatcher.InvokeAsync(async ()=>
        {
            try {await Test();app.Shutdown(0);}
            catch(Exception ex){ Console.WriteLine(ex);app.Shutdown(1); }
        });
        return app.Run();
    }

    static void ChooseLanguage(MainWindow window, string code)
    {
        var menu=((Button)window.FindName("LanguageButton")).ContextMenu;
        var choice=menu.Items.OfType<MenuItem>().Single(i=>(string)i.Tag==code);
        choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    static async Task Test()
    {
        var blank=new MainWindow(PathFor("empty.json")){WindowStartupLocation=WindowStartupLocation.Manual,Left=-26000,Top=-26000,ShowInTaskbar=false,ShowActivated=false};
        blank.PreviewTextInput+=(_,e)=>e.Handled=true;
        blank.PreviewKeyDown+=(_,e)=>e.Handled=true;
        blank.Show();
        await Task.Delay(300);
        Check(Locale.Detect(new System.Globalization.CultureInfo("zh-TW"))=="zh-Hant" &&
            Locale.Detect(new System.Globalization.CultureInfo("de-DE"))=="de" &&
            Locale.Detect(new System.Globalization.CultureInfo("pl-PL"))=="en","system language fallback");
        foreach(var code in Locale.Choices.Keys)
        {
            ChooseLanguage(blank,code);
            await Task.Delay(50);
            Check(blank.Title==Locale.T("Title") && ((TextBlock)blank.FindName("ConnectLabel")).Text==Locale.T("Connect")
                 && Settings.Load(PathFor("empty.json")).Language==code,"login language "+code);
            Shot(blank,"login-"+code);
        }
        ChooseLanguage(blank,"system");
        await Task.Delay(80);
        Check(Settings.Load(PathFor("empty.json")).Language==null &&
              Locale.Current.Code==Locale.Detect(System.Globalization.CultureInfo.CurrentUICulture),
              "return to Windows display language");
        ChooseLanguage(blank,"ko");
        await Task.Delay(70);
        Shot(blank,"login");blank.Close();
        Console.WriteLine("Rendered login");
        var p=new Profile("test","테스트 서버","127.0.0.1",port,"tester",null);
        var token=CancellationToken.None;
        string? pin=null;
        try {using var first=await Ssh.Connect(p,password,null,token);}
        catch(KeyCheck ex) when(!ex.Changed) { pin=ex.Fingerprint; }
        Check(pin!=null && pin.StartsWith("SHA256:"),"unknown host prompts");
        bool mismatch=false;
        try { using var wrong=await Ssh.Connect(p,password,"changed",token); }
        catch(KeyCheck ex) {mismatch=ex.Changed;}
        Check(mismatch,"changed host refused");
        bool denied=false;
        try { using var wrong=await Ssh.Connect(p,"test-invalid",pin,token); }
        catch(Renci.SshNet.Common.SshAuthenticationException){denied=true;}
        Check(denied,"bad password rejected");
        using var client=await Ssh.Connect(p,password,pin,token);
        Console.WriteLine("Home = "+client.WorkingDirectory);
        var settings=new Settings {Language="ko"};
        settings.Hosts[p.Key]=pin!;
        settings.Profiles.Add(p.WithPassword(password));
        settings.Save(PathFor("fixture.json"));
        Check(!File.ReadAllText(PathFor("fixture.json")).Contains(password) && Settings.Load(PathFor("fixture.json")).Profiles[0].Password()==password,"DPAPI round trip");
        foreach(string invalid in new[]{"..","C:stream","AUX.txt","bad\\name","bad.","/abs","LPT2","x:y","con .mp4"})
        {
            try { Files.LocalName(invalid);throw new Exception("accepted invalid name "+invalid); }catch(IOException){}
        }
        Console.WriteLine("PASS  path safety");
        Directory.CreateDirectory(PathFor("입력/자료/empty"));
        Directory.CreateDirectory(PathFor("받기"));
        Directory.CreateDirectory(PathFor("shell"));
        File.WriteAllText(PathFor("입력/자료/한국어.txt"),"테스트 \n✨ ABCD");
        File.WriteAllText(PathFor("입력/비어 있음.dat"),"");
        using(var big=File.Create(PathFor("입력/파일 전송.bin")))
        {
            for(int i=0;i<64;i++) big.Write(RandomNumberGenerator.GetBytes(1024*1024));
            big.Write(RandomNumberGenerator.GetBytes(13));
        }
        File.WriteAllText(PathFor("입력/요약.txt"),"Porta test");
        File.WriteAllText(PathFor("server/.hidden"),"secret");
        Meter? last=null;
        var sources=Directory.GetFileSystemEntries(PathFor("입력"));
        var up=new Transfer(true,sources,"/");
        var result=await Task.Run(()=>new Copier(client,m=>last=m,token).Run(up));
        Check(result.Files==4 && result.Folders==2 && last?.Done==last?.Total && last?.Total>12000000,"directory upload + progress");
        var another=await Task.Run(()=>new Copier(client,_=>{},token).Run(new(true,[PathFor("입력/요약.txt")],"/")));
        var cancelSource=new CancellationTokenSource();
        bool aborted=false;
        try
        {
            await Task.Run(()=>new Copier(client,m=>{if(m.Done>0)cancelSource.Cancel();},cancelSource.Token).Run(new(true,[PathFor("입력/파일 전송.bin")],"/")));
        }
        catch(OperationCanceledException){aborted=true;}
        Check(aborted && !Directory.GetFiles(PathFor("server"),"*.part").Any() && !File.Exists(PathFor("server/파일 전송 (1).bin")),"cancel upload and cleanup");
        Check(another.Renamed==1 && File.Exists(PathFor("server/요약 (1).txt")),"remote collision");
        var data=await Files.List(client,"/",token);
        var down=new Transfer(false,data.Select(e=>e.Path).ToArray(),PathFor("받기"));
        var got=await Task.Run(()=>new Copier(client,m=>last=m,token).Run(down));
        Check(Same("입력/파일 전송.bin","받기/파일 전송.bin") && Same("입력/자료/한국어.txt","받기/자료/한국어.txt") && Directory.Exists(PathFor("받기/자료/empty")) && Same("입력/비어 있음.dat","받기/비어 있음.dat"),"64 MiB + Korean + empty file/folder SHA-256");
        using(var stop=new CancellationTokenSource())
        {
            bool stopped=false;
            try {await Task.Run(()=>new Copier(client,m=>{if(m.Done>0)stop.Cancel();},stop.Token).Run(new(false,["/파일 전송.bin"],PathFor("받기"))));}
            catch(OperationCanceledException){stopped=true;}
            Check(stopped && Directory.GetFiles(PathFor("받기"),"*.part").Length==0 && !File.Exists(PathFor("받기/파일 전송 (1).bin")),"cancel and cleanup");
        }
        var duplicate=await Task.Run(()=>new Copier(client,_=>{},token).Run(new(false,["/요약.txt"],PathFor("받기"))));
        Check(duplicate.Renamed==1 && Same("입력/요약.txt","받기/요약 (2).txt"),"local collision");
        var loaded=new MainWindow(PathFor("fixture.json")){WindowStartupLocation=WindowStartupLocation.Manual,Left=-26000,Top=-26000,ShowInTaskbar=false,ShowActivated=false};
        loaded.PreviewTextInput+=(_,e)=>e.Handled=true;
        loaded.PreviewKeyDown+=(_,e)=>e.Handled=true;
        loaded.Show();await Task.Delay(200);
        T Find<T>(string name) where T:FrameworkElement => (T)loaded.FindName(name);
        Find<TextBox>("Host").Text=p.Host;
        Find<TextBox>("Port").Text=port.ToString();
        Find<TextBox>("Account").Text=p.User;
        Find<PasswordBox>("Password").Password=password;
        Find<CheckBox>("Bookmark").IsChecked=true;
        Find<TextBox>("Alias").Text="로컬 테스트";
        await Task.Delay(100);Shot(loaded,"favorite");
        Check(Find<TextBox>("Host").Text=="127.0.0.1" && Find<TextBox>("Port").Text==port.ToString(), "isolated loopback endpoint");
        Find<Button>("Connect").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for(int i=0;i<100 && Find<Grid>("Browser").Visibility!=Visibility.Visible;i++) await Task.Delay(100);
        Check(Find<Grid>("Browser").Visibility==Visibility.Visible,"UI connection "+Find<TextBlock>("LoginError").Text);
        await Task.Delay(200);Shot(loaded,"browser");
        var grid=Find<DataGrid>("Listing");
        Check(grid.Items.Count==data.Count-1,"hidden filter");
        grid.SelectedIndex=0;
        foreach(var code in Locale.Choices.Keys)
        {
            ChooseLanguage(loaded,code);
            await Task.Delay(80);
            Check((string)grid.Columns[0].Header==Locale.T("Name") && grid.SelectedIndex==0
                && grid.Items.Count==data.Count-1 && Find<TextBlock>("StateText").Text==Locale.T("Connected"),"live language "+code);
            Shot(loaded,"files-"+code);
        }
        ChooseLanguage(loaded,"system");
        await Task.Delay(60);
        Check(Settings.Load(PathFor("fixture.json")).Language==null && grid.SelectedIndex==0,
              "follow Windows without losing selection");
        ChooseLanguage(loaded,"ko");
        Find<TextBox>("Filter").Text="요약";
        Check(grid.Items.Count==2,"search");
        Find<TextBox>("Filter").Clear();
        var tree=Find<TreeView>("Folders");
        var top=(TreeViewItem)tree.Items[0];
        ((TreeViewItem)top.Items[0]).IsSelected=true;
        for(int i=0;i<50 && Find<TextBox>("Address").Text!="/자료";i++) await Task.Delay(100);
        Check(Find<TextBox>("Address").Text=="/자료" && grid.Items.Count==2,"folder tree navigation");
        Find<Button>("BackButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for(int i=0;i<50 && Find<TextBox>("Address").Text!="/";i++) await Task.Delay(100);
        Check(Find<TextBox>("Address").Text=="/","back navigation");
        var incoming=new System.Windows.DataObject(DataFormats.FileDrop,new string[]{PathFor("입력/파일 전송.bin")});
        var ctor=typeof(DragEventArgs).GetConstructors(System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).Single();
        var browser=Find<Grid>("Browser");
        var evt=(DragEventArgs)ctor.Invoke([incoming,DragDropKeyStates.LeftMouseButton,DragDropEffects.Copy,browser,new Point(5,5)]);
        evt.RoutedEvent=DragDrop.PreviewDropEvent;
        browser.RaiseEvent(evt);
        Check(evt.Effects==DragDropEffects.Copy,"WPF Explorer inbound FileDrop");
        await Task.Delay(220);
        Shot(loaded,"progress");
        for(int i=0;i<200 && !Find<TextBlock>("ProgressTitle").Text.Contains("완료");i++) await Task.Delay(100);
        Check(Same("입력/파일 전송.bin","server/파일 전송 (1).bin"),"WPF upload SHA-256");
        loaded.Close();

        var selected=data.Where(e=>e.Name is "파일 전송.bin" or "요약.txt" or "비어 있음.dat").ToArray();
        var drag=new ExplorerDrag(selected,client,m=>last=m,token);
        var iid=typeof(IShellItem).GUID;
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(PathFor("shell"),IntPtr.Zero,ref iid,out var folder));
        Guid handler=new("3981E225-F559-11D3-8E3A-00C04F6837D5"), drop=typeof(IDropTarget).GUID;
        folder.BindToHandler(IntPtr.Zero,ref handler,ref drop,out var target);
        uint effect=1;
        target.DragEnter(drag,9,0,ref effect);
        Console.WriteLine("Shell DragEnter "+effect);
        effect=1;
        target.Drop(drag,8,0,ref effect);
        drag.InOperation(out bool active);
        Console.WriteLine("Shell Drop "+effect+" async="+active);
        if(active) await drag.Finished.Task.WaitAsync(TimeSpan.FromSeconds(35));
        else drag.EndOperation(0,IntPtr.Zero,effect);
        if(drag.Error!=null) throw drag.Error;
        Check(selected.All(e=>Same("입력/"+e.Name,"shell/"+e.Name)),"Windows Shell IDropTarget multi-file stream SHA-256");
        Console.WriteLine("ALL TESTS PASSED");
    }
}
