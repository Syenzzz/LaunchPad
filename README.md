<div align="center">

<img src="browser-extension/icons/icon128.png" width="88" height="88" alt="LaunchPad Logo" />

# LaunchPad

**面向 Windows 11 的轻量悬浮式应用与网页启动台**

按下 `Alt + Space` 随时唤起，集成应用启动、网页收藏、拼音检索与 Edge / Chrome 同步。

[![Release](https://img.shields.io/badge/Release-v2.0-3478F6?style=flat-square)](https://github.com/Syenzzz/LaunchPad/releases/latest)
[![Platform](https://img.shields.io/badge/Platform-Windows%2011-0078D4?style=flat-square)](#安装与使用)
[![Runtime](https://img.shields.io/badge/.NET-10%20WPF-512BD4?style=flat-square)](#开发与构建)
[![Extension](https://img.shields.io/badge/Extension-Edge%20%7C%20Chrome-2E9E6B?style=flat-square)](#浏览器同步插件edge--chrome)

[功能亮点](#功能亮点) · [界面预览](#界面预览) · [安装与使用](#安装与使用) · [浏览器插件](#浏览器同步插件edge--chrome) · [快捷键速查](#交互与快捷键) · [开发与构建](#开发与构建)

<br />

<img src="docs/preview/hero.png" width="860" alt="LaunchPad v2.0 主界面" />

</div>

---

## 功能亮点

| 能力 | 说明 |
| :--- | :--- |
| **应用 / 网页双分区** | 顶部一键切换「应用」与「网页」分区；网页文件夹在主网格内**直接就地展开**，无需弹窗遮挡，两种分区均支持自由拖拽排序与建组。 |
| **拼音与首字母秒搜** | 零外部依赖内置拼音索引，英文输入状态下直接敲首字母（`jsb` → 记事本、`zyglq` → 资源管理器）、全拼或英文词首缩写（`me` → Microsoft Edge）即可跨区检索。 |
| **多源便捷导入** | 支持外部**直接拖拽**文件 / 文件夹 / 浏览器收藏夹链接入窗（内置拖拽防失焦收起与顶部**图钉固定**）；也支持手动添加文件、磁盘文件夹、网址、**已安装应用（含 Store / UWP）**及**本机 Edge / Chrome 收藏夹批量导入**（按文件夹自动建组）。 |
| **Edge / Chrome 同步插件** | 随包内置 Manifest V3 扩展（`browser-extension`），支持工具栏一键导入当前网页、右键导入页面/链接，以及在插件「收藏夹」页签中勾选单个或整组文件夹同步到 LaunchPad。 |
| **高清网页图标与苹方字体** | 自动多源择优抓取高清网站图标（`apple-touch-icon` / 高清 PNG），低分老站图标自动圆角卡片化防模糊；内置简体苹方字体（`.PingFang SC`），开箱即清晰。 |
| **原生材质与个性定制** | 采用 Windows 11 原生 Accent Acrylic 毛玻璃、系统圆角与阴影，高对比度或关闭透明时自动回退实色；支持切换主题（跟随系统 / 深色 / 浅色）、网格密度（`6×3` / `7×4` / `8×5`）、开机自启、右键管理员运行与打开所在位置。 |
| **配置备份与应用内更新** | 配置以原子替换 + 自动备份保存在 `%USERPROFILE%\.launchpad`，支持 JSON 备份导入导出；v2.0 起内置 GitHub Releases 自动版本检查与更新提示。 |

---

## 界面预览

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/preview/home.png" alt="应用与网页双分区主界面" /><br />
      <sub><b>主界面 · 应用 / 网页双分区</b></sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/preview/search.png" alt="即时搜索与拼音检索" /><br />
      <sub><b>即时搜索 · 支持中文、拼音与首字母</b></sub>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <img src="docs/preview/edit.png" alt="整理模式与拖拽分组" /><br />
      <sub><b>整理模式 · 拖拽排序、分组与跨页</b></sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/preview/settings.png" alt="设置与项目管理" /><br />
      <sub><b>窗口内设置 · 项目管理、快捷键与常规外观</b></sub>
    </td>
  </tr>
</table>

> 预览图由运行中的 WPF 视觉树直接渲染（未叠加 DWM 桌面壁纸模糊），实际使用时会自动透出 Windows 11 桌面与后方窗口的实时毛玻璃效果。

---

## 安装与使用

### 1. 下载运行（免安装便携版）

1. 前往 [Releases](https://github.com/Syenzzz/LaunchPad/releases/latest) 下载 `Launchpad-win-x64.zip`。
2. 解压至长期保留的目录（例如 `%LOCALAPPDATA%\Programs\LaunchPad`）。
3. 双击运行 `Launchpad.exe`（已自包含 .NET 10 运行时、苹方字体与浏览器插件，无需额外安装运行环境）。
4. 程序将驻留在系统托盘，按 **`Alt + Space`** 或单击托盘图标即可唤起。

### 2. 开机自启与更新

- **开机自启**：打开右上角「设置 → 常规与外观」，勾选 **「登录 Windows 时自动启动」** 即可。
- **配置安全**：你的项目列表与布局统一保存在 `%USERPROFILE%\.launchpad`（兼容迁移旧版 `%LocalAppData%\Launchpad`），从启动台移除入口**不会**卸载软件或删除原文件。
- **版本更新**：v2.0 起启动台会自动检查 GitHub 最新版本并在界面内提醒，也可在「设置 → 常规与外观」手动点击「检查更新」。覆盖解压新版压缩包即可完整保留原有配置。

---

## 浏览器同步插件（Edge / Chrome）

同一套 Manifest V3 插件同时支持 **Microsoft Edge** 与 **Google Chrome**，位于解压目录中的 `browser-extension` 文件夹（可在 LaunchPad「设置 → 常规与外观 → 浏览器插件目录」一键打开）。

| 浏览器 | 加载步骤 |
| :--- | :--- |
| **Microsoft Edge** | 打开 `edge://extensions` → 开启左侧 **开发人员模式** → 点击 **加载解压缩的扩展** → 选择 `browser-extension` 目录 |
| **Google Chrome** | 打开 `chrome://extensions` → 开启右上角 **开发者模式** → 点击 **加载已解压的扩展程序** → 选择 `browser-extension` 目录 |

- **当前网页**：点击扩展图标可编辑名称一键导入，或在网页 / 链接上右键选择「导入到 LaunchPad」。
- **收藏夹批量同步**：切换到扩展弹窗内的 **「收藏夹」** 页签，可按文件夹浏览并勾选单个或整组网址导入，支持勾选「按文件夹建分组」自动在 LaunchPad 网页区建同名文件夹。
- 通信仅通过本机回环地址 `127.0.0.1:47891` 完成，不上传任何数据到外部服务器。

---

## 交互与快捷键

| 操作 | 效果 |
| :--- | :--- |
| `Alt + Space`（可自定义） | 唤起或收起启动台（居中显示在鼠标所在屏幕） |
| 鼠标滚轮 / `PageUp` / `PageDown` | 上下翻页 |
| 方向键 + `Enter` | 键盘选择并启动项目 |
| `Esc` | 依次关闭弹层 → 文件夹 → 整理模式 → 搜索 → 设置 → 启动台 |
| 点击右上角 **图钉** 图标 | 固定窗口，切换桌面或浏览器连续拖入项目时不自动收起 |
| 拖拽图标停留在另一图标中央 `500ms` | 合并创建分组文件夹 |
| 拖拽图标停留在窗口左右边缘 `450ms` | 自动翻页并继续拖拽放置 |
| 右键项目图标 | 重命名 / 以管理员身份运行 / 打开所在位置 / 移除入口 |

---

## 开发与构建

环境要求：Windows 11 + [.NET 10 SDK](https://dotnet.microsoft.com/)。

### 仓库结构

```text
LaunchPad/
├─ Launchpad/                 # WPF + WinForms 主程序（界面、托盘、同步桥、更新检测、内置字体与图标）
├─ Launchpad.Core/            # 平台无关核心库（拼音搜索、布局编辑、网格几何、版本比较、原子存储）
├─ Launchpad.Core.Tests/      # 核心逻辑自动化测试
├─ Launchpad.UiTests/         # 发布产物端到端 UI 与交互验证
├─ Launchpad.Provision/       # 可选的一次性桌面应用初始化工具（需显式加 --apply）
└─ browser-extension/         # Microsoft Edge / Chrome 同步扩展（Manifest V3）
```

### 常用命令

```powershell
# 运行核心逻辑单元测试
dotnet run --project .\Launchpad.Core.Tests\Launchpad.Core.Tests.csproj

# 构建桌面端（Release）
dotnet build .\Launchpad\Launchpad.csproj --configuration Release

# 发布 Windows x64 自包含便携版到 dist\Launchpad-Redesign
dotnet publish .\Launchpad\Launchpad.csproj --configuration Release --runtime win-x64 --self-contained true --output .\dist\Launchpad-Redesign

# 运行发布产物的端到端 UI 验证
dotnet build .\Launchpad.UiTests\Launchpad.UiTests.csproj -c Release
.\Launchpad.UiTests\bin\Release\net10.0-windows\Launchpad.UiTests.exe .\dist\Launchpad-Redesign .\artifacts\ui-verify
```
