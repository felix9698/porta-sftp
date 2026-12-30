using System.Windows;
namespace Porta;
public partial class App : Application
{
    public bool OpenMainWindow { get; init; } = true;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (OpenMainWindow) new MainWindow().Show();
    }
}
