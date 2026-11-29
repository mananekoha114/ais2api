ais2api Client for macOS (Apple Silicon / ARM64)
================================================

[中文说明]

1. 安装方式
   将 ais2api-client.app 拖入右侧的 Applications（应用程序）文件夹。

2. 首次打开放行（无 Apple Developer 公证的 Ad-hoc 签名包）
   由于本发行包未经过 Apple Developer 付费公证，首次打开时 macOS Gatekeeper
   可能提示“无法验证开发者”或“已损坏，无法打开”。请任选以下两种方式之一放行：

   方式 A：终端移除隔离属性（推荐，一步完成）
     xattr -cr /Applications/ais2api-client.app

   方式 B：通过系统设置图形界面放行
     1) 尝试打开 /Applications/ais2api-client.app 并关闭拦截提示；
     2) 打开“系统设置” -> “隐私与安全性”；
     3) 在“安全性”区域找到 ais2api-client.app 的拦截记录，点击“仍要打开”并确认。

3. 功能定位
   macOS 版客户端以“纯远程管理模式”运行（不包含本机 C++ 网关与浏览器引擎），
   用于安全连接并管理部署在 Windows、Linux、Docker 或 Android 设备上的 ais2api 网关。
   完整说明见：https://github.com/mananekoha114/ais2api/blob/main/docs/client.md

------------------------------------------------

[English Guide]

1. Installation
   Drag ais2api-client.app into the Applications folder.

2. First Launch (Ad-hoc Signed Build Without Apple Notarization)
   Because this open-source build is ad-hoc signed without paid Apple Developer
   notarization, macOS Gatekeeper may block the first launch. Choose either method:

   Method A: Clear quarantine attribute via Terminal (recommended)
     xattr -cr /Applications/ais2api-client.app

   Method B: Allow via System Settings
     1) Try opening /Applications/ais2api-client.app once and dismiss the prompt.
     2) Open System Settings -> Privacy & Security.
     3) Scroll to the Security section and click "Open Anyway" next to ais2api-client.app.

3. Scope
   The macOS client operates in Remote Management Mode (no bundled C++ gateway or
   browser runtime) to connect to and manage ais2api gateways running on Windows,
   Linux, Docker, or Android.
