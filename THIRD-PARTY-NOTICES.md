# Third-party notices

Claude Workbench for Visual Studio includes the following third-party components in its distributed VSIX.

## .NET runtime for the Claude worker

The self-contained Windows x64 worker for Git snapshots and App Server supervision includes the Microsoft .NET runtime.
The VSIX ships the license and third-party notices from the exact runtime pack
under `claude-worker/DOTNET-LICENSE.txt` and `claude-worker/DOTNET-THIRD-PARTY-NOTICES.txt`.

## OpenAI Codex official webview

- Product: OpenAI Codex IDE extension (`OpenAI.chatgpt`)
- Frozen webview version: `26.5527.31454`
- Local synchronization source: `CyberVinci/Modificacoes/Codex/packages/codex/resources/webview`
- Bundled destination: `ClaudeVsix/UI/Webview/webview`
- Upstream project: https://github.com/openai/codex

The original webview bundle is used with a provider check adapted for Claude follow-up suggestions and local activation of the bundled translations. It is
hosted by a Visual Studio-specific WebView2 bridge; no ownership or
relicensing of OpenAI artwork, translations, or frontend assets is implied.

## CyberVinci Codex host bridge reference

- Source: `CyberVinci/Modificacoes/Codex/packages/codex`
- Package: `@cybervinci/codex`
- License declared by the source package: EPL-2.0 OR GPL-2.0-only WITH
  Classpath-exception-2.0

The Visual Studio host is a C# adaptation of the CyberVinci/Theia bridge
contract, including the VS Code API shim transport, app-server message
routing, persisted state, and theme-variable mapping.
