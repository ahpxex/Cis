# Cis 路线图

三个大阶段：**macOS → Linux 与 Windows → 移动端（iOS、Android）**。

每个小阶段都有退出条件。框架以性能和稳定性优先，所以“做完”必须能被测试、快照或冒烟运行验证。

已完成的基础：`Cis.Core`（几何、颜色、reactive、Dispatcher）、`Cis.Graphics`（Scene、路径、描边、覆盖率光栅化、mask atlas、彩色字形合成）、`Cis.Text`（OpenType 读取、彩色字形、整形与排版）、`Cis.Interop.ObjC`、CPU 参考渲染器、Headless 后端、Metal 渲染器和 macOS 后端（含系统字体发现）、`Cis.UI`（控件树、布局、输入路由、基础控件），都有测试覆盖。

## 阶段一：macOS

### 1.1 渲染与平台契约（已完成）

在写渲染器之前，先把会影响接口形状的问题定下来，直接写进接口、XML 文档注释和测试：

- **帧模型**：每个控件缓存自己的绘制片段，只重录变化的部分；跟踪脏区域，只重绘变化的屏幕区域。
- **图层合成**：组透明度和效果需要离屏图层，渲染器的多遍绘制结构要从一开始就支持。
- **线程模型**：确定是否使用独立的渲染线程，以及 Scene、Bitmap、GlyphRun 的跨线程规则。
- **失败契约**：GPU 设备丢失和没有 GPU 时如何处理，比如重建资源或者退回 CPU 渲染。
- **大路径**：超出 atlas 页面的路径要有缓存策略。
- **平台抽象要为以后留余地**：不能假设只有鼠标（指针事件统一鼠标、触摸、笔），不能假设一定有多窗口，不能假设进程常驻（要支持挂起和恢复）。还要预留安全区和软键盘的布局余量。
- **修正依赖图**：`Cis.Platform` 和 `Cis.Rendering.Metal` 去掉对 `Cis.Text` 的无用引用。

**退出条件**：`IRenderer`、`Scene` 和平台接口按上述决定改完，契约写在 XML 文档注释里；构建通过，现有测试全部通过。

### 1.2 测试基础设施（已完成）

- 补上 ObjC 互操作测试：msgSend 原型、运行时建类、block、CFRunLoop source、NSString。
- 实现 `Cis.Platform.Headless` 后端。
- 实现 CPU 参考渲染器 `Cis.Rendering.Software`：基于 `CoverageRasterizer` 实现 `IRenderer`，输出到自己持有的 BGRA 图像。它既是测试基准，也是 GPU 不可用时的兜底。它只重绘 damage 区域，以此验证 damage 契约。它总是呈现，不会跳过帧，所以“跳过的帧要补画”留到 1.3 在 Metal 上验证。
- 快照测试工具：渲染结果与 PNG 基准图比较，误差可设定。

**退出条件**：互操作测试覆盖上面列出的每一项；每种 `SceneOp` 在 CPU 渲染器上都有快照测试并通过；只重绘 damage 的结果与整帧重绘逐像素一致；Headless 后端实现 `IPlatform` 和 `IPlatformView`，能驱动完整的出帧流程。

### 1.3 Metal 渲染器（已完成）

- 离屏渲染与读回，实现全部 `SceneOp`。
- mask atlas 上传、离屏图层，以及设备和资源的生命周期。
- 拿不到 drawable 时返回 `Skipped`，把跳过的帧的 damage 并入下一帧。
- 呈现到窗口（`CAMetalLayer`）的部分留到 1.4：渲染器通过内部的 presenter 接口拿 drawable，1.3 用测试替身验证了跳过和补画。

**退出条件**：1.2 的整套快照在 Metal 上通过，与 CPU 参考的结果在误差范围内一致；记录典型场景的帧时间基线；长时间运行后内存不增长。

### 1.4 macOS 平台后端（已实现，CI 运行与手动检查待验证）

- NSApplication 和 NSWindow，绘制目标用 `CAMetalLayer`。
- 独立的渲染线程，按显示器刷新节奏出帧；`Dispatcher` 接入 CFRunLoop。
- 鼠标、触控板、滚轮、键盘事件；缩放比例变化；剪贴板；调整窗口大小。

**退出条件**：`Cis.Gallery --smoke` 能开窗、渲染若干帧后以 0 退出，并在 CI 的 macOS 机器上运行；手动检查调整窗口大小时没有空白帧和闪烁。

本机验收：冒烟运行在 Metal 和 CPU 渲染器上都通过，期间两次以程序改变窗口大小，走同步出帧的路径；冒烟运行同时在 `NSZombieEnabled` 下通过，没有过度释放。`Cis.Platform.MacOS.WindowTests` 在真实窗口里通过 AppKit 自己的分发送入合成事件，端到端检查键盘（物理键、逻辑键、修饰键）、鼠标、滚轮、live resize 时每帧同步出帧且不卡顿，以及在事件处理中关闭窗口；它由 `dotnet test` 启动。CI 步骤已加上，要等推送后才能确认 CI 机器能开窗（没有 Metal 时会用 CPU 渲染器）。

只能手动检查的项目：拖动窗口边缘改变大小时没有空白帧、闪烁和拉伸；非美式键盘布局（如法语 AZERTY）下逻辑键正确；触控板滚动的惯性和捏合缩放；Cmd+Q 和关闭最后一个窗口都能正常退出；注销或关机时应用正常退出，拒绝关闭时会取消注销；窗口被完全遮住或最小化后再恢复，动画能马上继续。最后这一项要重点看：后台应用的窗口实测最小化约 7 秒后才收到被遮挡的通知，恢复后约 8 到 10 秒才收到可见的通知，这段时间帧是暂停的；前台应用是否也这样还没有确认。

### 1.5 字体（已完成）

- 纯 C# 解析 OpenType：cmap、glyf、CFF/CFF2、hmtx、可变字体。
- 实现 `IGlyphTypeface`，字形通过 `MaskCache` 渲染。
- 彩色字形：COLR/CPAL 和 sbix，需要相应扩展 `IGlyphTypeface`。
- 通过 CoreText 发现系统字体。

**退出条件**：拉丁字母、中日韩文字和 emoji 的字形渲染有快照测试并通过；用损坏和随机变异的字体文件做模糊测试，解析器只会报错、绝不会崩溃。

验收：拉丁、中日韩文字和彩色 emoji 的参考场景在 CPU 和 Metal 渲染器上通过；轮廓与度量对照 fontTools 生成的参考数据，COLR 对照浏览器的画面，sbix 对照 CoreText 的画面；模糊测试每个字体跑 5000 个变异体无失败。系统列出的字体面除只有嵌入位图的字体（按设计拒绝）外都能读，按名字找到的面与 CoreText 报告的命名实例轴值一致。

与参照实现的已知差异（都按规范或浏览器的做法处理）：COLR 按规范在线性光下混合，浏览器在 sRGB 下混合，渐变和半透明叠加处颜色略有不同；彩色字形随画刷透明度一起变淡（同 Chrome），CoreText 对半透明填充不变淡；Chrome 会把 Apple emoji 下移约 0.125 em，并且不画没有轮廓的 sbix 字形，这里都按规范画。

### 1.6 整形与排版（已完成）

- 纯 C# 实现：GSUB/GPOS 整形、按文字分段、双向文本（UAX #9）、字素切分（UAX #29）、断行（UAX #14）、字体回退、段落排版。
- 支持的文字先做拉丁字母和中日韩文字，再做阿拉伯文和希伯来文（覆盖双向文本），其余复杂文字随后补上。
- Unicode 字符属性表由生成脚本从 UCD 生成（版本与一致性测试数据一致），连同 Unicode 许可证一起提交。
- AAT 整形（`morx`、`kerx`、`kern`、`trak`）：macOS 的系统字体里有约两百个面只有 AAT 表没有 GSUB/GPOS（如 Helvetica、Times、Geeza Pro、Thonburi），Apple Color Emoji 的肤色、旗帜和 ZWJ 序列也只在 `morx` 里，不支持就无法正确显示这些字体和 emoji 序列。
- 字体匹配：按家族、字重、宽度、样式选出字体面和轴值，自动设置光学尺寸（`opsz`）。排版通过可注入的字体来源接口取字体，测试用测试字体实现它，应用用平台的系统字体实现它；回退列表也来自这个接口（macOS 上取 CoreText 的默认回退序列）。
- 排版结果保留字形到文本的 cluster 映射和双向层级，供 1.8 的光标和选区使用；整形用复用的缓冲区，稳定状态下排版不做堆分配。

**退出条件**：Unicode 官方的一致性测试数据（BidiCharacterTest、GraphemeBreakTest、LineBreakTest）全部通过；整形结果与参考数据一致（参考数据以测试文件形式存放，不引入原生库）；排版有快照测试。

验收：字符属性表按 Unicode 18 生成，BidiTest、BidiCharacterTest、GraphemeBreakTest、LineBreakTest 全部通过。整形从 HarfBuzz 移植（GSUB/GPOS/GDEF、feature variations、`kern`、`kerx`/`ankr`、`morx`/`mort`、`trak`，默认、阿拉伯文与叙利亚文、希伯来文、韩文整形器），提交的参考数据由 hb-shape 14.6.0 生成，逐字形比对 id、cluster、advance、偏移和 unsafe-to-break 标志；另用一个由特性文件编译的合成字体覆盖每种 lookup 类型和格式。本机还对照了 HarfBuzz 自带的 in-house 测试字体和系统字体（AAT 字体、Hiragino 的 `kerx`、阿拉伯文字体）：已移植整形器的文字全部一致。整形用变异字体做模糊测试，只会停在长度上限、不会抛出意外异常。字体匹配按 CSS 的规则选面并按字号设置 `opsz`；`FontLibrary` 通过可注入的 `IFontSource` 取字体，测试用测试字体，应用用系统字体（macOS 上是 CoreText 的默认回退序列），按字素簇沿回退链选面；BCP 47 语言标签按 HarfBuzz 的方式映射到 OpenType 语言系统。`TextLayout` 按段落、双向层级、文字、样式和字体分段，整形后按 UAX #14 断行（在不能安全断开的位置重新整形），逐行按 L1/L2 排序，支持对齐、制表符和悬挂的行尾空白，保留字形到文本的 cluster 映射和双向层级；有快照测试，随机文本的排版与每个 run 都重新整形的结果逐簇比对，断行时间与文本长度成正比，稳定状态下重新排版和绘制都不分配。

与参照实现的已知差异和尚未覆盖的部分：其余复杂文字（印度系文字、USE、高棉文、缅甸文、泰文和老挝文）的整形器还没有移植，现在由占位整形器按默认方式处理，能显示但不重排字形（排在 1.9 移植），HarfBuzz in-house 测试里不一致的 664 条全部属于这些文字。不合成粗体和斜体。GSUB 或 GPOS 部分损坏时 HarfBuzz 丢弃整张表，这里只跳过损坏的 lookup。macOS 上 AppKit 实际使用的界面回退字体（如 `.SFArabic`、`.PingFangUITextSC`）属于没有对应文件的虚拟字体，这里用 CoreText 默认回退序列里有文件的字体（如 PingFang SC），个别字符的回退字体会和 AppKit 不同。断行位置不变（以及只改对齐）时重新绘制沿用原来的 `GlyphRun`，不分配；断行位置变了的 run 要新建 `GlyphRun`，因为它不可变，渲染线程可能还持有上一帧的那个，所以拖动改变窗口大小、某行的断点移动时那一帧会分配，要回收它们得知道 Scene 何时被渲染线程用完，这一点在 1.7 由 `Recycler` 解决，这类帧现在也不分配。

### 1.7 UI 核心（已完成）

- 基于 signal 的控件树、布局系统、命中测试与输入路由、焦点与键盘导航、主题。
- 基础控件：Text、Button、Stack/Grid、ScrollView、虚拟化列表。
- 显示列表里 `GlyphRun` 等不可变资源的回收：按 Scene 被渲染线程用完的时机复用，使排版变化（如拖动改变窗口大小时断点移动）的帧也不分配。

**退出条件**：控件测试在 Headless 后端上运行；Gallery 演示每个控件；一万项列表滚动时达到设定的帧时间预算。

验收：控件树由 signal 驱动失效（读到什么就只在它变化时重新测量、排版或重绘），元素落在设备像素上，每个元素保留自己的显示列表，只重录变化的元素。布局有 Box、StackPanel、Grid（固定、按内容、按权重分配剩余），控件有 Label、Button、ScrollView（滚轮、触控板、拖动滚动条、焦点移入时滚到可见）和 VirtualList（只创建可见的行，滚动时复用）；主题可设在窗口或任意元素上，作用于其子树；命中测试、指针捕获、焦点与 Tab 键盘导航。控件测试全部跑在 Headless 后端上，每一帧都把只重绘 damage 的结果与整帧重绘逐字节比较，并检查渲染线程可能还在读的 Scene 没有被改动；随机改动控件树的模糊测试另在 Metal 上做同样的 damage 比较。`Recycler` 在 Scene 被渲染线程用完后复用显示列表和 `GlyphRun`，跨窗口也安全（变异测试确认每条不变量都被测试守住）：稳定状态下整帧零分配，包括拖动改变窗口大小时断点移动、长列表快速滚动时行换上新文字。帧时间预算：一万项带文字的列表滚动（三分之一的帧一次滚过一屏），UI 线程每帧的工作（布局、行重新绑定、合成 Scene，不含渲染）中位数在 2 毫秒以内、95 百分位在 6 毫秒以内，本机实测约 0.07 毫秒和 1.4 毫秒。Gallery 改为用控件搭建，演示每个控件和深浅主题切换；冒烟运行每帧滚动一万项列表，列表没滚动或创建的行多于窗口能放下的就以 5 退出。`Cis.Gallery.Tests` 在 Headless 后端上把整个冒烟运行（改变窗口大小再改回、滚动、关闭窗口）走一遍，每帧检查 damage 和 Scene 寿命，并检查 Gallery 页面稳定状态下滚动列表、播放动画都零分配，不需要真实窗口。

只能手动检查的项目：解锁、亮屏时跑 Gallery 冒烟运行和 macOS 窗口端到端测试（本机验收时屏幕锁着，两者都按设计以 4 退出）；在真实窗口里用鼠标、触控板和键盘操作 Gallery 的各个控件。

### 1.8 文本输入与无障碍

- 文本编辑：光标、选区、撤销；TextBox 控件。
- IME：在 `Cis.Platform` 定义跨平台的文本输入接口（组合文本、提交、候选框定位，能对应 macOS、Windows TSF、Wayland 和 Android 的模型），macOS 通过 `NSTextInputClient` 实现，支持中文、日文输入法。
- 无障碍：在 `Cis.Platform` 定义语义树接口（角色、名称、值、边界、动作），由 UI 的控件树提供，macOS 对接 NSAccessibility。

**退出条件**：拼音输入法在 TextBox 里能正常输入（按手动检查清单）；VoiceOver 能朗读并操作 Gallery 里的控件。

### 1.9 加固与发布

- 把性能基准加进 CI；做压力测试和长时间运行测试；完善崩溃处理。
- CPU 渲染器提速。它目前逐像素做标量浮点运算，Gallery 的整窗场景在 2 倍缩放下约 190 毫秒一帧，作为没有 GPU 时的兜底太慢。实测（900×620，2 倍）：整窗纯色填充约 22 毫秒（约 10 纳秒每像素）；一个模糊半径 18 的阴影约 58 毫秒，模糊开销随半径线性增长；带圆角裁剪的透明度图层面板约 45 毫秒。另外 `SoftwareSurface` 每帧把整张图复制进新的 CGImage。约束：它的输出就是快照基准，Metal 的误差也按它测得，所以要么做输出不变的优化（缓存模糊后的阴影遮罩、纯色和不透明的快速路径，并对所有字节值穷举证明与 `Blend` 结果相同），要么重画基准并重新测量 Metal 的误差，二者择一。
- 用 NativeAOT 发布 Gallery。
- 移植其余复杂文字的整形器（1.6 里由占位整形器处理）：印度系文字（Indic）、USE、高棉文、缅甸文、泰文和老挝文，与 HarfBuzz in-house 测试数据中这些文字的用例一致。

**退出条件**：NativeAOT 发布的 Gallery 正常运行；各项基准都在预算内；本机对照 HarfBuzz in-house 测试字体的整形结果全部一致；发布 macOS 预览版。

## 阶段二：Linux 与 Windows

等阶段一结束后再细化：

- **2.1 第二套 GPU 后端与着色器策略**：确定 Windows 和 Linux 用哪种图形 API，以及在不依赖交叉编译库的前提下如何维护多套着色器。
- **2.2 Windows 后端**：Win32 窗口、按显示器的 DPI、通过 TSF 接入 IME、用 DirectWrite 发现字体、用 UI Automation 支持无障碍。
- **2.3 Linux 后端**：Wayland（以及是否支持 X11）、xkbcommon、IME、fontconfig、用 AT-SPI 支持无障碍。
- **2.4 三平台一致性**：三个平台都跑 CI 和快照测试；`Cis.Desktop` 按操作系统选择后端。

**待决定**：

- Windows 用 D3D11、D3D12 还是 Vulkan；Linux 用 Vulkan 还是 OpenGL。
- Linux 上哪些库算“系统库”（libwayland-client、xkbcommon、fontconfig、Vulkan loader）。
- 是否支持 X11。
- CI 机器没有 GPU 时，用什么跑渲染测试。

## 阶段三：移动端

- **3.1 iOS**：UIKit 宿主，复用 Metal 渲染器，NativeAOT（.NET 9 起正式支持 iOS）。
- **3.2 Android**：GPU 后端、宿主 Activity、JNI 互操作。
- **3.3 移动端交互**：触摸手势、软键盘、安全区、应用生命周期、单窗口。

**待决定**：

- Android 的运行时。NativeAOT 在 Android 上仍是实验性的，也没有内置的 Java 互操作，另一个选择是 .NET for Android 的运行时。
- Android 用 Vulkan 还是 OpenGL ES。
