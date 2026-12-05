# WorkBuddy Computer Use

简体中文 · [English](README.en.md)

由 palelunar 开发，让 WorkBuddy 操作你指定的 Windows 窗口。它能查看界面、定位按钮和输入框、点击或录入文字，并在操作后读取实际结果。适合处理记事本、资源管理器、设置、文件选择器以及其他需要桌面交互的应用。

## 针对 WorkBuddy 的适配

- **从桌面版直接接入。** 插件提供本地插件市场、MCP 连接器和配套技能。桌面版也可以接入自定义连接器，配置脚本会生成对应的 JSON，并可使用 WorkBuddy 随附的 Node.js。
- **先选窗口，再操作。** 先从窗口列表确认目标，再用窗口句柄与进程 ID 贯穿观察和操作。遇到同名窗口，可以照着截图辨认。窗口状态改变后，先重新观察。
- **按需要选择观察方式。** 用 UI Automation 控件树读取按钮、文本和输入框。需要确认布局时，查看目标窗口截图。遇到自绘界面或读不到的控件时，可以用 OCR 辅助定位。
- **支持中文录入和结果核对。** 能直接给控件赋值时优先使用该路径。需要模拟文本输入时，先确认焦点，写入后再通过控件树、截图或 OCR 读回。
- **用户能看到接管状态。** 接管鼠标或键盘时，屏幕上方会出现「WorkBuddy is using your computer」。按物理 Esc 可以中止当前操作。

WorkBuddy 自带的浏览能力适合普通网页。这个插件用于本机应用、系统对话框、浏览器标签栏和其他原生控件。

## 安装

需要 Windows、Node.js 22 或更高版本以及 Windows PowerShell 5.1。从仓库根目录在 PowerShell 中运行：

~~~powershell
.\marketplace\Get-ConnectorConfig.ps1
~~~

打开 WorkBuddy 的「连接器 → 自定义连接器」，粘贴脚本输出的配置，并按界面提示完成信任确认。也可以从本地插件市场安装插件和技能。[完整安装说明](marketplace/README.md)

## 试用

> 打开记事本，在空白页面里输入一行中文，然后核对文字。保留窗口打开。

这个例子覆盖找窗口、观察编辑区、录入和读回。开发时可运行 `node tests/smoke.mjs`，检查 MCP 握手、工具清单和 Windows 后端健康状态。[桌面操作技能](marketplace/plugins/workbuddy-computer-use/skills/windows-desktop-control/SKILL.md)

## 版权及许可

[版权及免费非商用许可](LICENSE.md)
