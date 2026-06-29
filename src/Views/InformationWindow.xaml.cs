using System.Windows;

namespace VRCGroupTools.Views;

public partial class InformationWindow : Window
{
    public InformationWindow()
    {
        InitializeComponent();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
