# Cis

纯 C# 实现的 native GUI 框架，基于 .NET 10。

## 愿景与已定下的方向

做一个用 C# 就能写出原生应用的跨平台 GUI 框架，目标是 Tauri 那样一套代码在所有平台运行。

- **优先级**：性能和稳定性优先。每个架构决策都要先过这两关：会不会拖慢帧、会不会引入崩溃或未定义行为。
- **渲染**：自绘 + GPU，不包装系统控件，同一份应用在各平台上外观和行为一致。布局、绘制、文字排版都由框架自己完成，通过 P/Invoke 调系统 GPU API（macOS 用 Metal）。
- **依赖**：不依赖 Skia、HarfBuzz、FreeType 之类的原生第三方库。路径光栅化、OpenType 解析、整形、排版从一开始就用纯 C# 实现，不拿系统排版引擎过渡。系统框架（AppKit、Metal、CoreText 字体发现）可以调用。
- **平台**：一套应用代码跑在所有目标平台上，分三个大阶段推进：先 macOS，再 Linux 和 Windows，最后移动端（iOS、Android）。平台层从一开始就抽象好；移动端现在不做，但抽象不能堵死它。
- **API 风格**：保留模式控件树 + 声明式 C#（类似 SwiftUI 的流式写法），不用 XAML。状态用细粒度 signal（`Cis.Reactive`）驱动，不做虚拟树 diff。
- **AOT**：库项目开启 `IsAotCompatible` 和 `IsTrimmable`，AOT/裁剪分析器的警告会让构建失败。

路线图见 `docs/ROADMAP.md`。

## 常用命令

```sh
dotnet build Cis.slnx                                       # 警告即错误，代码风格也在构建时检查
dotnet test Cis.slnx                                        # xUnit v3，跑在 Microsoft.Testing.Platform 上（见 global.json）
dotnet test tests/Cis.Core.Tests
dotnet format Cis.slnx --severity warn                      # 自动修复代码风格
dotnet format Cis.slnx --verify-no-changes --severity warn  # 只检查不修改，CI 跑的就是这条
CIS_UPDATE_SNAPSHOTS=1 dotnet test tests/Cis.Rendering.Software.Tests  # 接受新的快照基准图
```

各渲染器共用的参考场景和基准图在 `tests/Cis.Testing`（`ReferenceScenes`、`Snapshots/`），基准图由 CPU 参考渲染器写出；Metal 测试按每个场景测得的误差（平坦区域和边缘分开）与同一批基准图比较，永远不改写它们。其余测试自己的快照放在测试源文件旁的 `Snapshots/` 目录。不匹配时会写出 `*.actual.png` 和 `*.diff.png`，这两种文件已加入 gitignore。更新基准图后要逐张打开查看，确认画面正确再提交：基准图只能防回归，不能证明画面本身是对的。

没有 Metal 设备时 Metal 测试会跳过。设置 `CIS_REQUIRE_METAL=1` 让它们改为失败，本机验收时要设上，免得跳过的测试被当成通过。

构建产物统一输出到 `artifacts/`（`UseArtifactsOutput`），已加入 gitignore。

## 架构

### 项目与职责

```
Cis.Core            几何、Color、reactive（Signal/Computed/Effect/Owner）、Dispatcher
Cis.Graphics        Scene 显示列表、DrawingContext、Path/Stroker、覆盖率光栅化器、MaskAtlas
Cis.Text            OpenType 解析、字形轮廓、排版（尚未实现）
Cis.Platform        平台抽象：窗口、输入、剪贴板、字体发现
Cis.Interop.ObjC    ObjC runtime 互操作（internal，只对 Apple 后端可见）
Cis.Rendering.Software CPU 参考渲染器：测试基准、GPU 不可用时的兜底、Headless 的渲染器
Cis.Rendering.Metal Metal 渲染器
Cis.Platform.MacOS  AppKit 后端
Cis.Platform.Headless 无窗口后端：内存中的视图，由调用方手动出帧、注入输入，供测试和工具使用
Cis.UI              控件树、布局、输入路由、控件
Cis.Desktop         入口，按操作系统选择后端
src/Cis             打包项目，不含代码，把各库装进 nuget 包 Cis
samples/Cis.Gallery 示例
tests/Cis.Testing   测试支持库（不含测试）：快照比较、PNG 编解码、测试字体
tests/*             各库对应的测试项目
```

### 依赖方向

依赖只能自上而下。下面列出库项目之间现有的引用（不含打包项目 `src/Cis`、示例和测试），新增引用不得打破这个方向：

```
平台无关
  Cis.Core               （无依赖）
  Cis.Graphics           → Core
  Cis.Text               → Graphics
  Cis.Platform           → Graphics
  Cis.UI                 → Platform

渲染器与平台后端
  Cis.Interop.ObjC       （无依赖）
  Cis.Rendering.Software → Graphics（纯 C#，各平台通用）
  Cis.Rendering.Metal    → Graphics, Interop.ObjC
  Cis.Platform.MacOS     → Platform, Interop.ObjC, Rendering.Metal
  Cis.Platform.Headless  → Platform, Rendering.Software

入口
  Cis.Desktop            → UI, Platform.MacOS（以后加上其他平台后端）
```

### 规则

- **平台无关的项目**（Core、Graphics、Text、Platform、UI）**不得**引用任何平台项目（`Cis.Platform.*`、`Cis.Rendering.*`、`Cis.Interop.*`）。只有 `Cis.Desktop` 知道具体后端。
- **UI 只通过 `Cis.Platform` 接触平台**，不直接引用渲染器或某个后端。
- **跨层能力用接口衔接**：接口定义在下层，实现放在上层或平台项目里，下层不知道实现的存在。现有的例子：
  - `IRenderer`（Graphics）是 Scene 与 GPU 后端之间的接口，由 Metal 渲染器实现。
  - `IGlyphTypeface`（Graphics）是绘制与字体之间的接口，将由 Text 实现。
- **平台代码放在各自的项目里**，在 `Properties/AssemblyInfo.cs` 标 `[assembly: SupportedOSPlatform("...")]`，由 CA1416 在编译期守住边界。
- **互操作层是实现细节**：`Cis.Interop.ObjC` 全部是 `internal`，只通过 `InternalsVisibleTo` 开放给 Apple 后端及其测试，不进入公共 API。
- **框架代码不用反射**：后端选择是普通的条件代码，测试访问 internal 用 `InternalsVisibleTo`。这样能 AOT、能裁剪，行为在编译期就确定。
- **渲染热路径不做逐帧、逐操作的堆分配**：一帧的 Scene 是值类型 `SceneOp` 的扁平数组。新增的显示列表、布局、输入路径也照这个标准，需要的缓冲区复用，不在每帧重新分配。
- **新增的库要发布时**，在 `src/Cis/Cis.csproj` 里加一条 `PrivateAssets="all"` 的 ProjectReference（见“发布”）。

## 代码规范

规则以 `.editorconfig` 为准，这里只列要点。违反规则时 `dotnet build` 直接失败；少数构建器报告不了的规则（`this.`、`Int32`），由 CI 里的 `dotnet format --verify-no-changes` 检查。提交前跑一遍 `dotnet format Cis.slnx --severity warn`，能自动修的都会修好。

- **能用 `var` 就用 `var`**，包括内置类型和 `for` 循环变量。字段和参数的类型写明时，`new` 用目标类型推断：`private readonly List<int> _items = new();`。
- **命名**：
  - 类型、方法、属性、事件、常量：`PascalCase`。接口加 `I` 前缀，类型参数加 `T` 前缀。
  - 私有实例字段 `_camelCase`，私有静态字段 `s_camelCase`。
  - 参数和局部变量：`camelCase`。
  - 测试方法用下划线连接的句子：`Rect_contains_is_half_open`。
  - P/Invoke 原始绑定保留 C 符号名（`objc_getClass`）。
- **命名空间**：用 file-scoped 写法。按概念分组，不按文件夹：`Cis.Core/Geometry` 是 `namespace Cis`，`Cis.Graphics/Scene` 是 `namespace Cis.Graphics`。
- **using**：放在命名空间外，`System` 排在最前，不留无用的 using。
- **成员访问**：不写 `this.`；用 `int`、`string`，不用 `Int32`、`String`；每个成员都写访问修饰符，顺序为 `public private protected internal static ... readonly`；从不重新赋值的字段标 `readonly`。
- **大括号**：语句能写在一行时可以省略，比如 `if (x) return;`。一旦跨多行，必须加大括号。
- **不留无用代码**：未使用的私有成员、非公开方法的未使用参数、赋值后从未读取的值都会报错。确实要丢弃的值写成 `_ = ...`。
- **需要判断的风格不强制**：表达式体成员、主构造函数、集合表达式、switch 表达式在 `.editorconfig` 里是 `suggestion`，按可读性自行决定。
- **语言**：代码、注释、XML 文档注释和提交信息都用英文。
- **代码即文档**：契约、不变量和设计取舍写在代码旁边的 XML 文档注释和测试里，不另写设计文档。Markdown 文档要克制，只保留 README、`docs/ROADMAP.md` 和本文件。公共 API 鼓励写 XML 文档注释，但暂不强制（CS1591 关闭）。
- **关闭规则**：分析器级别是 `latest-recommended`。遇到警告时优先修代码；确需关闭某条规则，就写进 `.editorconfig` 并附上理由，不要预先批量关闭。

## 约定

- 包版本集中写在 `Directory.Packages.props`，公共构建属性写在 `Directory.Build.props`。
- 依赖项目自身属性的条件（如 `IsCisLibrary`、`IsPackable`）必须写在 `Directory.Build.targets`。`Directory.Build.props` 在项目正文之前求值，那里的条件永远读不到项目里设置的值。
- 测试项目通过 `InternalsVisibleTo` 访问 internal 成员，不要用反射。
- 颜色 API 使用 sRGB 直通 alpha（straight alpha），进入 GPU 时才转成预乘 alpha（premultiplied）。目标像素格式为 BGRA8Unorm。
- 坐标单位是逻辑点（logical units），y 轴向下，乘以 scale 得到设备像素。
- ObjC 互操作的要点：`objc_msgSend` 必须按确切原型转成函数指针调用（arm64 上它不是 variadic）；`BOOL` 用 `byte` 传递；`[UnmanagedCallersOnly]` 回调里要 try/catch，异常不能跨越原生边界。
- 提交按逻辑拆分，一个提交只做一件事。

## 发布

- 版本号统一在 `Directory.Build.props` 的 `<Version>` 中设置。项目默认不打包（`IsPackable=false`）。
- nuget.org 上只发布一个包 `Cis`（`src/Cis`）。各个库在仓库里仍是独立的程序集，打包时一起放进 `Cis` 包的 `lib/` 目录。原因是 `Cis.Core`、`Cis.Graphics` 这些 ID 已被别人（已删除的旧包）占用，推送会得到 409。以后新增要发布的库，就在 `src/Cis/Cis.csproj` 里加一条 `PrivateAssets="all"` 的 ProjectReference。
- PDB 嵌入在 DLL 中（`DebugType=embedded`），不生成 snupkg，Source Link 照常可用。
- `dotnet pack Cis.slnx -c Release` 会把包输出到 `artifacts/package/release/`。
- 正式发布走 `.github/workflows/publish.yml`：推送形如 `v0.0.1-preview.1` 的 tag 后，CI 会构建、测试、打包，再推送到 nuget.org。tag 必须和 `<Version>` 一致，否则 workflow 直接失败。
- 鉴权使用 nuget.org Trusted Publishing：GitHub OIDC token 换取 1 小时有效的临时 key，仓库里不存任何 API key。nuget.org 上的 policy 限定为 `ahpxex/Cis` 仓库、`publish.yml`、`nuget` 环境；用户名放在仓库变量 `NUGET_USER` 里。
- 仓库：https://github.com/ahpxex/Cis ，协议 MIT。

## 当前状态

已完成并有测试覆盖：

- **Cis.Core**：几何类型、Color、reactive 系统、Dispatcher。
- **Cis.Graphics**：DrawingContext、保留的 DisplayList 与每帧复用的 Scene、组透明度、`IRenderer` 契约、Path、Flattener、Stroker、Outlines、CoverageRasterizer 与流式的 RasterizerSink、MaskAtlas/MaskCache、LruCache。
- **Cis.Platform**：平台接口（`IApplication`、`IPlatform`、`IPlatformView`、`IViewHandler`、`PointerEvent`），契约由 Headless 后端的测试验证。
- **Cis.Interop.ObjC**：msgSend 各类原型、运行时建类、NSString、CFRunLoop source、block。
- **Cis.Rendering.Software**：实现全部 `SceneOp`，每类操作都有快照测试；只重绘 damage 与整帧重绘逐字节一致；稳定状态下每帧零分配。
- **Cis.Rendering.Metal**：实现全部 `SceneOp`（实例化的统一着色器，图层按嵌套层级打包进共享页面），离屏渲染与读回，跳过的帧的 damage 并入下一帧，设备丢失后可重建；参考快照在误差范围内通过，只重绘 damage 与整帧重绘逐字节一致，稳定状态下零托管分配、显存不增长，帧时间基线记录在 `FrameTests`。
- **Cis.Platform.Headless**：实现平台接口，能驱动完整的出帧流程。

尚未开始或只是空项目：Text、macOS 后端、UI、Gallery。

路线图进度：1.1、1.2、1.3 已完成，下一步是 1.4。

计划的验证方式：Gallery 加一个 `--smoke` 参数，渲染若干帧后自动退出。不要在前台运行会阻塞的 `[NSApp run]`。
