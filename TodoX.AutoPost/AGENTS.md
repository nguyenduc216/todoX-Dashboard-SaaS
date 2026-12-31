# todoX AutoPost (TodoX.AutoPost)

Windows app (WinForms, .NET 10, `todox-autopost.exe`): videos in local folders + an Excel list → scheduled posts on
Facebook fanpages, with the product link as the first comment. Shopee and personal Facebook profiles are reminders only:
the app prepares the post and the user presses post.

- `TodoX.AutoPost.Core` (net10.0, no UI): Excel, file matching, planning, queue, Facebook posting. Tests run on any OS.
- `TodoX.AutoPost`: the window. `TodoX.AutoPost.Tests`: tests.

## Rules

- **Never post twice.** `queue.json` is saved before each step. No answer from Facebook = `NeedsCheck`: the app may ask
  Facebook for the status, but only the user can post it again. Comment retries never touch the post.
- **Shared with ReupVideo by linked files** (`Theme`, `ScrollHost`, `FacebookClient`, `TokenKeeper`, `AppSettings`,
  `SecretProtector`, ...): a change there changes both apps, so run both test projects.
- **The mapping file decides**: one row = one post (video, text, hashtags, page, time, link to comment). A row without page
  or time is an error unless the user turns on the defaults (`UseDefaults`).
- `SetupCheck` is the one place that says what is missing before posts go out (settings page and row check use it).
  Posts made by a Facebook app in Development mode are only visible to that app's own users.
- Tokens are DPAPI-encrypted, sent only to facebook.com, never in URLs or logs.
- Commenting needs `pages_manage_engagement`, which ReupVideo tokens may lack.
- Facebook has no API for personal profiles. Shopee Video's API needs an approved "Shopee Video Management" app and
  has no comment call known to us; products are attached to the video. Do not automate their websites or apps.
- Data: `%LOCALAPPDATA%\TodoX\AutoPost` (override: `TODOX_AUTOPOST_HOME`). No license.
- Self-update is ReupVideo's `AppUpdater` with its own channel (`autopost`); it never installs while a post is being sent.
  Release: `tools/autopost/Build-AutoPostRelease.ps1`.
- The guide (`Guide/*.html`, embedded, opened from the app; the landing publish copies it to todox.vn/autopost/, so deploy landing too) quotes button names and has screenshots with sample data:
  update it when a screen, a column or a Facebook step changes.

## Build / test

```
dotnet test TodoX.AutoPost.Tests
dotnet publish TodoX.AutoPost -c Release   # single self-contained exe, also builds on Linux
```
