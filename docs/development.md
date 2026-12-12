# HourDeck Development Guide

## Prerequisites
- Windows 10 or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

## Restore, Build & Test
Run from the repository root:

```powershell
dotnet restore HourDeck.sln
dotnet build HourDeck.sln -c Release --no-restore
dotnet test HourDeck.Tests\HourDeck.Tests.csproj -c Release --no-build
```

## Publish Release Build
To publish a Release build that preserves LGPL-2.1 relinking compatibility with `SteamKit2` (keeping `SteamKit2.dll` replaceable alongside `HourDeck.exe`):

```powershell
dotnet publish HourDeck\HourDeck.csproj -c Release -r win-x64 --self-contained false -o ./publish
```

If you publish a self-contained single-file binary, ensure compliance with `SteamKit2` LGPL-2.1 terms (see `THIRD-PARTY-NOTICES.md`).

## Localization Guidelines
- All UI strings live in `HourDeck.Core/Infrastructure/Lang.cs` across 8 languages (`en`, `ru`, `zh`, `es`, `pt`, `de`, `tr`, `pl`).
- Whenever adding a new key, add translations for all 8 languages and add the key to `ValidationAndPolicyTests.Lang_SupportsAllEightLanguagesWithoutMissingKeys`.

## Coding Conventions
- Keep UI minimal and consistent with `MatteButton`, `SubtlePillButton`, and `AccentButton` in `HourDeck/App.xaml`.
- Guard background callbacks and async fetches with generation counters (`Interlocked` / `Volatile.Read`) so stale operations never overwrite active state.
- Never commit `config.json`, `*.log`, `*.dmp`, `bin/`, or `obj/`.
