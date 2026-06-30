using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VRCGroupTools.Models;
using VRCGroupTools.Services;

namespace VRCGroupTools.ViewModels;

public class AccountAssignmentItem : ObservableObject
{
    public SavedVrChatAccount Account { get; }

    private bool _isAssigned;
    public bool IsAssigned
    {
        get => _isAssigned;
        set => SetProperty(ref _isAssigned, value);
    }

    public AccountAssignmentItem(SavedVrChatAccount account, bool isAssigned)
    {
        Account = account;
        _isAssigned = isAssigned;
    }
}

public partial class AccountAssignmentViewModel : ObservableObject
{
    private readonly LoginViewModel _loginVM;
    private readonly MainViewModel _mainVM;
    private readonly ICacheService _cacheService;

    [ObservableProperty]
    private GroupConfiguration? _selectedGroup;

    [ObservableProperty]
    private ObservableCollection<AccountAssignmentItem> _assignmentItems = [];

    [ObservableProperty]
    private string _statusMessage = "Select a group to manage account assignments";

    public ObservableCollection<GroupConfiguration> ManagedGroups => _mainVM.ManagedGroups;

    private bool _suppressSave;

    public AccountAssignmentViewModel(LoginViewModel loginVM, MainViewModel mainVM, ICacheService cacheService)
    {
        _loginVM = loginVM;
        _mainVM = mainVM;
        _cacheService = cacheService;

        _loginVM.SavedAccounts.CollectionChanged += (_, _) => LoadAssignmentItems();
        _mainVM.ManagedGroups.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ManagedGroups));
    }

    partial void OnSelectedGroupChanged(GroupConfiguration? value)
    {
        LoadAssignmentItems();
        if (value != null)
        {
            var count = value.AssignedAccountIds.Count;
            StatusMessage = count == 0
                ? $"{value.GroupName} — using all accounts"
                : $"{value.GroupName} — {count} account(s) assigned";
        }
        else
        {
            StatusMessage = "Select a group to manage account assignments";
        }
    }

    public void LoadAssignmentItems()
    {
        foreach (var old in AssignmentItems)
            old.PropertyChanged -= OnItemPropertyChanged;

        AssignmentItems.Clear();

        if (SelectedGroup == null) return;

        var assignedIds = SelectedGroup.AssignedAccountIds;
        var useAll = assignedIds.Count == 0;

        foreach (var account in _loginVM.SavedAccounts)
        {
            var isAssigned = useAll || assignedIds.Contains(account.UserId, StringComparer.OrdinalIgnoreCase);
            var item = new AccountAssignmentItem(account, isAssigned);
            item.PropertyChanged += OnItemPropertyChanged;
            AssignmentItems.Add(item);
        }
    }

    private void OnItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AccountAssignmentItem.IsAssigned) && !_suppressSave)
            _ = SaveAssignmentsAsync();
    }

    [RelayCommand]
    private void SelectGroup(GroupConfiguration? group)
    {
        SelectedGroup = group;
    }

    [RelayCommand]
    private async Task AssignAllAsync()
    {
        if (SelectedGroup == null) return;
        _suppressSave = true;
        foreach (var item in AssignmentItems) item.IsAssigned = true;
        _suppressSave = false;
        await SaveAssignmentsAsync();
        StatusMessage = $"All {AssignmentItems.Count} accounts assigned to {SelectedGroup.GroupName}";
    }

    [RelayCommand]
    private async Task ClearAllAsync()
    {
        if (SelectedGroup == null) return;
        _suppressSave = true;
        foreach (var item in AssignmentItems) item.IsAssigned = false;
        _suppressSave = false;
        await SaveAssignmentsAsync();
        StatusMessage = $"All accounts unassigned from {SelectedGroup.GroupName} — inviting paused for this group";
    }

    [RelayCommand]
    private void Refresh()
    {
        LoadAssignmentItems();
    }

    private async Task SaveAssignmentsAsync()
    {
        if (SelectedGroup == null) return;

        var allSelected = AssignmentItems.All(i => i.IsAssigned);
        if (allSelected)
        {
            SelectedGroup.AssignedAccountIds = [];
            StatusMessage = $"{SelectedGroup.GroupName} — using all accounts";
        }
        else
        {
            SelectedGroup.AssignedAccountIds = AssignmentItems
                .Where(i => i.IsAssigned)
                .Select(i => i.Account.UserId)
                .ToList();

            var count = SelectedGroup.AssignedAccountIds.Count;
            StatusMessage = count == 0
                ? $"{SelectedGroup.GroupName} — no accounts assigned (inviting paused)"
                : $"{SelectedGroup.GroupName} — {count} account(s) assigned";
        }

        try
        {
            await _cacheService.SaveAsync("MainVM_ManagedGroups", _mainVM.ManagedGroups.ToList());
        }
        catch (Exception ex)
        {
            LoggingService.Warn("ACCOUNT-ASSIGN", $"Failed to save assignment: {ex.Message}");
        }
    }
}
