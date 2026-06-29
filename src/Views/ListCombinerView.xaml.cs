using Microsoft.Extensions.DependencyInjection;
using System.Windows.Controls;
using VRCGroupTools.ViewModels;

namespace VRCGroupTools.Views;

public partial class ListCombinerView : UserControl
{
    public ListCombinerView()
    {
        InitializeComponent();
        DataContext = App.Services.GetRequiredService<ListCombinerViewModel>();
    }
}
