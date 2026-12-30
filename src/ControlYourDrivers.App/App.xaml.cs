using ControlYourDrivers.App.Services;
using Microsoft.UI.Xaml;

namespace ControlYourDrivers.App;

public partial class App : Application
{
    public static AppStateService State { get; } = new();
    public static Window? MainWindowInstance { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindowInstance = new MainWindow();
        MainWindowInstance.Activate();
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        State.Logger.Error("App", $"Excepción no controlada: {e.Message}", e.Exception);
    }
}
