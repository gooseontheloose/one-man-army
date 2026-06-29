using System.IO;
using System.Text.Json;

namespace VRCGroupTools.Services;

public interface IExportService
{
    Task AppendVerifiedUsersAsync(IEnumerable<(string UserId, string DisplayName)> users);
}

public class ExportService : IExportService
{
    private readonly string _exportFilePath;
    private readonly SemaphoreSlim _fileLock = new(1, 1);

    public ExportService()
    {
        var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appFolder = Path.Combine(appDataPath, "VRCGroupTools");
        Directory.CreateDirectory(appFolder);
        _exportFilePath = Path.Combine(appFolder, "18plus_verified_export.json");
    }

    public async Task AppendVerifiedUsersAsync(IEnumerable<(string UserId, string DisplayName)> users)
    {
        var userList = users.ToList();
        if (userList.Count == 0) return;

        await _fileLock.WaitAsync();
        try
        {
            var existingUsers = new List<ExportedUser>();

            if (File.Exists(_exportFilePath))
            {
                try
                {
                    var content = await File.ReadAllTextAsync(_exportFilePath);
                    if (!string.IsNullOrWhiteSpace(content))
                    {
                        var parsed = JsonSerializer.Deserialize<List<ExportedUser>>(content);
                        if (parsed != null)
                        {
                            existingUsers = parsed;
                        }
                    }
                }
                catch (Exception ex)
                {
                    LoggingService.Warn("EXPORT", $"Could not read existing export file — will start fresh. Reason: {ex.Message}");
                }
            }

            var existingIds = new HashSet<string>(existingUsers.Select(u => u.UserId), StringComparer.OrdinalIgnoreCase);
            bool addedAny = false;

            foreach (var user in userList)
            {
                if (!existingIds.Contains(user.UserId))
                {
                    existingUsers.Add(new ExportedUser
                    {
                        UserId = user.UserId,
                        DisplayName = user.DisplayName
                    });
                    existingIds.Add(user.UserId);
                    addedAny = true;
                }
            }

            if (addedAny)
            {
                var options = new JsonSerializerOptions { WriteIndented = true };
                var json = JsonSerializer.Serialize(existingUsers, options);
                await File.WriteAllTextAsync(_exportFilePath, json);
                LoggingService.Success("EXPORT", $"Appended {userList.Count} age-verified users to export file — total on disk: {existingUsers.Count}");
            }
        }
        catch (Exception ex)
        {
            LoggingService.Error("EXPORT", ex, "Failed to write to export file — users may not have been saved");
        }
        finally
        {
            _fileLock.Release();
        }
    }

    private class ExportedUser
    {
        public string UserId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
    }
}
