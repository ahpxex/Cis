# Cis

纯 C# 实现的 native GUI 框架，基于 .NET 10。

## 已定下的方向

- **渲染**：自绘 + GPU。布局、绘制、文字排版都由框架自己完成，通过 P/Invoke 调系统 GPU API（macOS 用 Metal）。不依赖 Skia、HarfBuzz、FreeType 之类的原生第三方库。系统框架（AppKit、Metal、CoreText 字体发现）可以调用。
- **平台**：先做 macOS，平台层从一开始就抽象好，之后再加 Windows/Linux 后端。
- **API 风格**：保留模式控件树 + 声明式 C#（类似 SwiftUI 的流式写法），不用 XAML。状态用细粒度 signal（`Cis.Reactive`）驱动，不做虚拟树 diff。

## 常用命令

```sh
dotnet build Cis.slnx          # 警告即错误（TreatWarningsAsErrors）
dotnet test Cis.slnx           # xUnit v3，跑在 Microsoft.Testing.Platform 上（见 global.json）
dotnet test tests/Cis.Core.Tests
```

构建产物统一输出到 `artifacts/`（`UseArtifactsOutput`），已加入 gitignore。

## 项目结构与依赖方向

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
samples/Cis.Gallery 示例
tests/*             各库对应的测试项目
```

规则：

- `Cis.UI` 及以下的平台无关项目**不得**引用任何 macOS 项目，只有 `Cis.Desktop` 负责选择后端。
- macOS 项目在 `Properties/AssemblyInfo.cs` 里标了 `[assembly: SupportedOSPlatform("macos")]`，由 CA1416 在编译期守住这条边界。
- 后端选择不用反射。库项目开启了 `IsAotCompatible`。

## 约定

- 包版本集中写在 `Directory.Packages.props`，公共构建属性写在 `Directory.Build.props`。
- 依赖项目自身属性的条件（如 `IsCisLibrary`、`IsPackable`）必须写在 `Directory.Build.targets`。`Directory.Build.props` 在项目正文之前求值，那里的条件永远读不到项目里设置的值。
- 分析器级别是 `latest-recommended`。遇到警告时优先修代码；确需关闭某条规则，就写进 `.editorconfig` 并附上理由，不要预先批量关闭。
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
