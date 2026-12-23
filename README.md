# CleanWindow

FFXIV Dalamud 插件：把纯净的游戏画面（可选含或不含游戏 UI）输出到一个独立的系统级窗口，供 OBS 用窗口捕获录制，无需向游戏注入 OBS 的游戏捕获。

## 功能

- Hook DXGI `Present`，从 `RenderTargetManager` 复制游戏渲染目标，修正 Alpha 后输出到预览窗口。
- 可选择是否包含游戏 UI（缓冲区索引可在“高级”中调整）。
- 隐身模式：预览窗口可从任务栏和 Alt+Tab 中隐藏，OBS 仍可识别。
- 游戏内 ImGui 预览、窗口置顶 / 最大化 / 点击穿透 / 透明度。
- 中文 / English。

## 指令

| 指令 | 作用 |
| --- | --- |
| `/cleanwindow` 或 `/cw` | 打开或关闭设置面板 |
| `/cw capture` | 开关画面捕获 |
| `/cw ui` | 切换是否包含游戏 UI |
| `/cw window` | 开关外部预览窗口 |
| `/cw stealth` | 开关隐身模式 |

## 安装

在 Dalamud 设置 → 测试版 → 自定义插件仓库中添加：

```
https://raw.githubusercontent.com/extrant/DalamudPlugins/main/pluginmaster.json
```

## 多交换链兼容

`Present` Hook 由进程内所有 DXGI 交换链共用（CleanWindow 自己的预览窗口、插帧输出、ImGui 多视口等）。从 1.0.0.3 起，插件在框架更新时记录 `Device.Instance()->SwapChain->DXGISwapChain`，只对游戏主交换链执行抓帧；所有交换链的原始 `Present` 照常转发一次，参数和返回值不变。从 1.0.0.4 起，`Present` 的地址也从这个主交换链读取，不再创建临时设备和交换链，避免加载插件时与 ReShade 插件互相等锁而卡死。

## 构建

需要 .NET 10 SDK 和 Dalamud CN 开发环境（`Dalamud.CN.NET.Sdk`）。

```
dotnet build -c Release
```

输出在 `bin/Release/CleanWindow/latest.zip`。

## 许可证

[AGPL-3.0-or-later](LICENSE)
