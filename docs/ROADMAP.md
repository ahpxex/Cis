# Cis 路线图

三个大阶段及其顺序已经确定：**macOS → Linux 与 Windows → 移动端（iOS、Android）**。

各大阶段内部的小阶段目前是**草案**，等待确认。每个小阶段都写了退出条件。框架以性能和稳定性优先，所以“做完”必须能被测试、快照或冒烟运行验证，而不是凭感觉。

已完成的基础：`Cis.Core`（几何、颜色、reactive、Dispatcher）和 `Cis.Graphics`（Scene、路径、描边、覆盖率光栅化、mask atlas），有测试覆盖。`Cis.Interop.ObjC` 已写好但还没有测试。

## 阶段一：macOS

与 README 原来的顺序（渲染器 → 文字 → macOS 后端 → UI）相比，这份草案做了三处调整：

- 最前面加了“契约”和“测试基础设施”两步。
- macOS 后端提前到文字之前。
- 文本输入和无障碍单独列为一步。

### 1.1 渲染与平台契约

在写渲染器之前，先把会影响接口形状的问题定下来，写成 `docs/design/` 下的设计文档：

- **帧模型**：每个控件缓存自己的绘制片段，只重录变化的部分；跟踪脏区域，只重绘变化的屏幕区域。
- **图层合成**：组透明度、裁剪后的效果需要离屏图层。渲染器的多遍绘制结构从一开始就要支持。
- **线程模型**：是否使用独立的渲染线程，以及 Scene、Bitmap、GlyphRun 的跨线程规则。
- **失败契约**：GPU 设备丢失和没有 GPU 时怎么办，比如重建资源或者退回 CPU 渲染。
- **大路径**：超出 atlas 页面的路径要有缓存策略。
- **平台抽象要为以后留余地**：移动端现在不做，但抽象不能堵死它。不能假设只有鼠标（指针事件要统一鼠标、触摸、笔），不能假设一定有多窗口，不能假设进程常驻（要能处理挂起和恢复）。还要预留安全区和软键盘的布局余量、IME 的接入方式，以及无障碍需要的语义信息。
- **顺手修正依赖图**：`Cis.Platform` 和 `Cis.Rendering.Metal` 去掉对 `Cis.Text` 的无用引用。

**退出条件**：设计文档经确认；`IRenderer`、`Scene` 和平台接口按设计改完；构建通过，现有测试全部通过。

### 1.2 测试基础设施

- 补上 ObjC 互操作测试：msgSend 原型、运行时建类、block、CFRunLoop source、NSString。
- 实现 `Cis.Platform.Headless` 后端。
- 实现 CPU 参考渲染器，基于现有的 `CoverageRasterizer` 实现 `IRenderer`，输出到 `Bitmap`。它同时是测试基准，也是 GPU 不可用时的兜底。
- 快照测试工具：渲染结果与 PNG 基准图比较，允许设定误差。

**退出条件**：互操作测试覆盖上面列出的每一项；每种 `SceneOp` 在 CPU 渲染器上都有快照测试并通过。

### 1.3 Metal 渲染器

- 支持离屏渲染和读回像素，实现全部 `SceneOp`。
- 处理 mask atlas 上传、离屏图层，以及设备和资源的生命周期。

**退出条件**：1.2 的整套快照测试在 Metal 上通过，与 CPU 参考的结果在误差范围内一致；记录性能基线（典型场景的帧时间）；长时间运行后内存不增长。

### 1.4 macOS 平台后端

- NSApplication 和 NSWindow，绘制目标用 `CAMetalLayer`。
- 按显示器刷新节奏出帧；`Dispatcher` 接入 CFRunLoop。
- 鼠标、触控板、滚轮、键盘事件；缩放比例变化；剪贴板；调整窗口大小。

**退出条件**：`Cis.Gallery --smoke` 能开窗、渲染若干帧后以 0 退出，并在 CI 的 macOS 机器上运行；手动检查调整窗口大小时没有空白帧和闪烁。

### 1.5 文字（策略待定）

文字的实现策略还没定，下面两个方案二选一：

- **方案 A：一开始就纯 C#。** 自己解析 OpenType（cmap、glyf/CFF、hmtx、GSUB/GPOS），先支持拉丁字母和中日韩文字的整形，再实现断行（UAX #14）、双向文本（UAX #9）和字体回退。字体发现用 CoreText。
- **方案 B：先用 CoreText 过渡。** 整形和排版先交给 CoreText，藏在接口后面，之后再替换成纯 C# 实现。

两个方案都要扩展 `IGlyphTypeface`，以支持彩色 emoji（COLR/CPAL 和位图字形）。

**退出条件**：选定支持的文字都有排版快照测试；整形结果与参考数据一致（参考数据以测试文件形式存放，不引入原生库）。

### 1.6 UI 核心

- 基于 signal 的控件树、布局系统、命中测试与输入路由、焦点与键盘导航、主题。
- 基础控件：Text、Button、Stack/Grid、ScrollView、虚拟化列表。

**退出条件**：控件测试在 Headless 后端上运行；Gallery 演示每个控件；设定并达到性能预算，比如一万项列表滚动时的帧时间。

### 1.7 文本输入与无障碍

- 文本编辑：光标、选区、撤销；TextBox 控件。
- IME：通过 `NSTextInputClient` 支持中文、日文输入法。
- 无障碍：语义树对接 NSAccessibility。

**退出条件**：拼音输入法可以在 TextBox 里正常输入（按手动检查清单）；VoiceOver 能朗读并操作 Gallery 里的控件。

### 1.8 加固与发布

- 把性能基准加进 CI；做压力测试和长时间运行测试；完善崩溃处理。
- 用 NativeAOT 发布 Gallery；补文档。

**退出条件**：NativeAOT 发布的 Gallery 可以正常运行；各项基准都在预算内；发布 macOS 预览版。

## 阶段二：Linux 与 Windows

先粗列，等阶段一结束后再细化：

- **2.1 第二套 GPU 后端与着色器策略**：确定 Windows 和 Linux 用哪种图形 API，以及在不依赖交叉编译库的前提下如何维护多套着色器。
- **2.2 Windows 后端**：Win32 窗口、按显示器的 DPI、通过 TSF 接入 IME、用 DirectWrite 发现字体、用 UI Automation 支持无障碍。
- **2.3 Linux 后端**：Wayland（以及是否支持 X11）、xkbcommon 键盘布局、IME、fontconfig 字体发现、用 AT-SPI 支持无障碍。
- **2.4 三平台一致性**：三个平台都跑 CI 和快照测试；`Cis.Desktop` 按操作系统选择后端。

**待决定**：

- Windows 用 D3D11、D3D12 还是 Vulkan；Linux 用 Vulkan 还是 OpenGL。
- Linux 上哪些库算“系统库”（libwayland-client、xkbcommon、fontconfig、Vulkan loader）。
- 是否支持 X11。
- CI 机器上没有 GPU 时，用什么跑渲染测试。

## 阶段三：移动端

先粗列：

- **3.1 iOS**：UIKit 宿主，复用 Metal 渲染器，NativeAOT（.NET 9 起正式支持 iOS）。
- **3.2 Android**：GPU 后端、宿主 Activity、JNI 互操作。
- **3.3 移动端交互**：触摸手势、软键盘、安全区、应用生命周期、单窗口。

**待决定**：

- Android 的运行时。NativeAOT 在 Android 上仍是实验性的，也没有内置的 Java 互操作，可以选它，也可以选 .NET for Android 的运行时。
- Android 用 Vulkan 还是 OpenGL ES。
