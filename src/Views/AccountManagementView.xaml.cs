using Microsoft.Extensions.DependencyInjection;
using System.Windows.Controls;
using VRCGroupTools.ViewModels;

namespace VRCGroupTools.Views;

public partial class AccountManagementView : UserControl
{
    public AccountManagementView()
    {
        InitializeComponent();
        DataContext = App.Services.GetRequiredService<AccountManagementViewModel>();
    }
}
