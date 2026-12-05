# 在 WorkBuddy 桌面版接入

需要 Windows 10/11、Windows PowerShell 5.1 和 Node.js 22 或更高版本。

1. 在此目录运行 `.\Get-ConnectorConfig.ps1`。
2. 在 WorkBuddy 打开「连接器 → 自定义连接器」，添加脚本输出的配置，并按应用提示完成信任确认。配置指向此目录中的本地文件。
3. 新开会话，确认连接器加载 `wcu_*` 工具。也可以从本地插件市场安装；市场目录是包含 `.codebuddy-plugin/marketplace.json` 的此目录。

如有多个 Node.js，可以通过 `-NodePath` 指定。配套[桌面操作技能](plugins/workbuddy-computer-use/skills/windows-desktop-control/SKILL.md)说明如何选择窗口、读回结果和停止接管。
