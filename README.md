# Taskbar++

Windows 11 任务栏原生倒数日组件，基于 .NET 11 + NativeAOT 与 Win32 / Direct2D 构建，单文件无运行时依赖。

## 功能

- 任务栏左侧 / 托盘左侧 / 自定义偏移停靠，跟随系统主题与强调色
- 支持单次（含 `HH:mm` 与内联月历）、公历年、农历年（1900–2100）、每月及每周规则
- 支持自然日、工作日与小时分钟视图，内置 2027 年法定节假日及调休日历
- 支持滚轮切换、悬停摘要卡片、`Ctrl + Alt + D` 全局热键及 `.tpp.zst` / `.json` 备份

## 目录结构

```text
src/
├── TaskbarCountdown.Core       # 模型、农历、倒数计算与 JSON / Zstd 存储
├── TaskbarCountdown.Interop    # CsWin32 P/Invoke、任务栏探测与事件钩子
├── TaskbarCountdown.Rendering  # Direct2D / DirectWrite 渲染
└── TaskbarCountdown.App        # 消息循环、叠加窗口与托盘宿主
tests/
└── TaskbarCountdown.Core.Tests
```

## 构建

环境要求：Windows 10/11 (`x64`)、.NET 11 SDK、Visual Studio Build Tools（MSVC C++ 与 Windows SDK）。

```powershell
dotnet build TaskbarCountdown.slnx -c Release
dotnet test TaskbarCountdown.slnx -c Release --no-build
dotnet publish src/TaskbarCountdown.App/TaskbarCountdown.App.csproj -c Release -r win-x64
```

产物：`src/TaskbarCountdown.App/bin/Release/net11.0-windows/win-x64/publish/TaskbarCountdown.exe`

## 使用

- `左键单击` / `Ctrl + Alt + D`：打开或收起面板
- `左键双击`：新建倒数日
- `滚轮`：切换置顶日程
- `右键`：快捷菜单
- 配置文件：`%LocalAppData%\TaskbarCountdown\state.json`
