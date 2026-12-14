# MoChi Todo

> **开发分支 · 1.8.3**　此版本尚未发布。下方下载链接和截图对应 [稳定版 1.7.1](https://github.com/WanNaa/mochi-todo/tree/main)。开发版新增的功能见[更新日志](CHANGELOG.md)。

一款可离线使用的 Windows 桌面待办应用。用清单和日历安排任务，在看板上拖动卡片跟进进度，专注时只留下桌面小窗。也可以把喜欢的图片做成轮播横幅，搭配每日一言。

**[下载 Windows x64 版](https://github.com/WanNaa/mochi-todo/releases/download/v1.7.1/MoChi-Todo-1.7.1-win-x64.zip)** · [v1.7.1 发行页](https://github.com/WanNaa/mochi-todo/releases/tag/v1.7.1) · [使用说明](MoChi%20Todo/使用说明.md) · [更新日志](CHANGELOG.md) · [云同步配置](docs/cloud-sync.md)

![紧凑模式下的待办清单、聚焦与计划日期](docs/screenshots/tasks.png)

<details>
<summary>查看任务看板、日历和设置</summary>

![任务看板中的四种进度](docs/screenshots/board.png)

| 任务日历 | 常规设置 |
| --- | --- |
| ![按日期查看待办](docs/screenshots/calendar.png) | ![调整默认视图和快捷键](docs/screenshots/settings.png) |

以上界面由 Windows 版使用示例任务渲染。

</details>

## 快速开始

1. 下载并解压整个 ZIP 到有写入权限的文件夹。个人数据会保存在程序旁的 `data/` 目录。
2. 双击 `MoChi Todo.exe`。如果提示缺少运行时，请从 [微软 .NET 8 下载页](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0) 安装 Windows x64 版的 **.NET Desktop Runtime 8** 和 **ASP.NET Core Runtime 8**。
3. 在输入框写下第一条待办，按 `Enter` 保存。点击任务左侧的星星，把它加入当天的「聚焦」列表。切换到「全部」可查看未归档的待办和已完成任务。

默认点击关闭按钮会收进系统托盘，提醒和定时同步仍可运行。要完全退出，请右击托盘图标，选择「退出」。

## 常用功能

| 想做什么 | 从哪里开始 |
| --- | --- |
| 拆分任务 | 用子任务列出步骤，给任务添加备注、链接或附件。右击常用任务，选择「保存为任务模板」。 |
| 安排时间 | 在「视图 → 任务日历」切换周视图和月视图。在「视图 → 每日时间轴」拖动任务调整计划时间，截止时间保持不变。 |
| 跟进进度 | 打开「视图 → 任务看板」，在待办、进行中、等待中和完成四列之间拖动任务。 |
| 开始专注 | 右击待办选择「开始专注」。收起计时窗口后计时继续，可从「任务 → 专注计时」返回。 |
| 回顾一周 | 「视图 → 本周回顾」可查看已完成、多次推迟和未排期的任务。「统计、周报与成就」可生成周报。 |
| 整理图片 | 在「资料库 → 照片墙」搜索、框选和批量收藏图片。双击图片查看大图，关闭看图窗口后，浏览过的图片才统一计入已审阅。 |
| 自定义桌面 | 在「设置 → 外观」切换主题、界面大小和横幅高度。在「视图」中打开桌面小窗或桌宠。 |

## 默认快捷键

| 使用场景 | 快捷键 | 操作 |
| --- | --- | --- |
| 程序运行时 | `Ctrl + Alt + 空格` | 从其他应用快速添加待办 |
| 主窗口 | `Ctrl + N` / `Ctrl + F` | 定位到新建框 / 搜索框 |
| 主窗口 | `Ctrl + K` | 搜索任务、备注、子任务和图片 |
| 任务列表 | `Ctrl + Z` / `Ctrl + Y` | 撤销 / 重做 |
| 看图 | `←` / `→` | 上一张 / 下一张 |
| 看图 | `Ctrl + 滚轮` | 放大或缩小图片 |
| 看图 | `F` / `D` / `Z` | 喜欢 / 不喜欢 / 撤销不喜欢 |
| 看图 | `B` / `Ctrl + S` / `F11` | 添加书签 / 另存为 / 切换全屏 |

## 数据、备份与同步

本地使用无需登录。打开「设置 → 数据与同步」可以管理以下选项。

- **备份与恢复**　开启「有改动时自动备份」后，可按日期选择要恢复的版本。导入时，合并只添加本机缺少的待办，完整替换会覆盖本机数据。
- **换电脑**　在旧电脑上选择「导出数据包」，在新电脑上选择「导入数据包」。如果手动迁移，请先退出程序，再复制整个 `data/` 目录。只复制 JSON 文件会遗漏收藏图片。
- **账号云同步**　连接自己的 Supabase 项目后，默认每天中午 12:00（本机时间）同步。可以自定义时间、改成仅手动同步，或分别选择同步待办和共享资料库。

首次使用 Supabase 请先阅读[配置指南](docs/cloud-sync.md)。[待办脚本](database/mochi_sync.sql)用于初始化任务同步，[资料库脚本](MoChi%20Todo/mochi_library.sql)用于同步收藏与播放列表。

## 从源码构建

在 Windows 上安装 [.NET 8 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)，在仓库根目录打开 PowerShell，执行以下命令。

```powershell
dotnet build "MoChi Todo/MoChi Todo.csproj" -c Release
dotnet run --project "MoChi Todo/MoChi Todo.csproj" -c Release --no-build
```

稳定版在 `main` 分支，开发中的功能在 `dev` 分支。下载正式版请使用 [Releases](https://github.com/WanNaa/mochi-todo/releases)。[构建与发布说明](docs/releasing.md)介绍如何打包并核对文件。

[WPF 项目文件](MoChi%20Todo/MoChi%20Todo.csproj) · [第三方组件声明](licenses/) · [字体许可](MoChi%20Todo/Fonts/OFL.txt)
