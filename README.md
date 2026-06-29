# one-man-army

A Windows desktop tool for automating VRChat group management across multiple accounts. Built with WPF on .NET 8.

![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4) ![Windows](https://img.shields.io/badge/Platform-Windows-0078D6) ![License](https://img.shields.io/badge/License-MIT-green)

---

## Features

### Account Management
- Add and manage multiple VRChat accounts
- Session caching with automatic restoration
- 2FA support (TOTP and email)

### Group Invite Queue
- Queue-based invite system with configurable rate limiting
- 39-second inter-batch delay to avoid VRChat rate limits
- Per-account token bucket to spread requests across accounts
- Skip logic for users already in the group (checked against local cache)
- Pause/resume and cancellation support
- Invite from a file (one user ID or display name per line)
- Invite console with live status output

### Inviter Hub
- Central control panel for all invite operations
- Invite session tracking per group across all accounts

### Friend Spam
- Bulk friend request sending across managed accounts
- Rate-limited with jitter (10-15s between requests)

### Group Joiner
- Join target groups using multiple managed accounts
- Useful for populating group member counts

### Multi Accept
- Bulk accept pending group join requests

### List Combiner
- Merge multiple user ID/display name lists
- Deduplicate and export combined output

### VRCX Dumper
- Import user data from VRCX database exports

### Avatar Sync
- Sync avatar data across managed accounts

### Report Hub
- Submit VRChat reports from managed accounts

### Group Info
- View group details, member counts, and already-invited tracking

### Group Join Requests
- Review and accept/reject incoming join requests
- Auto-accept mode

---

## System Requirements

- Windows 10 or 11 (64-bit)
- .NET 8 Desktop Runtime (or use the self-contained build)
- VRChat account(s)

---

## Building from Source

**Prerequisites:** .NET 8 SDK, Windows 10/11

```cmd
git clone https://github.com/gooseontheloose/one-man-army.git
cd one-man-army
build.bat
```

Or manually:

```cmd
cd src
dotnet restore
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o bin/Publish
```

Output: `src/bin/Publish/VRCGroupTools.exe`

**Installer (optional):** Install [Inno Setup](https://jrsoftware.org/isinfo.php), then compile `installer/setup.iss`.

---

## Data Storage

All data is stored locally in `%LocalAppData%\VRCGroupTools\`:

- `vrcgrouptools.db` — SQLite database (sessions, invite attempts, group member cache, app settings)
- `Logs/` — application logs

No data is sent to third parties. Credentials go directly to VRChat's API.

---

## Disclaimer

Not affiliated with or endorsed by VRChat Inc. Use in accordance with VRChat's Terms of Service.

---

## License

MIT — see [LICENSE](LICENSE) for details.
