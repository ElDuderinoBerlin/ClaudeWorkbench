# Claude Workbench for Visual Studio

[![Visual Studio Marketplace](https://img.shields.io/badge/Visual_Studio_Marketplace-Install-5C2D91)](https://marketplace.visualstudio.com/items?itemName=MartinMartinsson.ClaudeWorkbench)
[![GitHub release](https://img.shields.io/github/v/release/ElDuderinoBerlin/ClaudeWorkbench)](https://github.com/ElDuderinoBerlin/ClaudeWorkbench/releases)
[![GitHub stars](https://img.shields.io/github/stars/ElDuderinoBerlin/ClaudeWorkbench?style=social)](https://github.com/ElDuderinoBerlin/ClaudeWorkbench/stargazers)

![Claude Workbench](ClaudeVsix/Resources/MarketplaceIcon.png)

Claude Workbench is a standalone extension for Visual Studio 2022 and 2026 on Windows x64. It pairs the [Codex Workbench](https://github.com/ElDuderinoBerlin/CodexWorkbench) chat interface with your local Claude Code CLI. Each extension has its own VSIX and package IDs.

## Screenshots

| Chat with file attachments | General settings |
| --- | --- |
| <img src="marketplace/screenshots/claude.chat.png" width="440" alt="A Claude Workbench draft with five attached source files"> | <img src="marketplace/screenshots/claude.settings.png" width="440" alt="Language, change review, follow-up, and keyboard settings"> |

## Installation

1. [Install Claude Code](https://code.claude.com/docs/en/setup) and sign in with `claude auth login`. The integration was tested with Claude Code 2.1.357.
2. Install Claude Workbench from the [Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=MartinMartinsson.ClaudeWorkbench) or download the VSIX from [GitHub Releases](https://github.com/ElDuderinoBerlin/ClaudeWorkbench/releases). Start Visual Studio.
3. Open a solution. Claude Workbench opens automatically by default. You can also open it at any time from **View → Claude Workbench**.
4. Click the gear icon and go to **General** to choose the interface language, how to send messages, and where to review changes. The **Claude Code** section contains the model and CLI settings.

Claude Workbench checks your sign-in status with `claude auth status --json`. If you are signed out or your session has expired, select **Sign in** to start the CLI sign-in flow. Select **Check** to refresh the status. The usage panel shows the plan reported by Claude Code.

## Resume a chat

Claude Workbench restores the last chat for the current solution or folder. When you switch solutions, the chat follows the new workspace. If its last chat is missing, the extension opens the most recent chat in that workspace. If the workspace has no history, it starts a new chat. Older chats are matched by working directory. Restoring a chat sends no request to Claude. Your next message uses the session's working directory and resumes the Claude Code session if a session ID is available.

While Claude works, the chat shows the latest message and an animated ring around the stop icon. The ring stays still if you prefer reduced motion. Expand the work section to review earlier progress updates. The chat history keeps the full final answer.

To stop the window from opening automatically when you load a solution, turn off **General → Claude Code → Open Claude Workbench on startup**. Opening the window manually still restores your last chat.

## Chat commands

In **Settings → General → Editor → Enter key**, choose **Send** (default) or **New line**. **Ctrl+Enter** sends in either mode and **Shift+Enter** inserts a line break. The previous multiline setting maps to **New line** to avoid accidental sends.

Type one command in the chat input and send it with the arrow button or your configured shortcut. Keep the command on one line. For example, type `/clear` on its own to start a fresh chat, even if a file is attached.

| Command | What it does |
| --- | --- |
| `/help` | Show the command list. |
| `/clear`, `/new`, `/reset` | Start a new chat with an empty context. The previous chat stays in the history. |
| `/history` | Search and reopen chats for the active solution or folder. |
| `/rename Fix invoice totals` | Rename the current chat to **Fix invoice totals**. |
| `/compact` | Summarize the current conversation to free up context for follow-up questions. |
| `/stop` | Interrupt the current response. |
| `/settings` | Open Workbench settings. |
| `/config` | Open the same settings as `/settings`. |
| `/usage`, `/status` | Show the account and the last reported usage limits. |
| `/model`, `/effort` | Open settings to choose a model or reasoning effort. |
| `/model opus` | Select Opus for the next request. You can also use `sonnet`, `haiku` or `fable` when available. |
| `/effort high` | Set the reasoning effort for the next request. Available levels depend on the selected model. |

After `/clear`, reopening the solution starts with a fresh draft until you send a message or reopen a chat from `/history`. To clear the input and attachments in the current chat, use the **Clear** button.

`/compact` requires a resumable Claude Code session and uses your Claude quota. The model and effort settings persist across Visual Studio restarts. An unavailable choice shows an error and keeps the previous selection.

## Spelling suggestions

Right-click a word in the chat draft and choose a correction. Claude Workbench uses the Windows spelling dictionary for the selected interface language when installed. The browser menu remains available for other languages. Corrections are local and can be undone with **Ctrl+Z**.

## Follow-up messages

Under **General → Follow-ups**, choose **Queue** or **Cancel**. With **Queue**, send another message while Claude is responding. Workbench sends queued messages in order as each response finishes. You can edit, reorder or remove waiting messages. A failed send stays available for retry.

With **Cancel**, sending a follow-up stops the current response and starts a new Claude Code request in the same chat. You can also choose **Cancel** on a waiting message to send it immediately. Use **Stop** or `/stop` to end the current response without sending a replacement.

## File attachments

Long pastes appear as removable text attachments. Click one to preview it. Claude Workbench sends the full text in the message, including queued follow-ups, without requiring a file on disk.

Drag files, folders, or projects from Solution Explorer into the chat. You can also drag files from Windows Explorer or use **+ → Add photos & files** to select multiple files. Long lists wrap into rows and scroll vertically. Use the **X** on a file to remove it from the draft.

Claude Workbench sends selected images and PDFs directly with the request, including files outside the solution. You can send a PDF on its own or with a question. Each attachment can be up to 20 MiB, with a combined limit of 40 MiB. Claude Code and the selected model may impose smaller limits.

## Context menus

In the editor, **Edit with Claude Inline…** (Alt+7) opens a prompt for the selected text or the current line. Claude previews the replacement. Select **Apply** to replace the text. If the text changes while you are reviewing the preview, generate a new suggestion. **Add Selection to Claude** (Alt+K) adds the selection and file path to your chat draft.

The **Claude Workbench** submenu in the editor and Solution Explorer offers these commands.

- **Add to Claude** adds the selection or the selected file and project paths to your draft.
- **Explain**, **Write Unit Tests**, and **Review** use the selected code or items.
- **Review Changes** reviews staged and other changes to tracked files.
- **Suggest Commit Message** uses staged changes first. If the index is empty, Claude uses changes in the working tree.
- **Write Pull Request Description** compares the current branch with the detected base branch. If the comparison yields no diff, Claude uses local changes.

Analysis commands send a request when the input field is empty. If you already have a draft, they append the text for you to review before sending. Suggested commit messages and pull request descriptions appear in the chat.

## Architecture

**Settings → General → Visual Studio → Share background process across Visual Studio instances** is on by default. Turn it off and restart Visual Studio to use a dedicated worker in each instance. Restart any other open instances to apply the change there too. You can set this separately in Codex Workbench and Claude Workbench.

```mermaid
flowchart LR
    A["Visual Studio A · WebView2 and VSIX"]
    B["Visual Studio B · WebView2 and VSIX"]
    subgraph Budget["Shared CPU budget · 30% by default"]
        Worker["ClaudeWorker.exe · shared .NET 11 worker"]
        CLI1
        CLI2
        Suggestion
    end
    A <-->|Named pipe A| Worker
    B <-->|Named pipe B| Worker
    Worker <-->|Streaming JSON| CLI1["Claude Code · chat A"]
    Worker <-->|Streaming JSON| CLI2["Claude Code · chat B"]
    Worker --> Suggestion["Isolated Claude CLI suggestion"]
    CLI1 --> Queue["MSBuild queue · shared with Codex"]
    CLI2 --> Queue
    Queue --> Builds["1 build · 2 compilation slots by default"]
    A --> Snapshot["Temporary Git snapshot worker"]
```

Minimizing a Visual Studio window pauses drawing in its chat WebView. The worker keeps processing the request. Restoring the window shows the latest state without resending the message.

Each Visual Studio process keeps its own editor context, chat view, approval dialogs and native diff view. The first compatible instance starts a self-contained .NET 11 worker on Windows x64. Each instance connects over a separate named pipe restricted to the current Windows user. Different Windows sessions, elevation levels, installation paths and CLI environments can result in separate workers.

### Claude Code sessions

The worker gives each connection a separate chat engine and streams requests and responses through Claude Code using `stream-json`. Concurrent chats can use different CLI processes. Each connection keeps at most one idle CLI process for two minutes. A follow-up can reuse it only for the same chat, session ID, working directory, executable and launch options. Changing the model, reasoning level or permissions starts a new process with the updated options. When a saved Claude session ID is available, the new process can resume the conversation.

Shared chat requests carry a unique message ID. The worker checks the IDs returned by Claude Code so a background task or delayed result cannot finish another request. On older CLIs without IDs, an empty success is skipped while waiting for the actual reply. Failed requests are never automatically sent again.

Stopping a request discards that chat's CLI process. AI follow-up suggestions run separately from the chat. Requests with write access use a separate short-lived Git worker to compare the worktree before and after the request with a temporary index and object store. The native comparison window supports **Keep**, **Keep All**, **Undo**, and **Redo**.

### Performance and resources

Open **Settings → General → Performance and resources** in either Workbench. Both extensions read the same preferences for your Windows account. The monitor can be switched on or off immediately. Restart all Visual Studio instances after changing resource limits so every worker starts with the new policy. Existing saved limits take precedence over the defaults.

| Setting | Default | Effect |
| --- | --- | --- |
| Limit background work | On | Turn this off to disable all Workbench resource limits. Your saved values are retained. |
| CPU limit | **30%** | Choose 1–100% of CPU capacity for the worker group. |
| Share the CPU limit across workers | On | Codex and Claude share one budget across Visual Studio instances. Turn it off to give each worker its own budget. |
| Use below-normal priority | On | Give interactive applications priority over background work. |
| Shared build queue | On | Coordinate Workbench builds across Codex, Claude and all Visual Studio instances for this Windows account. |
| Concurrent build requests | 1 | Choose 1–16 build invocations. Each solution build uses one place, even with multiple MSBuild nodes. |
| Parallel build workers | 2 | Choose 1–64. Limits the default .NET processor count and concurrent MSBuild compilation slots. |
| Concurrent UI test runs | 1 | Choose 1–16 simultaneous GUI test runs. |
| Share the UI test limit across solutions | On | Both add-ins share this limit across solutions and Visual Studio instances in the same Windows session. Turn it off for separate limits per solution. |
| Show resource usage in chat | On | Refresh the diagnostic strip every five seconds while visible. This setting also works with resource limits disabled. |

**Scope.** The worker and its CLI descendants join a Windows job object. Visual Studio, its WebView and builds you start from the IDE remain outside the group. Sharing the CPU limit works even with separate background processes. Each shared worker has its own cleanup job so stopping one leaves the others running. Windows sessions and elevation levels have separate budgets. If a parent job prevents joining the group, the worker tries a private limit. Windows restrictions can also prevent that fallback.

**Build queue.** If Codex and Claude start builds at the same time, the first invocation to reach a supported MSBuild target gets the next available place. Other builds wait in arrival order. Stopping a build releases its place. The queue applies to the build phase. A waiting command can already have a `dotnet.exe` process. Restore-only commands, `--no-build` test runs and projects that skip the imported targets do not join the queue.

**Reading the diagnostic strip.** *Builds* and *Queued* count running and waiting requests in this queue. *.NET hosts* counts recognized build, compiler and test hosts in the Workbench worker groups. CPU measures the workers and their child processes as a percentage of the whole machine. The CPU percentage appears after the second sample. RAM sums their working sets, including shared pages. Unrelated .NET processes are excluded. *UI tests* shows active and waiting shared test runs while any are present. A test without a build can run while *Builds* shows zero.

**Builds and tests.** Each worker has a compiler server of its own, which its child builds reuse. Builds from Visual Studio or a terminal never share it. MSBuild nodes are not reused. The worker supplies `Workbench.Resources.targets` with its compiled tasks through the child environment, preserving any explicit `CustomAfterMicrosoftCommonTargets` override. The extra slots apply to MSBuild projects that load those targets. The worker limits explicit MSBuild node counts such as `dotnet build -m:10` to **Parallel build workers** for supported commands found on its child `PATH`. Smaller counts stay unchanged. With one build request at a time, MSBuild schedules the projects within that budget. An admitted sub-build launched through a shell can reuse its parent’s place. Multiple concurrent requests and larger node pools still use compilation slots for changed projects. Those slots allow a compilation to proceed after five minutes. If a sandbox prevents access to the queue or the slots, the build continues without them. A queued build waits until admitted or cancelled. `dotnet test` keeps its place in the build queue until the tests have finished.

**GUI tests.** By default, one WinForms or WPF test project runs at a time across both add-ins. This includes `dotnet test --no-build` on SDKs with `VsTestUseMSBuildOutput`. Projects can opt in with `WorkbenchUiTests=true`. Shared runs wait until a slot is free or the command is cancelled. The test framework still controls parallelism within a run. With sharing off, project tests use the nearest solution directory and can proceed after an hour of waiting. Direct test commands then run independently.

The worker adds a `dotnet` launcher to its child `PATH` for build limits. With test sharing on, it also adds a `vstest.console.exe` launcher when that command is available. Direct `dotnet vstest`, `dotnet test <assembly.dll>` and `vstest.console.exe` commands share the same slots for assemblies that reference Windows Desktop in their runtime configuration or have no such configuration file. A direct command uses one slot even when given multiple assemblies. Absolute executable paths, shells that replace `PATH`, standalone test executables and other runners can bypass this check. Visual Studio and independent terminals keep their original `PATH`. Restart all Workbench instances after updating both extensions.

After a Release build, run these checks with PowerShell 7.4 or newer on Windows. The solution test uses the sibling Workbench checkout when available.

```powershell
./scripts/Test-ResourceSettings.ps1
./scripts/Test-ResourceLimits.ps1
./scripts/Test-ResourceSlots.ps1
./scripts/Test-GuiTestLimit.ps1
./scripts/Test-BuildQueue.ps1
./scripts/Test-QueuedSolutions.ps1
./scripts/Test-NestedBuild.ps1
./scripts/Test-ResourceMonitor.ps1
```

### Lifetime and recovery

Closing one instance disconnects its pipe. Other windows can continue working. The worker exits 60 seconds after the last client disconnects. If the worker exits unexpectedly, the next request reconnects. Interrupted requests are never resubmitted automatically. To verify sharing, open **View → Claude Runtime Diagnostics** in two instances and compare their worker process IDs.

## Usage limits

The outer orange ring shows usage against the five-hour limit. The inner blue ring shows weekly usage. Hover over the indicator or focus it with the keyboard to see both percentages, local reset times and time remaining. Click it to see the full usage details and the last update. A dismissible warning appears above the input field when Claude Code reports a warning or usage reaches 90%.

Signed-in instances coordinate their checks using a shared local timestamp and reuse the latest saved quota snapshot. Claude Workbench checks the five-hour and weekly limits in the background every five minutes using Claude Code's `get_usage` control request. It also updates the display from `rate_limit_event` events during chat requests. Background checks send no chat message. The last reported values remain visible until the corresponding time window expires. A dash indicates missing data. Opening the usage panel sends no model request. [Claude Agent SDK](https://code.claude.com/docs/en/agent-sdk/python)

## Settings

| Setting | Behavior |
| --- | --- |
| Default model | Choose Sonnet, Opus, or Haiku. Fable appears when the signed-in Claude Code CLI lists it as available. You do not need to send a message first. You can also choose a model in the chat input area. |
| Reasoning effort | The CLI reports which levels each model supports. Available levels can include Low, Medium, High, Very high, and Maximum. |
| Enter key | Choose Send (default) or New line. Ctrl+Enter always sends. |
| Follow-ups | **Queue** sends the next message after the current request finishes. **Stop and send** stops the running process, then starts the next request. |
| Review changes | Show file changes from an editing request **In chat** or in a **Separate window** in Visual Studio. The separate comparison window is the default. |
| File access | Choose Read only, Plan, or Read and edit. Read only is the default. |
| IDE context | Include the active file, selected text, and open tabs in the chat context. |
| Maximum turns per request | Use the CLI default or choose 5, 10, 25, or 50 turns. |
| Working directory | Use the current solution or select a directory. |
| Claude Code CLI | Detect the executable automatically or specify the full path to `claude.exe`. |
| Language | **General → Language** controls the chat, settings, usage panel, menus, and dialogs. Choose German, English, Spanish, French, or Portuguese (Brazil). Automatic selection follows the IDE language and falls back to English. |
| Open Claude Workbench on startup | Show the last chat when a solution loads. Enabled by default. |
| Visual Studio | Configure background process sharing, tooltips, follow-up suggestions, optional AI-generated suggestions, and diagnostic logging. |

Claude Workbench saves the last model and reasoning effort selected in the chat or settings together. Both are restored when Visual Studio starts again. Changing either takes effect on the next request. Claude Workbench passes the selection to the CLI with `--model` and `--effort`. For an existing session, it also passes `--resume`. The current request keeps its original settings.

Read only, Plan, and Read and edit use Claude Code’s restricted mode. Read only allows `Read`, `Glob`, and `Grep` in the workspace. Read and edit also allows `Edit` and `Write`.

**Full access** asks for confirmation once per chat by default. Under **General → Claude Code → Confirm full access**, select **Per request**, **Per chat**, **Per Visual Studio session**, or **Until revoked**. A confirmed chat keeps its grant when reopened. The preference is shared by your Visual Studio windows and is read again before each request. The session option covers all chats in the current Visual Studio process and requires a separate confirmation in each process. **Until revoked** covers all chats and future sessions after one confirmation. Switching to Read only or changing the confirmation setting revokes access. Once confirmed, Claude can read and change files on any accessible drive, run shell commands, and use web tools. Visual Studio reviews changes in the workspace Git repository. Files outside it may change without appearing in the comparison. Declining cancels the request. Claude Code policies and Windows permissions still apply.

Follow-up suggestions use the latest reply to name the next task, ask for a recommendation between alternatives, or investigate a reported failure. A later decision can stay open while you continue with the work at hand. When there is no useful suggestion, the composer keeps its normal placeholder. Press **Tab** in the empty composer to edit a suggestion before sending it.

AI-generated suggestions are enabled by default. Each generation uses an additional request to the selected model with the latest exchange and up to two earlier exchanges for context. To keep only local suggestions, turn off **Settings → General → Visual Studio → Use AI for follow-up suggestions**. Your choice is saved across restarts. [Claude Code CLI reference](https://code.claude.com/docs/en/cli-reference)

Claude Workbench stores settings and chat history locally in `%LOCALAPPDATA%\ClaudeVsix`. Each chat has its own file in `threads`, and images are stored once in `images`. Several windows can add messages to the same chat. A message sent in another window appears after its answer is complete, the next time the chat is loaded. The first start after an update imports the previous `threads.json` and keeps it as `threads.json.migrated`. A damaged chat file is renamed to `*.damaged-<time>` and does not affect other chats. Claude Code manages its own session transcripts. **View → Claude Runtime Diagnostics** shows the worker version, process ID, CLI path, and last startup error.

## Chat diagnostics

Error notifications stay visible for at least 15 seconds unless dismissed. Open **View → Claude Runtime Diagnostics** to see the last chat warning or error with its local time. This notice stays in memory until the Visual Studio process exits. It is available even when diagnostic logging is disabled.

## Build and verification

You need Visual Studio with the **Visual Studio extension development** workload, the .NET Framework 4.7.2 targeting pack, Git, PowerShell 7, and the .NET SDK specified in [global.json](global.json).

Run these commands in Developer PowerShell for Visual Studio.

```powershell
msbuild ClaudeWorkbench.sln /restore /p:Configuration=Release /p:RestoreLockedMode=true
./scripts/Test-VsixPackage.ps1
./scripts/Test-Worker.ps1
dotnet run --file scripts/Test-Account.cs -c Release
dotnet run --file scripts/Test-Quota.cs -c Release
```

The package check verifies the language files and tool window registrations. The worker tests cover sign-in, model availability, reasoning levels, session arguments, and translation coverage. To check the interface, select each of the five languages under **General → Language**. After each switch, check the labels in the chat, settings, and usage panel. Then open an older chat and restart Visual Studio with a solution. That chat should reappear.

After a Release build, run `node --test scripts/tests/worker.test.mjs`. It builds a simulated `claude.exe`, starts the worker with it and checks streamed progress, long answers, interruption, error messages and the chat history with several windows. The test uses temporary folders only and also runs in CI.

Some files are copies shared with Codex Workbench. `node scripts/Test-SharedSources.mjs` reports copies that changed on one side only. Check out both repositories side by side, apply the change to both and run the script with `--update`.

After a solution build, run `pwsh -NoProfile -File ./scripts/Test-SharedWorker.ps1 -Configuration Release` in PowerShell 7.4 or newer. The test runs two clients in both modes, checks their process IDs and verifies that the surviving client still receives responses when its peer disconnects. The clients request different models to detect responses that reach the wrong window. The test sends no model prompt.

The VSIX is at `ClaudeVsix\bin\Release\Claude-Workbench-for-Visual-Studio-<VERSION>.vsix`. The filename includes the full build version. Press F5 to launch the debug project in the experimental Visual Studio instance.

[GitHub Actions](.github/workflows/build.yml) verifies the build and uploads the VSIX as an artifact. Each push to `main` also creates a preview release. A matching version tag such as `v1.1.64` creates a stable release.

The [Marketplace overview](marketplace/overview.md) and [publish manifest](marketplace/vs-publish.json) describe the public listing. To check a Release build locally, run `./scripts/Publish-Marketplace.ps1 -ValidateOnly`. To publish it, sign in with `VsixPublisher.exe login -publisherName MartinMartinsson` and run `./scripts/Publish-Marketplace.ps1`. The script uses the Visual Studio installation and its authenticated publisher account.

## Versioning

Claude Workbench uses the same version format as Codex Workbench. The VSIX manifest, filename, GitHub tag and diagnostics use three components. For build number 64, the package version is `1.1.64` and the assembly and worker file versions are `1.1.64.0`.

By default, `Directory.Build.targets` adds the first-parent commit count since `5b8c650` to the baseline of 8 in `ClaudeVsix\source.extension.vsixmanifest`. Each commit on `main` increments the build number by one. A merge counts as one commit. GitHub Actions fetches the full history so the branch and tag builds of the same commit produce the same version.

To override the number for a local build, pass `/p:BuildNumber=N` to MSBuild. Use a whole number from 0 to 65534. To verify the package, run `./scripts/Test-VsixPackage.ps1 -ExpectedBuildNumber N`. For a stable release, use a matching tag such as `v1.1.64`.

## Credits

The Visual Studio integration is based on Codex Workbench by Martin Martinsson and the [Codex Community Connector](https://github.com/rodrigojager/codex-visual-studio-extension) by Rodrigo Jager. The [MIT license](LICENSE), [WebView bundle notes](ClaudeVsix/UI/Webview/SOURCE.md), and [third-party notices](THIRD-PARTY-NOTICES.md) document the respective components.
