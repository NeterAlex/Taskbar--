# Taskbar++

适用于 Windows 11 的轻量任务栏倒数日工具。基于 .NET 11（C# 15）与 NativeAOT 编译为单一原生可执行文件，界面与交互层直接使用 Win32、Direct2D / DirectWrite 与 `CsWin32` 实现，无第三方 UI 框架依赖。

## 特性

- **原生任务栏布局与避让**：默认停靠在任务栏最左侧（支持切换为托盘左侧或自定义水平偏移），通过 UI Automation 读取系统控件区域以避让开始菜单、Widgets 等内置节点；默认以独立 `WS_EX_TOPMOST | WS_EX_NOACTIVATE` 窗口叠加显示，规避 Windows 11 跨进程 `SetParent` 带来的鼠标消息阻塞。
- **多种日期与重复规则**：支持单次（可指定 `HH:mm` 具体时刻，提供内联 7×6 月历选择）、公历周年、农历周年、每月与每周循环。
- **工作日与节假日计算**：支持按自然日、工作日或小时分钟显示；内置 2027 年中国法定节假日与调休补班日历，支持合并自定义日期。
- **低开销后台驻留**：主面板窗口与 `ID2D1HwndRenderTarget` 在首次打开时按需创建，面板隐藏满 30 秒后释放 GPU 渲染目标；全屏应用切换检测采用 `EVENT_SYSTEM_FOREGROUND` 事件钩子驱动。
- **快捷交互与备份**：微件支持滚轮切换置顶日程、悬停 400ms 预览摘要卡片与 `Ctrl + Alt + D` 全局热键；支持基于 .NET 11 原生 `ZstandardStream` 的 `.tpp.zst` 压缩备份及 `.json` 导入导出。

## 工程结构

```text
.
├── Directory.Build.props          # C# 15、严格分析等级与 NativeAOT/Trim 分析配置
├── TaskbarCountdown.slnx
├── src/
│   ├── TaskbarCountdown.Core      # 领域模型、农历查表、倒数计算、工作日历与配置存储
│   ├── TaskbarCountdown.Interop   # CsWin32 P/Invoke、任务栏探测、UIA 扫描与系统事件钩子
│   ├── TaskbarCountdown.Rendering # Direct2D / DirectWrite 渲染器、主题配色与几何图标
│   └── TaskbarCountdown.App       # 消息循环、微件窗口、浮窗面板、悬停提示与托盘宿主
└── tests/
    └── TaskbarCountdown.Core.Tests
```

## 构建要求

- Windows 10 / Windows 11（`x64`）
- .NET 11 SDK（已在 `11.0.100` 下验证）
- Visual Studio Build Tools（包含 MSVC C++ 生成工具与 Windows SDK，用于 NativeAOT 本机链接）

## 编译与测试

```powershell
# 编译解决方案
dotnet build TaskbarCountdown.slnx -c Release

# 运行核心单元测试
dotnet test TaskbarCountdown.slnx -c Release --no-build

# 发布 NativeAOT 单文件可执行程序
dotnet publish src/TaskbarCountdown.App/TaskbarCountdown.App.csproj -c Release -r win-x64
```

发布产物输出路径：`src/TaskbarCountdown.App/bin/Release/net11.0-windows/win-x64/publish/TaskbarCountdown.exe`。

## 基本使用

- **左键单击微件** / **`Ctrl + Alt + D`**：打开或收起倒数日列表面板
- **左键双击微件**：直接打开新建倒数日页面
- **鼠标悬停微件**：400ms 后显示当前日程与待办摘要卡片
- **微件上滚动滚轮**：在已置顶的多个倒数日之间快速切换
- **右键微件或托盘图标**：打开快捷操作菜单（支持切换紧凑模式、重新校准位置、开机自启）

用户配置与日程数据默认保存在 `%LocalAppData%\TaskbarCountdown\state.json`。

## 已知限制

- 当前工程仅面向 `win-x64` 目标平台构建。
- 内置农历转换表覆盖 1900 年至 2100 年。
- 若使用了第三方任务栏增强或替换工具，建议在「首选项与布局」中将停靠位置切换为自定义偏移坐标。
