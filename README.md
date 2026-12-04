# DMaster

DMaster 下载器的发布页（**只放安装包和更新清单，不含源码**）。

| 文件 | 说明 |
|---|---|
| `DMaster-Setup-x.y.z.exe` | Windows 安装包（自包含，无需 .NET 运行时） |
| `DMaster-x.y.z-portable.zip` | 便携版（解压即用） |
| `dmaster-update.json` | 更新清单，客户端从 `releases/latest/download/dmaster-update.json` 读取 |

## 自动更新

DMaster 1.47.0 起自带更新检查：

- 启动约 8 秒后检查一次（每天最多一次）
- 设置 → 启动与后台 → 软件更新：手动检查、修改清单地址
- 下载后会校验清单里的 SHA-256，不通过直接放弃

清单格式：

``json
{
  "version": "1.47.0",
  "url": "https://github.com/FunnyGold/DMaster/releases/download/v1.47.0/DMaster-Setup-1.47.0.exe",
  "sha256": "<安装包 SHA-256>",
  "size": 55309884,
  "notes": "更新说明"
}
``