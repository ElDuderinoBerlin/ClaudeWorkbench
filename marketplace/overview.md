# Claude Workbench for Visual Studio

Use Claude Code from a docked chat in Visual Studio 2022 and 2026 on Windows x64. Claude Workbench connects to your locally installed Claude Code CLI and uses your existing sign-in.

## Work with your code

- Right-click a word in the chat draft for local spelling suggestions in the selected language when the Windows dictionary is installed.
- Open **View → Claude Workbench** to resume your last chat. Choose the model and reasoning effort in the composer.
- Drag files, folders, or projects from Solution Explorer into the chat. Add files, PDFs, and images from Windows Explorer or use **+ → Add photos & files**.
- Press **Alt+K** to add selected code to the draft. Press **Alt+7** to preview an inline edit and apply it when ready.
- Right-click a selection, file, or project to explain code, write unit tests, review changes, or draft a commit message or pull request description.
- Review file changes in the chat or in a Visual Studio comparison window. The separate window supports keeping, undoing, and redoing changes.
- Hover over the usage rings for five-hour and weekly limits, reset times and time remaining. Claude Workbench refreshes them every five minutes while signed in and during chat requests.

![Claude Workbench chat with five attached source files and a draft request](https://raw.githubusercontent.com/ElDuderinoBerlin/ClaudeWorkbench/main/marketplace/screenshots/claude.chat.png)

## Setup

1. [Install Claude Code](https://code.claude.com/docs/en/setup) and run `claude auth login`.
2. Install Claude Workbench and restart Visual Studio. Open a solution or select **View → Claude Workbench**.
3. Open **General → Claude Code** to select a model, set the working directory, and choose file access. **Read only** is the default. Git is required for worktree comparisons.

**Full access** asks for confirmation before allowing access to other drives, shell commands, and the network. Choose confirmation per request, per chat (default), per Visual Studio session, or until revoked under **General → Claude Code**. Confirmed chats retain access when reopened. The last option covers all chats across restarts until you switch to Read only or change the setting. Selected PDFs and images can be sent directly in read-only mode.

Choose English, German, Spanish, French, or Brazilian Portuguese under **General → Language**. Use **Back to chat** to return to the conversation.

![Settings for language, change review, follow-up messages, and the send shortcut](https://raw.githubusercontent.com/ElDuderinoBerlin/ClaudeWorkbench/main/marketplace/screenshots/claude.settings.png)

## Project and support

Claude Workbench is an independent extension maintained by [Martin Martinsson](https://github.com/ElDuderinoBerlin). It builds on [Codex Workbench](https://github.com/ElDuderinoBerlin/CodexWorkbench) and [Codex Community Connector](https://github.com/rodrigojager/codex-visual-studio-extension) by Rodrigo Jager. Claude Code access is required and usage is subject to your account limits.

[Source and setup](https://github.com/ElDuderinoBerlin/ClaudeWorkbench) · [Releases](https://github.com/ElDuderinoBerlin/ClaudeWorkbench/releases) · [Report an issue](https://github.com/ElDuderinoBerlin/ClaudeWorkbench/issues) · [Third-party notices](https://github.com/ElDuderinoBerlin/ClaudeWorkbench/blob/main/THIRD-PARTY-NOTICES.md)
