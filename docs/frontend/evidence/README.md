# DMaster 瑞士纸张实拍证据

全部截图来自本轮隔离冒烟/临时测试副本（`tools\DMaster.SmokeTest\bin\Release\net10.0\` 下自行创建的目录），使用 PrintWindow(PW_RENDERFULLCONTENT) 抓取；不涉及用户真实下载或安装版数据。任务名与 URL 为演示用假数据。

| 文件 | 场景 | 尺寸 |
|---|---|---:|
| `swiss-main-light-tasks.png` | 主窗口 · 浅色 · 5 个演示任务，选中行/已完成/暂停/失败状态 | 1360×840 |
| `swiss-main-dark-live.png` | 主窗口 · 瑞士纸张夜间版（由设置页切换实时更新） | 1360×840 |
| `swiss-main-light-1000.png` | 主窗口 · 1000×680 紧凑宽度（较早一轮快照） | 1000×680 |
| `swiss-main-light-completed.png` | 主窗口 · 本地 Range HTTP 真实下载完成后的完成态 | 1360×840 |
| `swiss-settings-light.png` | 设置页 · 浅色 · 墨色 Rail + IKB 选中项 | 1080×720 |
| `swiss-settings-dark.png` | 设置页 · 瑞士纸张夜间版 | 1080×720 |
| `swiss-traymenu-light.png` | 托盘右键菜单 · 墨色菜单 5 项（PrintWindow 透明边显示为黑） | 240×246 |
| `swiss-addtask-light.png` | 「新建下载任务」精修模态窗 | 640×581 |
| `swiss-addtask-dark.png` | 「新建下载任务」精修模态窗 · 瑞士纸张夜间版 | 640×581 |
| `swiss-btadd-light.png` | 「BT 下载」精修模态窗 | 700×560 |
| `swiss-notification-light.png` | 完成通知 · 墨色底/纸白字/完成状态竖条（透明层边缘被 PrintWindow 打印为黑） | 396×96 |
| `swiss-promptdownload-light.png` | 精修后的浏览器下载确认窗（切换「用链接文字作文件名」为 ON 后） | 640×588 |
| `swiss-about-light.png` | 设置页新「关于」页 · 浅色顶部（新图标 Hero、版本/构建信息） | 1080×720 |
| `swiss-about-light-lower.png` | 设置页「关于」页 · 浅色下半部（数据诊断/许可证/致谢区） | 1080×720 |
| `swiss-about-dark.png` | 设置页「关于」页 · 瑞士纸张夜间版 | 1080×720 |

说明：当前模型不能直接看图，以上实拍以 UIA 控件树、Win32 PrintWindow、关键像素颜色与控制边界断言验证；最终视觉观感需用户在运行界面或这些截图/评审页中确认。完整过程与断言数见 [验证与变更记录](../2026-12-17-瑞士纸张-验证与变更记录.md)。
