# Cis

纯 C# 实现的 native GUI 框架，基于 .NET 10。

## 愿景

做一个用 C# 就能写出原生桌面应用的跨平台 GUI 框架：

- **自己画，不包装系统控件**：布局、绘制、文字排版全部由框架完成，通过 GPU 输出，各平台外观和行为一致。
- **除操作系统 API 外，不依赖任何原生库**：不用 Skia、HarfBuzz、FreeType。路径光栅化、OpenType 解析、排版都用 C# 实现，只通过 P/Invoke 调用系统框架。这样分发时只有 .NET 程序集，没有要随平台编译的原生二进制。
- **声明式 C# 写 UI**：类似 SwiftUI 的流式写法，状态由细粒度 signal 驱动，不用 XAML，也不做虚拟树 diff。
- **可以 NativeAOT 发布**：库项目开启 `IsAotCompatible`/`IsTrimmable`，整个框架不依赖反射。

路线图（与 README 一致）：Metal 渲染器 → 纯 C# 的 OpenType 解析、整形与排版 → macOS（AppKit）后端，含 IME 输入 → UI 层（布局、输入路由、焦点、主题、控件）→ Windows/Linux 后端。

## 已定下的方向

- **渲染**：自绘 + GPU。布局、绘制、文字排版都由框架自己完成，通过 P/Invoke 调系统 GPU API（macOS 用 Metal）。不依赖 Skia、HarfBuzz、FreeType 之类的原生第三方库。系统框架（AppKit、Metal、CoreText 字体发现）可以调用。
- **平台**：先做 macOS，平台层从一开始就抽象好，之后再加 Windows/Linux 后端。
- **API 风格**：保留模式控件树 + 声明式 C#（类似 SwiftUI 的流式写法），不用 XAML。状态用细粒度 signal（`Cis.Reactive`）驱动，不做虚拟树 diff。

## 常用命令

```sh
dotnet build Cis.slnx                                       # 警告即错误，代码风格也在构建时检查
dotnet test Cis.slnx                                        # xUnit v3，跑在 Microsoft.Testing.Platform 上（见 global.json）
dotnet test tests/Cis.Core.Tests
dotnet format Cis.slnx --severity warn                      # 自动修复代码风格
dotnet format Cis.slnx --verify-no-changes --severity warn  # 只检查不修改，CI 跑的就是这条
```

构建产物统一输出到 `artifacts/`（`UseArtifactsOutput`），已加入 gitignore。

## 架构

### 项目与职责

```
Cis.Core            几何、Color、reactive（Signal/Computed/Effect/Owner）、Dispatcher
Cis.Graphics        Scene 显示列表、DrawingContext、Path/Stroker、覆盖率光栅化器、MaskAtlas
Cis.Text            OpenType 解析、字形轮廓、排版（尚未实现）
Cis.Platform        平台抽象：窗口、输入、剪贴板、字体发现
Cis.Interop.ObjC    ObjC runtime 互操作（internal，只对 Apple 后端可见）
Cis.Rendering.Metal Metal 渲染器
Cis.Platform.MacOS  AppKit 后端
Cis.Platform.Headless 无窗口后端，供测试使用
Cis.UI              控件树、布局、输入路由、控件
Cis.Desktop         入口，按操作系统选择后端
src/Cis             打包项目，不含代码，把各库装进 nuget 包 Cis
samples/Cis.Gallery 示例
tests/*             各库对应的测试项目
```

### 依赖方向

依赖只能自上而下。下面是现有的全部 `ProjectReference`，新增引用不得打破这个方向：

```
平台无关
  Cis.Core               （无依赖）
  Cis.Graphics           → Core
  Cis.Text               → Graphics
  Cis.Platform           → Graphics, Text
  Cis.UI                 → Platform

平台相关
  Cis.Interop.ObjC       （无依赖）
  Cis.Rendering.Metal    → Graphics, Text, Interop.ObjC
  Cis.Platform.MacOS     → Platform, Interop.ObjC, Rendering.Metal
  Cis.Platform.Headless  → Platform

入口
  Cis.Desktop            → UI, Platform.MacOS（以后加上其他平台后端）
```

### 规则

- **平台无关的项目**（Core、Graphics、Text、Platform、UI）**不得**引用任何平台项目（`Cis.Platform.*`、`Cis.Rendering.*`、`Cis.Interop.*`）。只有 `Cis.Desktop` 知道具体后端。
- **UI 只通过 `Cis.Platform` 接触平台**，不直接引用渲染器或某个后端。
- **层与层之间用接口衔接，而不是互相引用实现**：
  - `IRenderer`（定义在 Graphics）是 Scene 与 GPU 后端之间的接口。Graphics 不知道 Metal 的存在。
  - `IGlyphTypeface`（定义在 Graphics）是绘制与字体之间的接口，由 Text 实现。Graphics 不知道 OpenType 的存在。
  - 新增一个跨层能力时，按同样的方式处理：接口放在下层，实现放在上层或平台项目里。
- **平台代码放在各自的项目里**，在 `Properties/AssemblyInfo.cs` 标 `[assembly: SupportedOSPlatform("...")]`，由 CA1416 在编译期守住边界。
- **互操作层是实现细节**：`Cis.Interop.ObjC` 全部是 `internal`，只通过 `InternalsVisibleTo` 开放给 Apple 后端及其测试，不进入公共 API。
- **不用反射**：后端选择是普通的条件代码，测试访问 internal 也用 `InternalsVisibleTo`。库项目开启了 `IsAotCompatible` 和 `IsTrimmable`，相应的分析器报警即构建失败。
- **渲染热路径不做逐操作分配**：一帧的 Scene 是值类型 `SceneOp` 的扁平数组。扩展显示列表时保持这个形态。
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
- **语言**：代码、注释、XML 文档和提交信息都用英文。公共 API 鼓励写 XML 文档注释，但暂不强制（CS1591 关闭）。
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
- **Cis.Graphics**：Scene/DrawingContext、Path、Flattener、Stroker、CoverageRasterizer、MaskAtlas/MaskCache。

已完成但尚无测试：

- **Cis.Interop.ObjC**：msgSend 原型、运行时建类、NSString、CFRunLoop source、block。测试计划放进 `tests/Cis.Rendering.Metal.Tests`（`InternalsVisibleTo` 已开放，项目目前为空）。

尚未开始或只是空项目：Metal 渲染器（目前只有 `MetalNative.cs` 里的结构体和枚举）、Text、Platform、macOS 后端、Headless、UI、Gallery。

计划的验证方式：Metal 离屏渲染后读回成 PNG 做快照；Gallery 加一个 `--smoke` 参数，渲染若干帧后自动退出。不要在前台运行会阻塞的 `[NSApp run]`。
