# CAD 快速看图 · CAD Quick Viewer

一个离线运行的 DWG / DXF 看图工具：打开快，测量全，能批注，不联网。

![主界面](docs/screenshots/main-window.png)

> 截图使用的是仓库自带的合成示例图纸 `samples/demo-floorplan.dxf`（代码生成的虚构小户型平面图），不是任何真实项目。

[English summary below](#english-summary)

## 这是什么

日常看图、量尺寸、提意见，很多时候不需要一整套正版 CAD。这个软件只做"打开图纸、量东西、写意见"这几件事，换来的是：启动快、免费、不用联网、不留数据。

## 核心优势

- **打开快**：原生解析 DWG / DXF，不依赖 AutoCAD 或其他 CAD 内核；重复打开同一张图有本地缓存加速。
- **测量全**：距离、线性、连续、点选长度、批量测量、弧长、面积、点选面积、矩形面积、角度、半径、坐标，命令行支持中文名称和拼音首字母。
- **绘图批注**：文字、引线文字、标注、图钉、云线、箭头，以及直线、多段线、矩形、圆、椭圆、手绘；批注单独保存在本机，不改动原图纸，可导出 / 导入与同事交换。
- **免费、离线、绿色版**：不需要安装，解压即用；完全在本机运行，不联网，不上传图纸或任何使用数据。

## 和同类软件比

市面上常见的商业看图软件功能更全，但往往需要安装、联网激活或收费订阅。这个软件的定位不同：只做看图和量尺寸这个子集，换取免安装、免联网、免费、源码可审查。如果你需要三维建模、天正专业对象的完整支持或协同标注，商业软件仍是更合适的选择。

## 安装和使用

1. 从 [Releases](../../releases) 下载绿色版压缩包，解压到任意文件夹。
2. 双击 `CAD快速看图.bat`（或 `app\CADViewer.exe`），不用安装。
3. 把 DWG / DXF 文件拖进窗口，或点「打开」。
4. 想双击图纸直接用本软件打开：点「看图」页的「关联DWG」。

也可以自己从源码编译（需要 .NET 10 SDK）：

```powershell
git clone https://github.com/Lorin-Wei/cad-quick-viewer.git
cd cad-quick-viewer
./scripts/build.ps1
./src/CadViewer.App/bin/Release/net10.0-windows/CADViewer.exe
```

打包绿色版：`./scripts/package.ps1`

## 功能一览

| 分类 | 内容 |
| --- | --- |
| 浏览 | 滚轮缩放、拖动平移、窗口缩放、全图、多标签页、上一张/下一张 |
| 测量 | 距离、线性、连续、点选长度、批量、弧长、面积、点选面积、矩形面积、角度、半径、坐标，结果可导出 CSV |
| 批注与绘图 | 文字、引线文字、标注、图钉、矩形/多边形云线、箭头、直线、多段线、矩形、圆、椭圆、手绘 |
| 图层与显示 | 图层面板、点选关层、背景切换、单色显示、线宽显示、全屏 |
| 查找与统计 | 查找文字、块统计（数量 + 定位 + 导出） |
| 输出 | 导出高清 PNG、打印（范围/颜色/线宽可选，实时预览） |
| 命令行 | 输入即进入命令行，支持 AutoCAD 别名、中文名称、拼音首字母 |

完整命令和快捷键列表见软件内「帮助 - 使用说明」（F1），截图：

<img src="docs/screenshots/help-window.png" width="500" alt="使用说明窗口">

## 已知限制

- 天正自定义对象（`TCH_` 开头）如果图纸里没有保存显示图形，会暂时不显示；在天正里用「图形导出」另存为 T3 格式后可正常显示。
- 缺少的 SHX 字体会用系统字体替代显示，文字内容正确，字形可能与原图略有差异；也可以把 `.shx` 字体文件放进 `app\Fonts`。
- 需要显卡支持 OpenGL 3.3（近十年的电脑基本都支持）。
- 没有代码签名，首次运行可能被 Windows SmartScreen 拦截，点「更多信息 - 仍要运行」即可。
- 测量结果受图纸绘制精度和比例设置影响，仅供参考，重要尺寸请以图纸标注和设计文件为准。

## 隐私

- 本软件完全在本机运行，**不联网**，不上传图纸或任何使用数据。
- 设置和批注保存在 `%LOCALAPPDATA%\CADViewer\`；打开加速缓存在软件目录的 `app\Cache`，都可以在「看图 - 设置」里清空或修改。
- 打印预览窗口会读取本机已安装的打印机列表，这是 Windows 系统行为，软件本身不会把这些信息发送到任何地方。

## 意见反馈

用软件「帮助 - 意见反馈」，或直接到 [Issues](../../issues) 提问题 / 建议。附截图、软件版本（「帮助 - 关于」里能看到）、操作步骤会更容易定位问题。如需附图纸，请先去除项目名称、单位等敏感信息。

## 开源许可

本项目基于 [MIT License](LICENSE) 开源。

使用的第三方开源组件（均为宽松许可，与 MIT 兼容）：

| 组件 | 用途 | 许可证 |
| --- | --- | --- |
| [ACadSharp](https://github.com/DomCR/ACadSharp) | DWG / DXF 读取（含本项目的修改，见 `external/ACadSharp/UPSTREAM.txt`） | MIT，© Albert Domenech |
| [CSUtilities](https://github.com/DomCR/CSUtilities) | ACadSharp 的依赖 | MIT，© Albert Domenech |
| [OpenTK](https://github.com/opentk/opentk) | OpenGL 绑定 | MIT，© Team OpenTK |
| [OpenTK.GLWpfControl](https://github.com/opentk/GLWpfControl) | WPF 中的 OpenGL 视图 | MIT，© Team OpenTK |
| [LibTessDotNet](https://github.com/speps/LibTessDotNet) | 填充区域三角剖分 | SGI Free Software License B |

<img src="docs/screenshots/about-window.png" width="420" alt="关于窗口，含开源组件列表">

AutoCAD、DWG 为 Autodesk 公司的商标，本软件与 Autodesk 无关联。

---

## English summary

**CAD Quick Viewer** is an offline DWG / DXF viewer for Windows. It focuses on a small set of tasks — opening drawings fast, measuring, and annotating — instead of trying to replace a full CAD suite.

- Native DWG / DXF parsing (no AutoCAD or other CAD engine required), with local caching for repeat opens.
- Full measurement toolkit: distance, linear, continuous, pick-length, batch, arc length, area, pick-area, rectangle area, angle, radius, coordinates.
- Markup and drawing tools (text, leaders, dimensions, pins, clouds, arrows, lines, polylines, rectangles, circles, ellipses, freehand) stored locally, never modifying the original file.
- Free, portable (no installer), and fully offline — no network requests of any kind, no telemetry.
- Known limits: some AEC-specific custom objects (e.g. Tangent/天正 `TCH_` entities without cached display geometry) aren't rendered; requires OpenGL 3.3; unsigned binary may trigger SmartScreen on first run.
- Licensed under [MIT](LICENSE). See the table above for third-party component licenses.

Build from source with the .NET 10 SDK: `./scripts/build.ps1`. Package a portable build: `./scripts/package.ps1`.

Feedback and bug reports: [GitHub Issues](../../issues).
