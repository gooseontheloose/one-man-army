using Microsoft.Extensions.DependencyInjection;
using System.Windows.Controls;
using VRCGroupTools.ViewModels;

namespace VRCGroupTools.Views;

public partial class InviteConsoleView : UserControl
{
    public InviteConsoleView()
    {
        InitializeComponent();
        DataContext = App.Services.GetRequiredService<InviteConsoleViewModel>();
    }
}
