# Contributing to HourDeck

Thank you for your interest in **HourDeck** (created by **Kuvers**).

## Scope & Licensing Note
HourDeck is published as a source-available proprietary project (`All Rights Reserved` — see [LICENSE](LICENSE)). Before submitting a Pull Request, please note that any accepted contributions become part of the HourDeck codebase maintained by Kuvers under the project's license terms.

## How You Can Help
- **Bug Reports:** Open an issue with your Windows version, reproduction steps, and redacted excerpts from `%AppData%\HourDeck\error.log` (never paste tokens, passwords, or SteamIDs).
- **Translations:** Help refine any of the 8 built-in languages in `HourDeck.Core/Infrastructure/Lang.cs`.
- **Focused Fixes:** Small, well-tested bug fixes that preserve HourDeck's minimalist design and zero-bloat philosophy.

## Pull Request Checklist
1. Keep changes minimal, clean, and consistent with existing formatting.
2. Run `dotnet test HourDeck.Tests/HourDeck.Tests.csproj -c Release` on Windows and ensure all tests pass.
3. Verify `Lang.cs` keys across all 8 languages if UI text changed.
4. Do not add telemetry, external update servers, or unrelated features.
