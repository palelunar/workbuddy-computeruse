---
name: windows-desktop-control
description: 在 WorkBuddy 中查看或操作 Windows 原生窗口、对话框与控件。普通网页优先用宿主浏览能力。
---

# Windows 桌面操作

1. 用 `wcu_list_windows` 找到用户指定的窗口。在后续操作中使用返回的窗口句柄与进程 ID。窗口或弹窗改变后重新枚举和观察。
2. 用 `wcu_accessibility_tree` 读取控件，用 `wcu_snapshot` 同时看截图和控件。自绘内容可用 `wcu_ocr`，OCR 返回的词坐标是物理屏幕坐标。
3. 先用近期观察到的 `elementId` 调用 `wcu_invoke` 或 `wcu_set_value`。需要输入时确认目标窗口和输入焦点。只有没有可用的控件 ID 时才用已核对的屏幕坐标。
4. 操作后读回结果。`verification: "sent"` 只说明动作已送交系统。被遮挡或焦点改变时应先观察，再决定是否重做。

发出物理鼠标或键盘输入时，顶部会显示接管状态。用户按 Esc 后停止该轮操作。


按图点击时，把最新窗口截图的 `screenshotId` 和图内的 `x/y` 放进 `imagePoint`，并保留窗口句柄与进程 ID。窗口移动后重新截图。
