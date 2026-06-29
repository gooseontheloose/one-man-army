using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Navigation;
using Microsoft.Extensions.DependencyInjection;
using VRCGroupTools.Services;
using VRCGroupTools.ViewModels;

namespace VRCGroupTools.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        LoggingService.Debug("MAIN-WIN", "Main window loading...");

        _viewModel = App.Services.GetRequiredService<MainViewModel>();
        _viewModel.Initialize();
        DataContext = _viewModel;
        InitializeComponent();

        _viewModel.LogoutRequested += OnLogoutRequested;
        Loaded += MainWindow_Loaded;

        LoggingService.Debug("MAIN-WIN", "Main window ready");
    }

    private void OnLogoutRequested()
    {
        var loginWindow = new LoginWindow();
        loginWindow.Show();
        _viewModel.LogoutRequested -= OnLogoutRequested;
        Close();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // Defer the modal dialog until after the Loaded event (and the full window-open/login
        // transition) finishes pumping. Calling ShowDialog() synchronously inside Loaded while
        // we are still inside the async LoginSuccessful→Show() call chain causes the dispatcher
        // to enter a nested pump that blocks the UI thread (visible as a hard freeze after 2FA).
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
            new Action(ShowInformationWindow));
    }

    private void InfoButton_Click(object sender, RoutedEventArgs e)
    {
        ShowInformationWindow();
    }

    private void ShowInformationWindow()
    {
        var infoWindow = new InformationWindow { Owner = this };
        infoWindow.ShowDialog();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            MaximizeButton_Click(sender, e);
        }
        else
        {
            DragMove();
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Application.Current.Shutdown();
    }

    private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }

    private void Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Close dialog when clicking the overlay background
        if (e.Source == sender)
        {
            _viewModel.CancelAddGroupCommand.Execute(null);
        }
    }
}
