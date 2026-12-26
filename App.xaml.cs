using Microsoft.UI.Xaml;

namespace ArkAdmin;

public partial class App : Application
{
    private Window? _window;
    public App()
    {
        // A packaged launcher can supply its own package identity. Load this portable app's assets.
        ResourceManagerRequested += (_, e) => e.CustomResourceManager =
            new Microsoft.Windows.ApplicationModel.Resources.ResourceManager(System.IO.Path.Combine(AppContext.BaseDirectory, "resources.pri"));
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }
}
