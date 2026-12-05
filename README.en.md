# WorkBuddy Computer Use

[简体中文](README.md) · English

Developed by palelunar, this plugin lets WorkBuddy control a selected Windows desktop window. The plugin lets the agent inspect an app, locate a button or text field, act on it, and read back the result. Typical targets include Notepad, File Explorer, Windows Settings, and native file dialogs.

## Built for WorkBuddy

- **Connect from WorkBuddy Desktop.** Install from the local plugin marketplace or add a custom MCP connector. The included configuration script generates the connector JSON and can use the Node.js runtime bundled with WorkBuddy.
- **Select the window before acting.** The agent identifies the target by its window handle and process ID and uses both for inspection and actions. It can distinguish windows with identical titles by inspecting them individually.
- **Choose the right observation.** Read the Windows UI Automation tree for named controls and text. Take a window screenshot to inspect the layout, or use OCR when an app draws its own controls.
- **Enter text and read it back.** Prefer setting an accessible field directly. When simulated text input is needed, confirm the field has focus and check the result with the control tree, a screenshot, or OCR. This workflow also supports Chinese text.
- **Show desktop control to the user.** When the plugin takes over the mouse or keyboard, a banner at the top of the screen reads “WorkBuddy is using your computer.” Press the physical Esc key to stop the current operation.

Use WorkBuddy’s built-in browser for ordinary web pages and this plugin for native Windows apps, browser chrome, and system dialogs.

## Install

On Windows with Node.js 22 or newer and Windows PowerShell 5.1, run this from the repository root:

~~~powershell
.\marketplace\Get-ConnectorConfig.ps1
~~~

Paste the generated JSON into a custom connector in WorkBuddy Desktop and follow the app’s trust prompt. The local marketplace also packages the connector with the desktop control skill. [Detailed installation instructions in Simplified Chinese](marketplace/README.md)

## Try it

> Open Notepad, enter a line of Chinese text in a blank tab, verify the result, and leave the window open.

This exercises window selection, inspection, text entry, and readback. Run `node tests/smoke.mjs` to check the MCP handshake, tool inventory, and Windows backend health. [Desktop control skill](marketplace/plugins/workbuddy-computer-use/skills/windows-desktop-control/SKILL.md)

## License

[Copyright and noncommercial license](LICENSE.md)
