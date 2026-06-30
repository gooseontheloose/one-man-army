using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace VRCGroupTools.ViewModels;

public partial class InviterHubViewModel : ObservableObject
{
    [ObservableProperty]
    private string _selectedMode = "VrcxDumper";

    [ObservableProperty]
    private VrcxDumperViewModel? _vrcxDumperVM;

    [ObservableProperty]
    private InviteFromFileViewModel? _inviteFromFileVM;

    [ObservableProperty]
    private InviteConsoleViewModel? _inviteConsoleVM;

    [ObservableProperty]
    private ListCombinerViewModel? _listCombinerVM;

    [ObservableProperty]
    private AccountAssignmentViewModel? _accountAssignmentVM;

    public InviterHubViewModel(
        VrcxDumperViewModel vrcxDumperVM,
        InviteFromFileViewModel inviteFromFileVM,
        InviteConsoleViewModel inviteConsoleVM,
        ListCombinerViewModel listCombinerVM,
        AccountAssignmentViewModel accountAssignmentVM)
    {
        VrcxDumperVM = vrcxDumperVM;
        InviteFromFileVM = inviteFromFileVM;
        InviteConsoleVM = inviteConsoleVM;
        ListCombinerVM = listCombinerVM;
        AccountAssignmentVM = accountAssignmentVM;
    }

    [RelayCommand]
    private void SelectMode(string mode) => SelectedMode = mode;
}
