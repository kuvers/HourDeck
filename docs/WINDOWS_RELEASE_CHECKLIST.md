# HourDeck — Windows 11 Release Checklist

Created by **Kuvers**.  
Run all steps from the extracted project root on **Windows 11 (x64)** with [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [Inno Setup 6](https://jrsoftware.org/isinfo.php) installed.

## 1. Restore, Build, Test & Publish (PowerShell)

```powershell
# 1. Restore dependencies
dotnet restore HourDeck.sln

# 2. Run all xUnit tests in Release
dotnet test HourDeck.Tests\HourDeck.Tests.csproj -c Release

# 3. Clean publish directories
if (Test-Path .\publish-portable) { Remove-Item -Recurse -Force .\publish-portable }
if (Test-Path .\release-pkg) { Remove-Item -Recurse -Force .\release-pkg }
New-Item -ItemType Directory -Force -Path .\publish-portable\HourDeck | Out-Null
New-Item -ItemType Directory -Force -Path .\release-pkg | Out-Null

# 4. Publish self-contained multi-file payload (keeps SteamKit2.dll replaceable per LGPL-2.1, no PublishSingleFile)
dotnet publish HourDeck\HourDeck.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=none -p:DebugSymbols=false -o .\publish-portable\HourDeck

# 5. Copy license & LGPL-2.1 notices into publish folder
Invoke-WebRequest -Uri "https://www.gnu.org/licenses/old-licenses/lgpl-2.1.txt" -OutFile .\LGPL-2.1.txt -UseBasicParsing
Copy-Item LICENSE, NOTICE.md, THIRD-PARTY-NOTICES.md, .\LGPL-2.1.txt .\publish-portable\HourDeck\ -Force

# 6. Verify required binaries & notices exist
Get-ChildItem .\publish-portable\HourDeck\HourDeck.exe, .\publish-portable\HourDeck\HourDeck.dll, .\publish-portable\HourDeck\SteamKit2.dll, .\publish-portable\HourDeck\QRCoder.dll, .\publish-portable\HourDeck\coreclr.dll, .\publish-portable\HourDeck\LGPL-2.1.txt

# 7. Create Portable ZIP with single root folder HourDeck/
Compress-Archive -Path .\publish-portable\HourDeck -DestinationPath .\release-pkg\HourDeck-win-x64.zip -Force

# 8. Build HourDeck-Setup.exe with Inno Setup 6
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" "/DMyAppVersion=1.0.0" "/DPublishDir=..\publish-portable\HourDeck" ".\installer\HourDeck.iss"

# 9. Generate SHA-256 checksums for both artifacts
foreach ($file in @("HourDeck-Setup.exe", "HourDeck-win-x64.zip")) {
    $hash = (Get-FileHash ".\release-pkg\$file" -Algorithm SHA256).Hash.ToLower()
    "$hash  $file" | Out-File -FilePath ".\release-pkg\$file.sha256" -Encoding ascii
}

# 10. Inspect Portable ZIP structure & outputs
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::OpenRead((Resolve-Path .\release-pkg\HourDeck-win-x64.zip)).Entries | Select-Object -First 20 FullName, Length
Get-ChildItem .\release-pkg
```

## 2. Clean Windows 11 Installer & Portable Verification

1. **Fresh Install (Non-Admin):** Run `HourDeck-Setup.exe` under a standard Windows 11 user account; verify no UAC admin prompt appears and default path is `%LocalAppData%\Programs\HourDeck`. Also test installing to a path containing spaces and Cyrillic characters (e.g. `C:\Тест Игры\HourDeck`).
2. **Portable ZIP Check:** Extract `HourDeck-win-x64.zip`, confirm a single `HourDeck/` folder is created, open it, and launch `HourDeck.exe` without installing `.NET 10 Desktop Runtime`.
3. **Shortcuts:** Verify Start Menu shortcut (`HourDeck`) and optional Desktop shortcut work.
4. **Steam Auth & Idling:** Add an account (QR or Steam Guard), start/pause idling, and verify `SteamKit2.dll` and `Local Steam` work normally.
5. **PC Reboot:** Reboot Windows 11 (and optionally test *Launch with Windows* + *Resume idling on startup*).
6. **Upgrade Over Existing Version:** Run a newer `HourDeck-Setup.exe` while HourDeck is running (confirm prompt to close running instance) and verify:
   - `%AppData%\HourDeck\config.json` and DPAPI tokens remain intact (accounts and game lists preserved without re-login).
   - No stale DLL conflicts remain in the install folder.
7. **Uninstall:** Uninstall via Windows *Installed Apps* or Start Menu; verify program files, shortcuts, and `HKCU\...\Run\HourDeck` are removed, while `%AppData%\HourDeck` is preserved unless explicitly confirmed in the prompt.
8. **Reinstall After Uninstall:** Run `HourDeck-Setup.exe` again and confirm clean installation and config restoration.
