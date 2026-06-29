# VRC Inviter - Recent Changes

## Feature: 18+ Verified Users JSON Export
- **ExportService**: Implemented `IExportService` utilizing `SemaphoreSlim` to thread-safely append verified users to `%LocalAppData%\VRCGroupTools\18plus_verified_export.json`.
- **Pre-Queue Hook**: Integrated automatic JSON array export immediately post-API age verification and pre-queue.
- **Cross-Module Support**: The export triggers conditionally (when `Only18Plus` is enabled) across:
  - VRCX Dumper (Supports multi-threaded Burst-Mode operations)
  - Game Log Scanner
  - Instance Inviter (Friends & Instance Users)
  - Invite From File (Opt-in via UI Checkbox)
- **Format Consistency**: Extracted JSON matches the deserialization schema of `InviteFromFileViewModel` to support direct shareability and zero-configuration imports.

## General & UI Improvements
- **VRCX Dumper**: Added `ClearDumpedUsersCommand` and UI button to delete the persistent `vrcx_dump.csv` cache.
- **Account Switcher**: Fixed an issue where the `AccountsPopupBox` automatically closed when toggling the account pause state by setting `StaysOpen="True"` and manually updating the `IsPopupOpen` binding during account switch/add actions.
- **State Management**: Fixed a bug where returning from `LoginWindow` failed to update `MainViewModel` properties (`WelcomeMessage`, `UserProfilePicUrl`) because the singleton isn't reconstructed. Added property updates to `MainViewModel.Initialize()`.

## Cleanup & Refactoring
- **Build Configuration**: Enabled `PublishSingleFile` deployment to compile the application into a single standalone `.exe`.
- Removed unused `SettingsService`, `UpdateService`, `SecurityMonitorService`, and `DiscordWebhookService` (completely removing the old Discord Rich Presence).
- Cleaned up dependency injection across all ViewModels.
- `App.xaml.cs`: Disabled update check, removed console allocation, hardcoded Dark theme.
- Migrated `ManagedGroups` and selected `GroupId` persistence to `CacheService`.
- Added verbose HTTP 429 response body and header logging to group invite endpoints.

## Invite From File
- **Persistent Cache**: Loaded user lists are now saved locally and persist across application restarts.
- **Auto-Cleanup**: Processed and queued users are automatically purged from the local cache.
- **Clear Cache UI**: Added "Clear Local Copy" button to manually wipe the cached list.
- **Fast-Pass Check**: Users are now verified against local data (in-queue, attempted, in-group) before triggering API calls for 18+ validation.

## Age Verification Failure Logging
- **18+ Failure Blacklist**: Users failing the 18+ check (when `Only18Plus` is active) are appended to the group's "Attempted Invites" database to prevent redundant API queries in the future.
- Implemented across:
  - Invite From File
  - VRCX Dumper (Standard & Burst-Mode)
  - Game Log Scanner
  - Instance Inviter (Friends & Instance Users lists)

## API & Telemetry
- **API Status Indicator**: Added real-time VRChat API status (from `status.vrchat.com`) to the bottom-left UI. Auto-refreshes every 30s.
- **Rate Limit Logging**: HTTP 429 (Rate Limit) errors are now explicitly written to the local log files via `LoggingService`.
