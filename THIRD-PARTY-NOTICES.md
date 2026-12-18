# 第三方组件与许可

DMaster 本体以 **MIT** 许可发布（见 `LICENSE`）。它使用了以下第三方组件，各自保留原有许可：

| 组件 | 用途 | 许可 | 来源 |
|---|---|---|---|
| [MonoTorrent](https://github.com/alanmcgovern/monotorrent) 3.0.2 | BitTorrent 引擎 | MIT | NuGet `MonoTorrent` |
| [ReusableTasks](https://github.com/alanmcgovern/ReusableTasks) 4.0.0 | MonoTorrent 依赖 | MIT | NuGet `ReusableTasks` |
| [Microsoft.Web.WebView2](https://learn.microsoft.com/microsoft-edge/webview2/) 1.0.4314.35 | 内嵌浏览器（浏览器接管/嗅探） | Microsoft 软件许可（可再分发运行时） | NuGet `Microsoft.Web.WebView2` |
| [Inno Setup](https://jrsoftware.org/isinfo.php) | 安装包制作（仅构建期） | Inno Setup License | 本地工具链 |
| [eMule](https://www.emule-project.com/) 0.50a | 可选的内置 ED2K 客户端 | **GPL v2** | 需自行下载，仓库不包含 |

## 关于 eMule

- 源码仓库和**公开安装包都不包含** eMule 的任何二进制文件（安装包只会在 `ed2k\` 里放一份说明）。
- 「内置 eMule」是可选能力：把官方的 `emule.exe` 及所需文件放到程序的 `ed2k\` 目录即可；未放置时 ED2K 交接会回退到「外部程序」或系统关联。
- eMule 采用 GPL v2，与 DMaster 的 MIT 代码是**相互独立的程序**。如果你重新分发包含 eMule 的安装包，需要自行遵守 GPL v2（例如同时提供 eMule 的源代码或书面要约）。

## 图标 / 字体

程序图标为自绘资源「蓝盘落点 / Blue Landing」（`src/DMaster.App/Assets/DMaster.ico`，生成器与预览见 `docs/branding/`），未使用第三方字体文件；界面文字使用系统字体。
