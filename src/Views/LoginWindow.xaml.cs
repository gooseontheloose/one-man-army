using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Navigation;
using Microsoft.Extensions.DependencyInjection;
using VRCGroupTools.Services;
using VRCGroupTools.ViewModels;

namespace VRCGroupTools.Views;

public partial class LoginWindow : Window
{
    private readonly LoginViewModel _viewModel;

    public LoginWindow()
    {
        InitializeComponent();
        _viewModel = App.Services.GetRequiredService<LoginViewModel>();
        DataContext = _viewModel;
        // LoginViewModel is a DI singleton; avoid duplicate handlers if login is shown again.
        _viewModel.LoginSuccessful -= OnLoginSuccessful;
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _viewModel.LoginSuccessful += OnLoginSuccessful;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;

        // Trigger auto-login when window loads
        Loaded += async (s, e) =>
        {
            await _viewModel.LoadSavedAccountsAsync();
            await _viewModel.TryAutoLoginAsync();
            // Keep PasswordBox in sync (e.g. add-account flow clears the VM password)
            PasswordBox.Password = _viewModel.Password ?? "";
        };
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // When toggling password visibility, sync the password to PasswordBox
        if (e.PropertyName == nameof(LoginViewModel.ShowPassword))
        {
            if (!_viewModel.ShowPassword && !string.IsNullOrEmpty(_viewModel.Password))
            {
                // Switching to hidden mode - update PasswordBox
                PasswordBox.Password = _viewModel.Password;
            }
        }
    }

    private void OnLoginSuccessful()
    {
        LoggingService.Info("LOGIN-WIN", "Login successful — opening main window");
        try
        {
            var mainWindow = new MainWindow();
            mainWindow.Show();
            _viewModel.LoginSuccessful -= OnLoginSuccessful;
            Close();
        }
        catch (Exception ex)
        {
            LoggingService.Error("LOGIN-WIN", ex, "Failed to open MainWindow after login");
            MessageBox.Show($"Error opening main window: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1)
        {
            DragMove();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Application.Current.Shutdown();
    }

    private void PasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm)
        {
            vm.Password = PasswordBox.Password;
        }
    }

    private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }
}
