AI 管家 AiButler

一个基于 C# 和 WPF 开发的 Windows 桌面智能 AI 管家。它可以常驻系统托盘，通过自然语言与你交流，并帮你处理备忘录提醒等日常任务。

核心功能

常驻托盘：关闭窗口后自动隐藏在右下角托盘，不占用任务栏。
智能备忘录：用自然语言设定日程，例如说明天下午三点提醒我交周报，AI 会自动解析时间并写入本地 SQLite 数据库。
准时提醒：后台定时检查，到点后自动弹出系统托盘气泡通知。
余额查询：一键查询 DeepSeek API 的账户余额。
隐私安全：API Key 保存在本地电脑的用户目录下，绝不上传至代码仓库。

运行环境要求

Windows 10 或 Windows 11
.NET 8.0 SDK
一个 DeepSeek 的 API Key

如何运行

1. 克隆本仓库到本地，执行命令 git clone https://github.com/MurongFei/AiButler.git
2. 双击打开 AiButler.sln 解决方案文件。
3. 按 F5 启动项目。
4. 首次启动时，程序会弹出一个窗口，填入你的 DeepSeek API Key 即可使用。如果填错了，可以随时点击界面上的设置Key按钮重新绑定。

配置文件位置

你的 API Key 保存在以下路径：
C:\Users\你的用户名\AppData\Local\AiButler\config.json

如果要删除本地配置，直接删掉这个文件即可。

待办清单 Roadmap

支持文件搜索与整理
支持垃圾清理
增加系统状态监控
更多自动化工具接入

开源协议

本项目基于 MIT License 开源。
