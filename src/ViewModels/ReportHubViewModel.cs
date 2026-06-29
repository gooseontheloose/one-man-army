using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VRCGroupTools.Services;

namespace VRCGroupTools.ViewModels;

public class ReportOption
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
}

public class ReportCategory
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public List<ReportOption> Reasons { get; set; } = [];
}

/// <summary>
/// Submits a moderation report from every saved account simultaneously.
/// Report type/category/reason values mirror those used by the VRChat client
/// (sourced from GET /config reportOptions — hardcoded here for offline use).
/// </summary>
public partial class ReportHubViewModel : ObservableObject
{
    private readonly IVRChatApiService _apiService;
    private readonly ICacheService _cacheService;

    // ── Static report option trees ───────────────────────────────────────────

    public static readonly List<ReportOption> ContentTypes =
    [
        new() { Key = "user",   Label = "👤 User"   },
        new() { Key = "avatar", Label = "🎭 Avatar" },
        new() { Key = "world",  Label = "🌍 World"  },
        new() { Key = "group",  Label = "👥 Group"  },
    ];

    public static readonly Dictionary<string, List<ReportCategory>> CategoriesByType = new()
    {
        ["user"] =
        [
            new()
            {
                Key = "behavior", Label = "Behavior / Conduct",
                Reasons =
                [
                    new() { Key = "harassing",  Label = "Harassment"          },
                    new() { Key = "hateful",    Label = "Hate Speech"         },
                    new() { Key = "threatening",Label = "Threats"             },
                    new() { Key = "hacking",    Label = "Hacking / Exploits"  },
                    new() { Key = "sexual",     Label = "Sexual Content"      },
                    new() { Key = "gore",       Label = "Gore / Violence"     },
                    new() { Key = "integrity",  Label = "Platform Integrity"  },
                    new() { Key = "child",      Label = "Child Safety"        },
                    new() { Key = "other",      Label = "Other"               },
                ]
            },
            new()
            {
                Key = "chat", Label = "Text / Chat Messages",
                Reasons =
                [
                    new() { Key = "harassing",  Label = "Harassment"          },
                    new() { Key = "hateful",    Label = "Hate Speech"         },
                    new() { Key = "threatening",Label = "Threats"             },
                    new() { Key = "sexual",     Label = "Sexual Content"      },
                    new() { Key = "gore",       Label = "Gore / Violence"     },
                    new() { Key = "integrity",  Label = "Platform Integrity"  },
                    new() { Key = "child",      Label = "Child Safety"        },
                    new() { Key = "other",      Label = "Other"               },
                ]
            },
            new()
            {
                Key = "image", Label = "Profile Image",
                Reasons =
                [
                    new() { Key = "sexual",     Label = "Sexual Content"      },
                    new() { Key = "harassing",  Label = "Harassment"          },
                    new() { Key = "hateful",    Label = "Hate Speech"         },
                    new() { Key = "gore",       Label = "Gore / Violence"     },
                    new() { Key = "threatening",Label = "Threats"             },
                    new() { Key = "integrity",  Label = "Platform Integrity"  },
                    new() { Key = "child",      Label = "Child Safety"        },
                    new() { Key = "copyright",  Label = "Copyright"           },
                    new() { Key = "other",      Label = "Other"               },
                ]
            },
            new()
            {
                Key = "profile", Label = "User Profile",
                Reasons =
                [
                    new() { Key = "sexual",     Label = "Sexual Content"      },
                    new() { Key = "harassing",  Label = "Harassment"          },
                    new() { Key = "hateful",    Label = "Hate Speech"         },
                    new() { Key = "gore",       Label = "Gore / Violence"     },
                    new() { Key = "threatening",Label = "Threats"             },
                    new() { Key = "integrity",  Label = "Platform Integrity"  },
                    new() { Key = "child",      Label = "Child Safety"        },
                    new() { Key = "other",      Label = "Other"               },
                ]
            },
        ],
        ["avatar"] =
        [
            new()
            {
                Key = "avatar", Label = "Avatar (In-Game)",
                Reasons =
                [
                    new() { Key = "sexual",     Label = "Sexual Content"      },
                    new() { Key = "harassing",  Label = "Harassment"          },
                    new() { Key = "hateful",    Label = "Hate Speech"         },
                    new() { Key = "gore",       Label = "Gore / Violence"     },
                    new() { Key = "threatening",Label = "Threats"             },
                    new() { Key = "integrity",  Label = "Platform Integrity"  },
                    new() { Key = "child",      Label = "Child Safety"        },
                    new() { Key = "copyright",  Label = "Copyright"           },
                    new() { Key = "other",      Label = "Other"               },
                ]
            },
            new()
            {
                Key = "avatarpage", Label = "Avatar Page / Listing",
                Reasons =
                [
                    new() { Key = "sexual",     Label = "Sexual Content"          },
                    new() { Key = "harassing",  Label = "Harassment"              },
                    new() { Key = "hateful",    Label = "Hate Speech"             },
                    new() { Key = "gore",       Label = "Gore / Violence"         },
                    new() { Key = "threatening",Label = "Threats"                 },
                    new() { Key = "integrity",  Label = "Platform Integrity"      },
                    new() { Key = "child",      Label = "Child Safety"            },
                    new() { Key = "copyright",  Label = "Copyright"               },
                    new() { Key = "warnings",   Label = "Missing Content Warnings"},
                    new() { Key = "other",      Label = "Other"                   },
                ]
            },
        ],
        ["world"] =
        [
            new()
            {
                Key = "worldui", Label = "World (In-Game Content)",
                Reasons =
                [
                    new() { Key = "sexual",     Label = "Sexual Content"      },
                    new() { Key = "harassing",  Label = "Harassment"          },
                    new() { Key = "hateful",    Label = "Hate Speech"         },
                    new() { Key = "gore",       Label = "Gore / Violence"     },
                    new() { Key = "threatening",Label = "Threats"             },
                    new() { Key = "integrity",  Label = "Platform Integrity"  },
                    new() { Key = "child",      Label = "Child Safety"        },
                    new() { Key = "copyright",  Label = "Copyright"           },
                    new() { Key = "other",      Label = "Other"               },
                ]
            },
            new()
            {
                Key = "worldpage", Label = "World Page / Listing",
                Reasons =
                [
                    new() { Key = "sexual",     Label = "Sexual Content"          },
                    new() { Key = "harassing",  Label = "Harassment"              },
                    new() { Key = "hateful",    Label = "Hate Speech"             },
                    new() { Key = "gore",       Label = "Gore / Violence"         },
                    new() { Key = "threatening",Label = "Threats"                 },
                    new() { Key = "integrity",  Label = "Platform Integrity"      },
                    new() { Key = "child",      Label = "Child Safety"            },
                    new() { Key = "copyright",  Label = "Copyright"               },
                    new() { Key = "warnings",   Label = "Missing Content Warnings"},
                    new() { Key = "other",      Label = "Other"                   },
                ]
            },
            new()
            {
                Key = "worldimage", Label = "World Image / Thumbnail",
                Reasons =
                [
                    new() { Key = "sexual",     Label = "Sexual Content"      },
                    new() { Key = "harassing",  Label = "Harassment"          },
                    new() { Key = "hateful",    Label = "Hate Speech"         },
                    new() { Key = "gore",       Label = "Gore / Violence"     },
                    new() { Key = "threatening",Label = "Threats"             },
                    new() { Key = "integrity",  Label = "Platform Integrity"  },
                    new() { Key = "child",      Label = "Child Safety"        },
                    new() { Key = "copyright",  Label = "Copyright"           },
                    new() { Key = "other",      Label = "Other"               },
                ]
            },
            new()
            {
                Key = "worldaudio", Label = "World Audio",
                Reasons =
                [
                    new() { Key = "sexual",     Label = "Sexual Content"      },
                    new() { Key = "harassing",  Label = "Harassment"          },
                    new() { Key = "hateful",    Label = "Hate Speech"         },
                    new() { Key = "gore",       Label = "Gore / Violence"     },
                    new() { Key = "threatening",Label = "Threats"             },
                    new() { Key = "integrity",  Label = "Platform Integrity"  },
                    new() { Key = "child",      Label = "Child Safety"        },
                    new() { Key = "copyright",  Label = "Copyright"           },
                    new() { Key = "other",      Label = "Other"               },
                ]
            },
            new()
            {
                Key = "worldobject", Label = "World Object",
                Reasons =
                [
                    new() { Key = "sexual",     Label = "Sexual Content"      },
                    new() { Key = "harassing",  Label = "Harassment"          },
                    new() { Key = "hateful",    Label = "Hate Speech"         },
                    new() { Key = "gore",       Label = "Gore / Violence"     },
                    new() { Key = "threatening",Label = "Threats"             },
                    new() { Key = "integrity",  Label = "Platform Integrity"  },
                    new() { Key = "child",      Label = "Child Safety"        },
                    new() { Key = "copyright",  Label = "Copyright"           },
                    new() { Key = "other",      Label = "Other"               },
                ]
            },
        ],
        ["group"] =
        [
            new()
            {
                Key = "group", Label = "Group",
                Reasons =
                [
                    new() { Key = "sexual",     Label = "Sexual Content"      },
                    new() { Key = "harassing",  Label = "Harassment"          },
                    new() { Key = "hateful",    Label = "Hate Speech"         },
                    new() { Key = "gore",       Label = "Gore / Violence"     },
                    new() { Key = "threatening",Label = "Threats"             },
                    new() { Key = "integrity",  Label = "Platform Integrity"  },
                    new() { Key = "child",      Label = "Child Safety"        },
                    new() { Key = "copyright",  Label = "Copyright"           },
                    new() { Key = "other",      Label = "Other"               },
                ]
            },
        ],
    };

    // ── Observable state ─────────────────────────────────────────────────────

    [ObservableProperty] private string _targetId = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _statusMessage = "Enter a target ID and choose report options";
    [ObservableProperty] private int _totalReported;
    [ObservableProperty] private int _accountCount = 1;

    [ObservableProperty] private ReportOption? _selectedContentType;
    [ObservableProperty] private ReportCategory? _selectedCategory;
    [ObservableProperty] private ReportOption? _selectedReason;

    public ObservableCollection<ReportCategory> AvailableCategories { get; } = [];
    public ObservableCollection<ReportOption>   AvailableReasons    { get; } = [];
    public ObservableCollection<AccountResultItem> Results           { get; } = [];

    public ReportHubViewModel(IVRChatApiService apiService, ICacheService cacheService)
    {
        _apiService = apiService;
        _cacheService = cacheService;
        _ = LoadAccountCountAsync();
        SelectedContentType = ContentTypes[0]; // default "user"
    }

    private async Task LoadAccountCountAsync()
    {
        try
        {
            var registry = await _cacheService.LoadAsync<VrChatAccountRegistry>(VrChatAccountRegistry.CacheKey);
            AccountCount = (registry?.Accounts?.Count ?? 0) + 1;
        }
        catch { AccountCount = 1; }
    }

    partial void OnSelectedContentTypeChanged(ReportOption? value)
    {
        AvailableCategories.Clear();
        AvailableReasons.Clear();
        SelectedCategory = null;
        SelectedReason = null;

        if (value?.Key != null && CategoriesByType.TryGetValue(value.Key, out var cats))
            foreach (var cat in cats)
                AvailableCategories.Add(cat);

        SubmitAllCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedCategoryChanged(ReportCategory? value)
    {
        AvailableReasons.Clear();
        SelectedReason = null;

        if (value?.Reasons != null)
        {
            foreach (var r in value.Reasons)
                AvailableReasons.Add(r);
            if (value.Reasons.Count > 0)
                SelectedReason = value.Reasons[0];
        }
        SubmitAllCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedReasonChanged(ReportOption? value) => SubmitAllCommand.NotifyCanExecuteChanged();
    partial void OnTargetIdChanged(string value) => SubmitAllCommand.NotifyCanExecuteChanged();
    partial void OnIsRunningChanged(bool value) => SubmitAllCommand.NotifyCanExecuteChanged();

    private bool CanSubmit() =>
        !IsRunning
        && !string.IsNullOrWhiteSpace(TargetId)
        && SelectedContentType != null
        && SelectedCategory != null
        && SelectedReason != null;

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task SubmitAllAsync()
    {
        IsRunning = true;
        Results.Clear();
        TotalReported = 0;
        StatusMessage = "Building account pool…";

        try
        {
            var auth = _apiService.GetAuthCookie();
            if (string.IsNullOrEmpty(auth))
            {
                StatusMessage = "Not logged in — cannot build account pool";
                return;
            }

            var twoFa = _apiService.GetTwoFactorCookie();
            var name  = _apiService.CurrentUserDisplayName ?? "primary";

            var request = new ModerationReportRequest
            {
                ContentId   = TargetId.Trim(),
                Type        = SelectedContentType!.Key,
                Category    = SelectedCategory!.Key,
                Reason      = SelectedReason!.Key,
                Description = Description.Trim()
            };

            using var svc = await MultiAccountActionService.CreateAsync(_cacheService, auth, twoFa, name);
            AccountCount = svc.SlotCount;
            StatusMessage = $"Submitting reports from {svc.SlotCount} account(s)…";

            var progress = new Progress<string>(msg => StatusMessage = msg);
            var results  = await svc.SubmitReportAllAsync(request, progress);

            foreach (var r in results)
                Results.Add(new AccountResultItem { AccountName = r.AccountName, Success = r.Success, StatusMessage = r.StatusMessage });

            TotalReported = results.Count(r => r.Success);
            int skipped = results.Count(r => r.StatusMessage.StartsWith("Skipped"));
            StatusMessage = skipped > 0
                ? $"Done — {TotalReported}/{results.Count} submitted, {skipped} skipped (Visitor rank)"
                : $"Done — {TotalReported}/{results.Count} reports submitted";
            LoggingService.Info("ReportHub", $"Report '{TargetId}' ({SelectedContentType!.Key}/{SelectedCategory!.Key}/{SelectedReason!.Key}): {TotalReported}/{results.Count} succeeded, {skipped} skipped (Visitor)");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
            LoggingService.Error("ReportHub", ex, "SubmitAll failed");
        }
        finally
        {
            IsRunning = false;
        }
    }
}
