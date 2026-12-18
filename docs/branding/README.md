# DMaster 图标系统 ·「蓝盘落点 / Blue Landing」

用户确认启用的 **Lab B · B1** 方案（下载优先，墨箭水平居中并整体上移 5px）。瑞士国际主义海报／精致编辑气质：用平面色块、精准留白与几何对位构成，不含 D 字标、白箭头、厚边框、渐变或阴影，不引用第三方图片、图标字体或在线素材。

## 设计概念与已批准几何

暖纸圆角方牌上，一枚巨大 **IKB 蓝盘**像接收下载的落点；一支**墨色下箭**水平居中穿过蓝面，以一圈暖纸色留缝（keyline）托出层次。

1. **下载第一**：宽杆 + 大三角箭头是唯一主动作；蓝盘是接收盘，不是字母。
2. **三色构成**：暖纸 `#F3EAD8`（62.8%）、墨黑 `#141518`（10.8%）、IKB 蓝 `#1334E5`（26.4%）；无第四色。
3. **精准对位**：蓝盘圆心 `(512,512)`，墨箭中轴 `x=512` 同心；相对初稿整体上移 5px——顶 `124→119`、肩 `566→561`、尖 `862→857`，含留缝的上探至 `y=94`。
4. **真实透明圆角**：半径 72px（1024 基准），四角外透明、边缘抗锯齿；图形全部实色平涂。

所有尺寸墨箭中轴均为 `x=512`；由「蓝盘 mask → 墨箭向外圆角扩张的暖纸色 keyline → 墨箭 mask」叠画，4× 超采样（4096²）后 Lanczos 直接缩到目标尺寸。

| 分级 | 使用尺寸 | 蓝盘半径 | 箭杆半宽 | 顶 y | 肩 y | 箭头半宽 | 尖 y | 留缝 |
|---|---|---|---|---|---|---|---|---|
| **lg** 完整大稿 | 96 / 128 / 256 / 512 / 1024 | 370 | 64 | 119 | 561 | 190 | 857 | 25 |
| **sm** 中尺寸简化 | 32 / 40 / 48 / 64 | 372 | 70 | 117 | 563 | 200 | 859 | 31 |
| **xs** 16–24px 专用 | 16 / 20 / 24 | 382 | 88 | 103 | 553 | 224 | 887 | 38 |

- 大稿 `icon-master.png` 与用户确认的 `docs/branding/candidates/lab-b/b1-blue-landing-1024.png` 逐像素一致。
- 16px：蓝盘直径约 11.9px；墨箭通高约 12.3px、杆宽约 2.75px、箭头最宽约 7px，暖纸留缝约 1.2px；不是机械缩小，而是加粗杆、加宽头与留缝。
- 图标独立使用按印刷感校准的三色；WPF 界面 Swiss Paper 主题 token 不随本次换标改动。

## 色板与对比度

| 名称 | HEX | RGB | 角色 |
|---|---|---|---|
| 暖纸 PAPER | `#F3EAD8` | 243, 234, 216 | 方牌底、箭头留缝与抗锯齿边 |
| 墨黑 INK | `#141518` | 20, 21, 24 | 居中的下载墨箭 |
| IKB 蓝 | `#1334E5` | 19, 52, 229 | 接收蓝盘 |

sRGB 对比度：墨黑 / 暖纸 **15.28:1**；IKB / 暖纸 **6.63:1**；墨黑 / IKB 约 **2.30:1**。墨箭与蓝盘之间始终保留暖纸色留缝，不让黑直接压蓝；亮底靠暖纸边、蓝盘与墨箭定形，暗底靠暖纸圆角方牌、饱和蓝与高对比墨箭显现。

## 文件清单与用途

| 路径 | 说明 |
|---|---|
| `docs/branding/generate_icon.py` | 主生成器：蓝盘落点几何、分级尺寸、ICO 写入与程序化验收；`--check` 只校验不写盘；`--ascii` 打印 16/24/32/48px 字符色块图 |
| `docs/branding/preview_icon.py` | 规格页排版模块（由主生成器导入），产出 PNG 规格页与离线 HTML |
| `docs/branding/icon-master.png` | 1024×1024 RGBA 母版，透明圆角 |
| `docs/branding/icon-preview.png` | 1440×1000 规格页：352px 母版展示、256px 浅/深底实际尺寸、三色板、64/48/32/24/16 实际像素阶梯、16/24/32 最近邻放大 |
| `docs/branding/icon-preview.html` | 离线 HTML 快速浏览页（相对路径引用仓库内图标；逐帧 1:1 精确尺寸以 PNG 规格页与 ICO 为准） |
| `docs/branding/validation.json` | 程序化验收数据（分级映射、各尺寸色板覆盖率、透明/半透明、内部孔洞、ICO 帧目录、文件字节） |
| `docs/branding/icon-from-dist-exe.png` | 从新构建的 `dist/DMaster.exe` 实际提取的 32×32 关联图标证据 |
| `src/DMaster.App/Assets/DMaster.ico` | 应用 / 任务栏 / 托盘 / exe 内嵌图标：16、20、24、32、40、48、64、96、128、256 共 10 帧 |
| `src/DMaster.App/Assets/DMaster-about.png` | 512×512 RGBA，关于页 36×36 / 96×96 展示用 |
| `browser-extension/icon16.png` `icon32.png` `icon48.png` `icon128.png` | 浏览器扩展同款图标，与 ICO 对应尺寸使用相同分级帧 |

## 从仓库根目录再生成

```powershell
cd E:\LinShi\AI\DSH\软件\DMaster
python docs\branding\generate_icon.py                   # 重绘全部图标、预览、HTML、validation.json
python docs\branding\generate_icon.py --check           # 只读逐帧校验，不写盘
python docs\branding\generate_icon.py --check --ascii   # 另附 16/24/32/48px 字符色块图
```

环境：Windows + Python 3.13 + Pillow 13.0.0 + NumPy 2.5.5（较新的 Pillow 13 / NumPy 2 即可）。图标几何不依赖字体；规格页排版需要思源黑体 CN、Bahnschrift、Consolas（`preview_icon.py` 含候选字体回退）。

## ICO 结构与 16px 自检

- ICO 目录 10 帧按升序：16、20、24、32、40、48、64、96、128、256；16–128px 为 **32bpp BGRA DIB + AND 掩码**，256px 为 **PNG 压缩帧**。`--check` 逐帧解码核对，并与生成器内存帧逐字节一致。
- **透明边界**：16px 四角为抗锯齿半透明（alpha 201–255；12 个半透明像素、244 个全不透明、0 个全透明像素），内部透明孔洞 0；32px 有 32 个半透明像素；48/64px 起出现全透明角像素；256px 有 172 个全透明 + 256 个半透明像素；1024px 四角 alpha=0。小尺寸无整像素全透明是 1.125px 圆角半径落在半像素内的自然抗锯齿。
- **16px 最近色板**：墨黑 **12.5%** / 暖纸 **65.62%** / IKB **21.88%**；强阈值统计为暗像素 10.9% / 强蓝 21.9% / 亮像素 67.2%；唯一色 129 种，均为抗锯齿过渡。
- **16px 结构**：墨色下箭竖直居中（2–3px 杆 + 约 7px 宽箭头），两侧为连续蓝盘，箭杆/箭头与蓝之间保留暖纸留缝；无字母 D、无外框、无多余装饰，仍先读为「向下箭头落入蓝盘」。
- **32/48/64px**：使用 sm 稿（更粗箭杆、更宽留缝）；实际 ICO 帧结构可用 `--ascii` 复现。

### 16px 字符色块图（实际 ICO 帧）

```text
................
.......++.......
.....b+##+b.....
....BB+##+BB....
...BBB+##+BBB...
..bBBB+##+BBBb..
..BBBB+##+BBBB..
..BBBB+##+BBBB..
..BB+++##+++BB..
..BBb######bBB..
..bBB+####+BBb..
...BBb+##+bBB...
....BBb##bBB....
.....bB++Bb.....
................
................
```

图例：`#` 墨黑，`B` / `b` 蓝与蓝混色，`.` 暖纸与抗锯齿过渡，`+` 中间混色。字符图按 alpha 与色相粗分；角点 `alpha=201` 高于 64 也显示为 `.`。

## 本次替换范围与验证

- 替换与重出：`docs/branding/icon-master.png`、`icon-preview.png`、`icon-preview.html`、`validation.json`、`icon-from-dist-exe.png`；`src/DMaster.App/Assets/DMaster.ico`、`DMaster-about.png`；`browser-extension/icon16/32/48/128.png`。
- `python docs\branding\generate_icon.py --check` 退出码 0；母版、10 帧 ICO、about、扩展 PNG 均通过逐字节核对；16px 无内部孔洞，三主色均存在。
- `build.cmd` 重建 `dist/DMaster.exe` 成功（0 警告 / 0 错误）；从该 exe 提取的 32×32 关联图标与生成器 sm 帧逐字节一致，证据保存在 `icon-from-dist-exe.png`。
- 发布用自包含安装包暂存目录（`publish_sc` / `setup_pkg` 的 exe）未重新打包；`dist` 本地可执行文件及扩展副本已同步。
