# Cis

纯 C# 实现的 native GUI 框架，基于 .NET 10。

## 愿景与已定下的方向

做一个用 C# 就能写出原生应用的跨平台 GUI 框架，目标是 Tauri 那样一套代码在所有平台运行。

- **优先级**：性能和稳定性优先。每个架构决策都要先过这两关：会不会拖慢帧、会不会引入崩溃或未定义行为。
- **渲染**：自绘 + GPU，不包装系统控件，同一份应用在各平台上外观和行为一致。布局、绘制、文字排版都由框架自己完成，通过 P/Invoke 调系统 GPU API（macOS 用 Metal）。
- **依赖**：不依赖 Skia、HarfBuzz、FreeType 之类的原生第三方库。路径光栅化、OpenType 解析、整形、排版从一开始就用纯 C# 实现，不拿系统排版引擎过渡。系统框架（AppKit、Metal、CoreText 字体发现）可以调用。
- **平台**：一套应用代码跑在所有目标平台上，分三个大阶段推进：先 macOS，再 Linux 和 Windows，最后移动端（iOS、Android）。平台层从一开始就抽象好；移动端现在不做，但抽象不能堵死它。
- **API 风格**：保留模式控件树 + 声明式 C#，不用 XAML。控件是函数（`using static Cis.UI.Markup`），参数带名字，子元素写在 `content: () => { }` 里；组件是只跑一次的普通方法，应用不写控件类。状态用细粒度 signal（`Cis.Reactive`）驱动，像 Solid，不做虚拟树 diff。细节见路线图 1.10。
- **AOT**：库项目开启 `IsAotCompatible` 和 `IsTrimmable`，AOT/裁剪分析器的警告会让构建失败。

路线图见 `docs/ROADMAP.md`。

## 常用命令

```sh
dotnet build Cis.slnx                                       # 警告即错误，代码风格也在构建时检查
dotnet test Cis.slnx                                        # xUnit v3，跑在 Microsoft.Testing.Platform 上（见 global.json）
dotnet test tests/Cis.Core.Tests
dotnet format Cis.slnx --severity warn                      # 自动修复代码风格
dotnet format Cis.slnx --severity warn --include $(git diff --name-only --diff-filter=d HEAD -- '*.cs'; git ls-files --others --exclude-standard -- '*.cs')  # 只修改过和新加的 .cs 文件：约 7 秒，整个解决方案约 30 秒；提交前仍跑一遍下面的检查
dotnet format Cis.slnx --verify-no-changes --severity warn  # 只检查不修改，CI 跑的就是这条
CIS_UPDATE_SNAPSHOTS=1 dotnet test tests/Cis.Rendering.Software.Tests  # 接受新的快照基准图
dotnet artifacts/bin/Cis.SnapshotReview/debug/cis-snapshots.dll [过滤词 ...]  # 把相对 HEAD 改过的基准图和测试留下的 *.actual.png 排成改前、改后、差异三栏的总览图（artifacts/snapshot-review/），逐张看
dotnet artifacts/bin/Cis.Gallery/release/Cis.Gallery.dll --smoke  # 开窗渲染 184 帧（依次显示 49 页各 3 帧，再每帧滚动一万项列表 40 帧，中途改两次窗口大小）后退出，0 为通过
dotnet artifacts/bin/Cis.Gallery/release/Cis.Gallery.dll --soak   # 长时间运行：同一个 2400 帧的周期跑 20 遍（120 Hz 下约 7 分钟），检查内存有界，0 为通过；--soak 3 是 CI 的短版
CIS_FUZZ_SEEDS=3000 dotnet test tests/Cis.UI.Tests -c Release -- --filter-method '*Random_use*'  # 控件树模糊测试跑 3000 个种子（默认 12 个），CIS_FUZZ_SEED 重放一个，CIS_FUZZ_LOG=all 让失败时列出整次运行的日志（默认最后 60 行）
CIS_WAIT_SCALE=3 dotnet test Cis.slnx                       # 机器忙时把测试等待的真实时间上限（默认 10 秒，测试自己给的上限如 walk 的两分钟也一样）放宽到 3 倍，CI 的整个 job 都这样设（计时测试也要等，计时本身不受影响）
dotnet artifacts/bin/Cis.Automate/release/cis-automate.dll launch -- dotnet artifacts/bin/Cis.Gallery/release/Cis.Gallery.dll  # 在后台启动应用并打开自动操作，等它开出窗口（先退出了就打出日志末尾）；再 launch 同名的是重启
dotnet artifacts/bin/Cis.Automate/release/cis-automate.dll --app Cis.Gallery tree  # 操作开着自动操作的应用的真实窗口（stop --app Cis.Gallery 结束它，apps 列出），见“Agent 怎么验证界面”
dotnet artifacts/bin/Cis.Automate/release/cis-automate.dll launch --wait 300 -- dotnet watch run --project samples/Cis.Gallery --non-interactive  # 热更新：改了代码，窗口内容重建，状态、焦点、滚动位置保留，改不了的自动重启；Todo 加 `-- --sample`，Books 加 `-- --library <临时目录> --offline <绝对路径>/samples/Cis.Books/walk.epub`
dotnet artifacts/bin/Cis.Automate/release/cis-automate.dll --app Cis.Gallery events until=reload after=<windows 报的次数> timeout=60  # 存了改动后等热更新做完，再截图看
dotnet artifacts/bin/Cis.DevTools/release/Cis.DevTools.dll --target <应用的 socket 路径>  # DevTools：看开着自动操作的应用的元素树、详情、事件和帧；示例的开发构建里直接在窗口按 ⌥⌘I 弹出，不用手动启动；它自己也可以设 CIS_AUTOMATION 让 cis-automate 操作（walk 脚本在 tools/Cis.DevTools）
CIS_RENDERER=software dotnet artifacts/bin/Cis.Gallery/release/Cis.Gallery.dll  # 强制用 CPU 渲染器画窗口
dotnet artifacts/bin/Cis.Platform.MacOS.WindowTests/debug/Cis.Platform.MacOS.WindowTests.dll  # 单独跑 macOS 窗口端到端测试，0 为通过
dotnet test Cis.slnx -c Release                             # 渲染和帧时间预算只在优化构建里计时，Debug 下跳过
dotnet test Cis.slnx -c Release --max-parallel-test-modules 1 -- --filter-trait "Category=Timed" --ignore-exit-code 8  # 只跑计时测试，一次一个程序集（CI 这样跑）
dotnet publish samples/Cis.Gallery -c Release -r osx-arm64  # NativeAOT 发布 Gallery，可执行文件和签好的 Cis Gallery.app 在 artifacts/publish/Cis.Gallery/release_osx-arm64/
dotnet publish samples/Cis.Todo -c Release -r osx-arm64     # 同样发布待办列表示例（Cis Todo.app），Books、计数器、表单、设置也一样（Cis Books.app、Cis Counter.app、Cis Form.app、Cis Settings.app），DevTools 是 tools/Cis.DevTools（Cis DevTools.app）
CIS_BOOKS_CORPUS=<放 EPUB 的文件夹> dotnet test tests/Cis.Books.Tests  # 电子书示例的测试另外逐本打开本机的书（不进仓库）
dotnet run -c Release --project tools/Cis.Generators -- <生成器> <参数>  # 从 UCD 和 HarfBuzz 源码重新生成 *.g.cs 表，不带参数列出各生成器；只在升级 UCD 或 HarfBuzz 时跑。控件函数 `Markup.g.cs` 由 `markup-functions` 从它的列表生成，改了列表就跑它，`Cis.Generators.Tests` 检查提交的文件和生成的一致，不一致时说出第一处不同和这条命令
```

冒烟运行会开一个真实窗口，自带看门狗：窗口可见时 10 秒没有新帧就算卡住，以非零退出；窗口被遮住、最小化时按设计不出帧，不算卡住；窗口一直不可见 30 秒就以 4 退出，表示没法检查。冒烟和 soak 的窗口置顶（`Window.IsTopmost`），所以一边用电脑一边跑也不会被别的应用盖住；还会让它不可见的是锁屏、显示器休眠（本机 10 分钟无操作就熄屏，长时间运行时套一层 `caffeinate -d`）、切到别的桌面或全屏应用。用电脑时别把鼠标停在它上面、别点它：悬停和点击会改变它的状态，这时 soak 以 6 退出不能算数。列表没有滚动、或创建的行多于窗口能放下的，以 5 退出；有一页没显示过，或某页没做到它那部分（soak 里名字框没显示设的名字、绘图页的图形没动、变化的列表有一次改动没在标签或行里显示），以 8 退出。soak 运行与冒烟运行共用看门狗和这些退出码，按帧而不是按时间计周期；每个周期末尾（状态与上个周期末尾相同）回收垃圾后记录托管堆、常驻内存、线程数和窗口所用 GPU 设备的显存，前四分之一周期用于热身不检查，其余分成前后两半，任何一项的中位数增长超过容差就以 6 退出，每项的容差和依据写在 `SoakTest` 里。窗口端到端测试同样如此，但它的窗口不置顶，所以要在解锁、亮屏、窗口不被别的窗口整个盖住时跑：从终端启动的进程不能把自己调到前台，最大化的浏览器之类就会把它盖住，按设计以 4 退出。AppKit 只把按键送给活跃的应用，而 macOS 14 起用户在别的应用里（比如从终端启动测试）时应用请求激活会被拒绝，所以窗口测试里经 `NSApplication` 端到端送 Command+C 的那一项只在应用活跃时检查，否则输出 `NOT CHECKED:` 行，`dotnet test` 里这个测试报告为跳过而不是通过；它的各个环节（视图把按键当作快捷键先交给处理器、Edit 菜单的 Copy 发给第一响应者）不需要激活，每次都检查。看门狗只查卡死不查快慢，总时长由外面限制，本机跑时套一层 `timeout`。不要在前台直接运行会阻塞的 Gallery（不带 `--smoke`）：要看窗口就用 `cis-automate launch` 启动，`screenshot` 截它自己画的那一帧，看完 `stop`。

测试进程的主线程不跑事件循环，需要主线程的 AppKit 调用（建窗口、按键盘布局取字符）直接写进单元测试会死锁。这类检查写在 `tests/Cis.Platform.MacOS.WindowTests`：它是独立的程序，在自己的主线程上运行 `MacPlatform`，通过 `-[NSWindow sendEvent:]` 送入合成的 AppKit 事件，全部通过时以 0 退出。`Cis.Platform.MacOS.Tests` 里的 `WindowTests` 会启动它，所以 `dotnet test` 会开一个真实窗口，CI 的测试步骤也是。

各渲染器共用的参考场景和基准图在 `tests/Cis.Testing`（`ReferenceScenes`、`Snapshots/`），基准图由 CPU 参考渲染器写出；Metal 测试按每个场景测得的误差（平坦区域和边缘分开）与同一批基准图比较，永远不改写它们。其余测试自己的快照放在测试源文件旁的 `Snapshots/` 目录。不匹配时会写出 `*.actual.png` 和 `*.diff.png`，这两种文件已加入 gitignore。更新基准图后要逐张看过，确认画面正确再提交：基准图只能防回归，不能证明画面本身是对的。`cis-snapshots`（`tools/Cis.SnapshotReview`）把相对 `--against` 的版本（默认 HEAD）改过、新加、删掉的基准图，和失败的测试写出的 `*.actual.png`（与它比较的基准图对照）排成总览图：每张写明路径、尺寸、多少像素不同、最大差多少、在哪块区域，下面是改前、改后和标红的差异，改动只占一小块时再把那块的前后按整数倍放大；小图按整数倍放大、大图缩小，每张总览图边长不超过 2000 像素（看图工具不再缩小它，每个像素都看得到），文件和每张的摘要打印出来。用 Read 打开每张总览图看过，才算看过。

控件测试用 `tests/Cis.UI.Tests` 的 `UIHarness`：它在 Headless 后端上开窗，默认每帧都把只重绘 damage 的结果与整帧重绘比较，检查渲染线程可能还在读的 Scene 没被改动，并检查无障碍树的每个变化都通知了平台（第一帧后读一次树，之后只靠通知更新的镜像每帧与重新读取的树比较，`Frames()` 在窗口空闲后再比较一次，不请求帧的变化也要通知）。读树会让窗口建出无障碍节点，所以测分配的测试要关掉这些检查（`checkFrames: false`）。快照测试的窗口按内容定大小：`Window(..., sizeToContent: SizeToContent.WidthAndHeight)`（或 `Height`，`Window.SizeToContent`，在第一帧前量内容、加上安全区、按设备像素向上取整），需要固定宽度就给内容 `width:`，不手写窗口的大小，控件变高时不用逐个改数字。计时的测试放进 `Timed` 测试集合，它不和同一程序集里的其他测试并行；再标上 `[Trait("Category", "Timed")]`，CI 把它们从其余测试里排除，在单独一步里一次一个程序集地跑（各程序集默认并行，CI 机器核少，旁边的程序集会让计时量到的是等 CPU 的时间）；计时前先预热到 JIT 把要跑的方法都优化过（每帧只调一次的方法要调约 30 次才会优化），未优化的构建里跳过。

检查稳定状态下不分配的测试用 `Cis.Testing` 的 `Allocations.Measure`，不要直接读 `GC.GetAllocatedBytesForCurrentThread`：其他线程在分配时，运行时偶尔会给当前线程多记几 KB，它取几次测量中最少的一次（原因写在它的文档注释里）。

没有 Metal 设备时 Metal 测试会跳过。设置 `CIS_REQUIRE_METAL=1` 让它们改为失败，本机验收时要设上，免得跳过的测试被当成通过。

构建产物统一输出到 `artifacts/`（`UseArtifactsOutput`），已加入 gitignore。

## Agent 怎么验证界面

测试全过不等于界面对：卡片高低不齐、文字压到下一行、按钮被挤出卡片，这些测试看不见。改了界面就照下面做，不靠猜。

- **布局审查和描述**：`Window.AuditLayout()` 报出四类问题：元素把子元素放到自己外面又不裁剪；元素比父元素给的位置大；文字没有省略号却画出了界；工具栏里的命令没有名字（只有图标、没有无障碍名称也没有工具提示）。`Window.DescribeLayout()` 把元素树写成文字，每行一个元素：类型、文字或无障碍名称、位置、比给的位置大时它要的大小、父元素给的位置和状态，被省略号截断的文字另外列出全文。`UIHarness` 和各应用的测试工具（都基于 `tests/Cis.UI.Testing` 的 `WindowSession`）默认每帧审查，出界就失败，失败信息里带着描述。有意出界的元素标 `mayOverflow:`（`Element.MayOverflow`），整个测试不审查就写 `auditLayout: false` 并在旁边写明原因。
- **驱动**：`WindowDriver`（Cis.UI）按无障碍名称和角色找节点，点击、双击、拖动、滚动、按键、输入文字；主键按下时窗口没有键盘就先拿到（像用户点窗口那样，不把窗口调到前面），所以真实窗口里点到的东西照样显示焦点。找不到时列出窗口里有什么。对节点的点击和滚动先确认它就是它中点处的东西：被滚走、在没显示的页上、被盖住时拒绝，说出那里是什么、怎么让它出现（它的 `ScrollIntoView` 动作）。测试里用 `WindowSession` 出帧和等待：`Frames()` 出帧到窗口不再请求，`Settle()` 让自己会动的东西走完，`WaitUntil`、`WaitFor`、`Do` 等其他线程投递回来的工作。
- **等待**：`HeadlessPlatform.RunUntil` 只运行投递的工作，不动时钟；加 `frames: true`（`WaitUntil` 就是这样）每轮也出帧，条件看的是窗口显示的东西时要用它。上限是真实时间，默认 10 秒，乘以 `CIS_WAIT_SCALE`，超时信息写出等的条件。等定时器就拨 `AdvanceTime`，或者用 `RunInRealTime`（时钟跟着真实时间走，walk 脚本这样跑）。
- **一直请求帧**：`Window.DescribeFrameRequests()` 说出原因：在动画的元素、每帧运行的 `Rendering` 处理器、最后请求的是哪个元素（带路径）或什么原因、布局没稳定时还没排好的元素。`Frames()`、`Settle()` 超限的异常里和自动操作的 `settle` 没稳定时都带着它。
- **真实窗口**：`cis-automate launch -- <程序和参数>` 替你做启动的那套事：在只有本用户能进的 `$TMPDIR/cis-<用户名>/launched/<名字>/` 里放 socket（`CIS_AUTOMATION` 指向它）、日志 `log` 和进程号，把应用放到后台（这个命令结束后照样运行），等到它开出窗口，先退出了就打出日志的末尾、不干等到超时；名字取 `--project` 的项目或参数里的程序集（`Cis.Gallery`），`--app` 可另给，`dotnet watch` 也这样启动。之后的命令用 `--app <名字>` 找它（开发构建自己开的 socket 也行），`stop --app <名字>` 先经自动操作关掉它的窗口（应用自己的退出路径，该存的照样存），不退出才连同它启动的进程一起结束（`dotnet watch` 和它的应用），`apps` 列出启动过的和正在服务的开发构建。记下的进程号连同启动时间核对，系统把这个号给了别的进程也不会去动它。应用在 `DesktopOptions.AllowAutomation` 里允许，且启动时设了 `CIS_AUTOMATION=<socket 路径>`，或者是开发构建（项目设了 `CisDevToolsProject`/`CisDevTools`，`dotnet build`、`dotnet run`、`dotnet watch` 出来的；`dotnet publish` 的不算），才打开自动操作。开发构建没设 `CIS_AUTOMATION` 时 socket 在 `$TMPDIR/cis-<用户名>/<程序集名>.sock`（同一个应用已经开着一份时加 `-<进程号>`；路径太长时截短程序集名，不退到共用的 `/tmp`；那里是符号链接就不服务），启动时写在标准错误里；Gallery 的冒烟和 soak 设 `AllowDeveloperTools = false`，不开这个 socket（以前开着的 DevTools 会在同一路径等着、连上来）。socket 所在的目录要只有本用户能进，socket 本身是 0600；各示例都允许。`tools/Cis.Automate` 的 `cis-automate` 一次发一条命令或跑一个脚本，命令有 windows、elements、element、highlight、flash、pick、subscribe、unsubscribe、tree、layout、audit、find、click、move、drag、scroll、focus、press、type、perform、resize、screenshot、wait、settle、frames、close。每条命令只收它认得的参数：写错或放错的参数报错并列出它收哪些，不会被默默丢掉、让命令去做别的事。找不到节点时先列出相近的（只差大小写、角色不同、状态或值不同、值就是要找的字、标签包含它或是它的一部分），再列整棵树；`find` 可以只给角色，列出全部匹配。`click`、`move`、`scroll`、`focus`、`screenshot` 加 `reveal=true` 先把滚走的节点滚到可见处（不加时拒绝，并提示加它）。`focus` 给了目标就像键盘那样把焦点交给它（焦点环显示；它自己取不了焦点时交给外面最近能取的），不给只让窗口拿到键盘。`screenshot` 给了元素（`element=`、`label=`、`role=`）就只截它和四周 `pad=` 点（默认 8），`zoom=`（1 到 8）按最近邻放大看细节，图边不超过 2000 像素，`path` 的目录不存在时建上，不用自己裁图。跑脚本加 `--keep-going` 时出错不停，最后列出全部失败：只用来一次看全问题，验收仍要一次跑通。`elements` 以 JSON 给出带 id 的元素树，之后的命令用 `element=<id>` 指它（离开窗口后 id 不复用）；`element` 给出一个元素的布局参数、测量结果、外观、状态和绑定（哪个属性、当前值、依赖几个 signal、重跑几次）。`highlight` 在窗口上画出一个元素的内容、内边距和外边距，`flash on=true` 让每帧重绘的区域闪一下，`pick` 让用户在窗口里点一个元素（点击不交给应用），命令立即回复，点中的元素作为这条连接上的 `pick` 事件发来，`pick cancel=true` 结束拾取（`cis-automate pick` 等这个事件、打印元素详情）；这层画在内容之上，不是元素，截图默认不含（`overlay=true` 才含），属于设置它的连接，连接一断就撤掉，所以要在一个脚本里接着截图。`cis-automate events kinds=frames,tree,focus,windows`（或 `all`；`process` 每秒报告 CPU、内存、GC、线程、UI 线程等待和各窗口帧率，`console` 是应用经 `Console` 写的行和应用失败时的异常，先给出连上之前的最后 500 行；native 代码直接写 stderr 的看不到）打印订阅的事件，`until=<事件>` 等到它，`count=`、`timeout=` 限定多少、多久；没有连接订阅时应用不为事件多做任何事（只有控制台：服务启动后留着最后 500 行）。`AutomationClient` 可以几处同时发：请求一条条发出，回复按请求的 id 配对。输入走真实事件的路径（macOS 上合成 `NSEvent` 交给 `-[NSWindow sendEvent:]`）。截图取窗口自己的渲染器画的那一帧，每条命令自己出帧，所以窗口被挡住、屏幕锁着时也能操作、能截图。密码框的文字不读出。
- **热更新**：在 `dotnet watch --non-interactive` 下运行（命令见上），改界面代码后不用重启、不用一路点回去：先 `windows` 记下热更新次数，存文件，`events until=reload after=<次数>` 等它做完，再截图。用 `Window(content: ...)` 建的窗口重建内容（`Window.Reload`）：组件外的状态（各示例的 `AppState`、`GalleryState`、`ViewState`）都在，组件自己建的 signal 从头开始，焦点、滚动位置和正在输入的光标按元素在树里的位置找回；新代码抛异常时窗口显示异常，修好再存一次就回来。`reload` 事件说出改了哪些类型、每个窗口是否重建、焦点和滚动找回了几个。不能热应用的改动（比如改类型的可见性）由 `dotnet watch` 重启应用。
- **DevTools**：`tools/Cis.DevTools` 是同一条通道的另一个客户端（`--target <socket>`）。开发构建里在应用任一窗口按 ⌥⌘I（别处 Ctrl+Shift+I 或 F12）就弹出：`DesktopApp.Run` 在自己的进程外启动它、连上应用、调到最前；再按只把开着的那个调到最前；应用退出时它跟着关（`--close-with-target`），应用失败时留着看最后的输出，`dotnet watch` 重启应用时等着重新连上。它给人看 Agent 用 `cis-automate` 读到的东西，布局同浏览器的 DevTools：上面左边是元素树（悬停的行在应用窗口里高亮，拾取在应用里点的元素，按类型或名字查找），右边是选中元素的详情（窗口变大时宽度不变），盒子、绑定、按组的属性各在一个可以收起的标题下；下面是整个应用的抽屉（窗口变大时高度不变，收起时只剩标签，拖到底也收起）：应用的控制台输出（可过滤，可只看标准错误；没在看时来的标准错误行数标在标签上），事件日志（连接、焦点、窗口、热更新、拾取），帧时间线（只在显示时让应用报告每帧，“Why Frames?” 说出谁在请求帧），性能（CPU、内存、分配和 GC、UI 线程等待、帧率、线程，最近两分钟的曲线）；工具栏上还有闪烁重绘。应用重启（`dotnet watch` 改不了时）它会等着重新连上；热更新后选中和展开的行跟着同一位置的元素。
- **走一遍应用**：每个示例都有走遍各页的脚本 `samples/*/walk.cis-automate`（DevTools 的在 `tools/Cis.DevTools/walk.cis-automate`），开头的注释写了怎么跑；各自的测试在 Headless 上跑同一个脚本，脚本不会和应用脱节。Books 一定用临时目录的 `--library` 加 `--offline`（再给它 `samples/Cis.Books/walk.epub`），Todo 用 `--sample`：不碰用户的书库和数据，不连书源。截图逐张看过再说界面对了。
- **分析器**：`src/Cis.Analyzers` 随 `Cis` 包发布，各示例以 `OutputItemType="Analyzer"` 引用它，像应用那样运行。块是转成 `Content` 的 lambda，或传给标了 `[ContentBlock]` 的参数的 lambda（`For`、`Switch`、列表行的模板）。规则有三条：
  - CIS0001（错误）：标了 `[RequiresContentBlock]` 的函数（控件函数、`Show`、`Switch`、`For`、`UseTheme`、`UseWindow`、`OnCleanup`、`Themed`、`Animate`、`Load`、`Popover`、`Dialog`、`Confirm`）在不是块的 lambda 里调用。事件处理器、`Bind`、定时器里建元素都属于这种。
  - CIS0003（警告）：应用自己的组件在这样的 lambda 里调用。组件是方法体直接或经别的方法调用控件函数的方法，在编译结束时推断。
  - CIS0002（警告）：在建块的地方读 signal 的 `.Value`（或 `ReactiveList` 的 `Count`、下标、`IndexOf`、`Contains`、`foreach`）。这里只读一次，建出的东西不跟着变：传 signal 或函数（`Bind(() => ...)`），有意只读一次就写 `Peek()`。
  
  编译不过的调用（参数名写错、类型不对、调用的东西不存在）里的 lambda 没被转成委托，是不是块无从判断，CIS0001、CIS0003 都不报：一处编译错误不会再带出一串规则的错误，先看编译器的那一个。

  组件自己的块参数写成 `Content`，其他委托类型的块参数标 `[ContentBlock]`。

## 架构

### 项目与职责

```
Cis.Core            几何、Color、reactive（Signal/Computed/Effect/Owner）、Dispatcher
Cis.Graphics        Scene 显示列表、DrawingContext、Path/Stroker、覆盖率光栅化器、MaskAtlas、彩色字形合成、PNG 解码
Cis.Text            OpenType 解析、字形轮廓、彩色字形、字体文件加载；整形、字体匹配与回退、段落排版
Cis.Platform        平台抽象：窗口、输入、剪贴板、字体发现
Cis.Interop.ObjC    ObjC runtime 互操作（internal，只对 Apple 后端可见）
Cis.Rendering.Software CPU 参考渲染器：测试基准、GPU 不可用时的兜底、Headless 的渲染器
Cis.Rendering.Metal Metal 渲染器
Cis.Platform.MacOS  AppKit 后端：窗口、每个窗口一个渲染线程、输入、剪贴板
Cis.Platform.Headless 无窗口后端：内存中的视图，由调用方手动出帧、注入输入，供测试和工具使用
Cis.UI              控件树、布局、输入路由、控件
Cis.Desktop         入口，按操作系统选择后端
Cis.Analyzers       Roslyn 分析器（netstandard2.0）：控件函数写在块外、建块时读 .Value；随 Cis 包放在 analyzers/ 下
src/Cis             打包项目，不含代码，把各库装进 nuget 包 Cis
samples/Cis.Gallery 示例：每个控件一页
samples/Cis.Todo    示例：待办列表应用
samples/Cis.Books   示例：电子书阅读器（压力测试，进行中）
samples/Cis.Counter 示例：计数器，最小的完整应用
samples/Cis.Form    示例：注册表单（逐项校验）
samples/Cis.Settings 示例：设置页（窗口主题随设置变）
tools/Cis.Generators 开发工具：从 UCD 和 HarfBuzz 源码生成各库的 *.g.cs 表
tools/Cis.Automate  开发工具：自动操作的命令行客户端 cis-automate
tools/Cis.SnapshotReview 开发工具：把改过的快照排成前后对比的总览图 cis-snapshots
tools/Cis.DevTools  开发工具：用 Cis 写的 DevTools，连应用的自动操作 socket
tests/Cis.Testing   测试支持库（不含测试）：快照比较、PNG 编解码、测试字体
tests/Cis.UI.Testing 测试支持库：Headless 上的窗口会话（出帧、等待、布局审查），各应用的测试工具共用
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
  Cis.UI                 → Platform, Text

渲染器与平台后端
  Cis.Interop.ObjC       （无依赖）
  Cis.Rendering.Software → Graphics（纯 C#，各平台通用）
  Cis.Rendering.Metal    → Graphics, Interop.ObjC
  Cis.Platform.MacOS     → Platform, Interop.ObjC, Rendering.Metal, Rendering.Software（没有 Metal 时的兜底）
  Cis.Platform.Headless  → Platform, Rendering.Software

入口
  Cis.Desktop            → UI, Platform.MacOS（以后加上其他平台后端）

编译器里运行
  Cis.Analyzers          （不引用任何 Cis 库，按名字认出 Cis.UI 的类型；netstandard2.0，Roslyn 不新于最老要支持的 SDK）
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

规则以 `.editorconfig` 为准，这里只列要点。违反规则时 `dotnet build` 直接失败；少数构建器报告不了的规则（`this.`、`Int32`），由 CI 里的 `dotnet format --verify-no-changes` 检查。提交前跑一遍 `dotnet format Cis.slnx --severity warn`，能自动修的都会修好；改动中途只格式化改过的文件（见“常用命令”）快得多。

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
- 开发工具也用 C#：生成代码的工具放进 `tools/Cis.Generators`，它在解决方案里，按同样的规则构建。测试数据的生成也一样（如 `inhouse-cases`、`language-tag-reference`）。Python 只留在测试里拿 Python 库（fontTools、PIL）当独立参照的脚本，那里 Python 库本身就是被比对的标准。

## 发布

- 版本号统一在 `Directory.Build.props` 的 `<Version>` 中设置。项目默认不打包（`IsPackable=false`）。
- nuget.org 上只发布一个包 `Cis`（`src/Cis`）。各个库在仓库里仍是独立的程序集，打包时一起放进 `Cis` 包的 `lib/` 目录。原因是 `Cis.Core`、`Cis.Graphics` 这些 ID 已被别人（已删除的旧包）占用，推送会得到 409。以后新增要发布的库，就在 `src/Cis/Cis.csproj` 里加一条 `PrivateAssets="all"` 的 ProjectReference。
- 分析器 `Cis.Analyzers` 放在包的 `analyzers/dotnet/cs/`（`src/Cis/Cis.csproj` 的 `PackAnalyzers`），不进 `lib/`，不给包加依赖；应用引用 `Cis` 包就有这些规则。
- 包里的 `build/Cis.targets`（`buildTransitive/` 也有一份）让应用发布成 macOS app bundle：设 `CisAppBundle`、`CisAppName`、`CisBundleIdentifier`、`CisAppIcon`（`.icns`）后，`dotnet publish -r osx-*` 在发布目录写出 ad hoc 签名的 `<名字>.app`。示例直接 import 同一个文件。图标由 `Cis.Generators app-icons` 画出，运行时用的 PNG 嵌进程序集（`Application.Icon`）。
- 包里的 `build/Cis.targets` 还在不发布的构建里把 DevTools 的位置写进运行时选项 `Cis.DevTools`：应用设 `CisDevTools`（DevTools 的程序集或可执行文件）或 `CisDevToolsProject`（DevTools 的项目，随应用一起构建，各示例都这样设），`DesktopApp.Run` 据此打开 DevTools 的快捷键；发布的构建不写，没有快捷键，也不开私有 socket（设了 `CIS_AUTOMATION` 时照旧在那里服务）。
- PDB 嵌入在 DLL 中（`DebugType=embedded`），不生成 snupkg，Source Link 照常可用。
- `dotnet pack Cis.slnx -c Release` 会把包输出到 `artifacts/package/release/`。
- 正式发布走 `.github/workflows/publish.yml`：推送形如 `v0.0.1-preview.1` 的 tag 后，CI 会构建、测试、打包，再推送到 nuget.org。tag 必须和 `<Version>` 一致，否则 workflow 直接失败。
- 鉴权使用 nuget.org Trusted Publishing：GitHub OIDC token 换取 1 小时有效的临时 key，仓库里不存任何 API key。nuget.org 上的 policy 限定为 `ahpxex/Cis` 仓库、`publish.yml`、`nuget` 环境；用户名放在仓库变量 `NUGET_USER` 里。
- 仓库：https://github.com/ahpxex/Cis ，协议 MIT。

## 当前状态

已完成并有测试覆盖：

- **Cis.Core**：几何类型、Color（WCAG 2 的相对亮度和对比度，控件据此选在背景上看得见的颜色）、reactive 系统（`Reactive.Detached` 运行一段不被当前计算追踪、也不归它所有的代码；自己释放的 `Owner` 从父级移除；`Resource` 按 signal 给出的键异步加载值：换键时取消正在进行的加载、只显示最新键的结果，加载中再要就完成后再加载一次，失败时给出文字或在调度器上抛出；`ReactiveList` 是逐项变化的列表：`Count` 和内容分开追踪，`Follow` 按顺序同步告知每次插入、移除、移动、替换、重置，`Peek()` 是不追踪的只读视图）、Dispatcher（定时器跑在可注入的 `TimeProvider` 上，`Dispatcher.Time` 给出同一个时钟；`DispatcherTimer` 可以反复启动、停下，保留自己的对象，反复重设的延迟零分配）。
- **Cis.Graphics**：DrawingContext、保留的 DisplayList 与每帧复用的 Scene、组透明度、`IRenderer` 契约、Path（`Path.Parse` 读 SVG 路径数据，各命令的绝对和相对写法）、Flattener、Stroker、Outlines、CoverageRasterizer 与流式的 RasterizerSink、MaskAtlas（单字节遮罩或 RGBA）/MaskCache、LruCache、`Recycler`（Scene 被渲染线程用完后复用显示列表和 `GlyphRun`）；弧（`Arc`：圆的一段边，按圆心、半径、宽度、起止角和端点画，两个渲染器都直接由这些数算覆盖率，每帧变的弧不进缓存、不分配，转圈的进度这样画）；盒子阴影可以只画在盒子外面（`outsideOnly`，同 CSS 的外阴影：盒子里有半透明背景或没有背景时透出的是后面的内容，不是阴影），两个渲染器都按“阴影乘以一减盒子覆盖率”画；彩色字形的绘制接口（`IColorGlyphSink`）与 CPU 合成器 `ColorGlyphRasterizer`（COLR 在线性光下混合），渲染器共用的彩色字形缓存 `ColorGlyphCache`；PNG 和 JPEG 解码（JPEG 有基线和渐进式，与 libjpeg-turbo 的输出逐位一致；都有尺寸、内存和工作量上限，按开头的字节选格式），位图按精确面积平均缩小。
- **Cis.Platform**：平台接口（`IApplication`（含失败告知 `OnUnhandledException`）、`IPlatform`、`IPlatformView`、`IViewHandler`、`IClipboard`、`ISystemFonts`，指针（含连击次数）、滚动、手势、键盘事件，焦点与可见性，帧统计，按时间请求帧，窗口置顶，系统的浅色或深色外观（`ColorScheme`，变了告知处理器；`IPlatformView.SetAppearance`/`ViewOptions.Appearance` 让系统自己画的部分（标题栏和按钮、附着在窗口上的对话框）按应用给的深浅画，`ColorScheme` 仍是用户的设置），叠加标题栏（`ViewOptions.TitleBar`：视图铺满窗口，按钮所在的那条算进安全区顶部，那里的按下由处理器的 `HitTestWindow` 决定是拖动窗口还是交给内容），应用图标（`IPlatform.SetApplicationIcon`、`HasInstalledIcon`），平台的按键约定（`IPlatform.KeyBindings`：快捷键用 Command 还是 Control）和 UI 线程的调度器（`IPlatform.Dispatcher`，每个平台实例一个），打开文件的对话框（`IPlatformView.OpenFilesAsync`：按扩展名筛选文件类型，可多选，取消或视图关闭时得到空列表，结果在投递的工作里给出，对话框开着时视图交出键盘、之后拿回），系统显示滚动条的方式（`IPlatformView.ScrollBarStyle`：叠加或一直显示，变了告知处理器），指针的形状（`IPlatformView.SetCursor`、`PointerCursor`：箭头、文字的 I 形、指向的手、左右和上下调整大小），自动操作（`IViewInput`：像用户那样给视图鼠标（按钮按住到松开）、没有手势的滚动、按键和输入法提交的文字；`IViewCapture`：现在出一帧（隐藏时也出），取渲染器画的那一帧）），文本输入（`ITextInputClient`：组合文本、提交、选区、候选框位置、编辑命令，只读与单行选项，Mac 与 PC 两套按键绑定）和无障碍树（`IAccessibilityTree`：角色（含单选按钮、单选组、开关、切换按钮、弹出按钮、菜单和菜单项、工具栏、标签组和标签、展开三角、数值调节、表格、表格行、单元格和列头（列的序号、表格的列数、按哪列往哪个方向排序））、名称、值、范围（滑块、进度条和分隔条的值与上下限）、状态、边界、动作（含增减、展开、收起、显示右键菜单）、帮助文字（`Help`：工具提示说的，与名称相同时不给）、可编辑文本，树和它的项（项在显示的项里的序号、层级、能否展开、是否展开，层级随状态一起告知）；节点有身份，删除后不再复用；平台读树、处理器推送变化，没人读之前不建也不通知），读屏的通知（`IPlatformView.Announce`：不移动焦点读一句话，礼貌地或立即），用系统给的应用打开 URL（`IPlatform.OpenUrl`），契约由 Headless 后端的测试验证。系统字体只报告文件路径、PostScript 名、家族名、命名实例的轴值，以及文件能否映射；字形、度量和样式都由 Text 从文件里读。
- **Cis.Interop.ObjC**：msgSend 各类原型、运行时建类、NSString、CFRunLoop source、block（只在调用期间用的全局 block，和被调用方可以留着、引用计数归零时放开目标的堆 block `EscapingBlock`），CoreFoundation 的字符串、数字、容器和 URL，CoreText 的字体描述符。
- **Cis.Text**：纯 C# 读 OpenType 与字体集合：cmap（含变体序列）、名称、度量（缺的由轮廓推出）、glyf/gvar、CFF/CFF2、fvar/avar/HVAR/MVAR 与命名实例、COLR v0/v1 与 CPAL、sbix；`Typeface` 实现 `IGlyphTypeface`，可跨线程共用。按系统给的名字只加载文件里的一个面（集合里坏掉的面不连累其他面），不会被改写的文件用内存映射，其余的按区间读取，只读用到的面的表，同一文件里共享的表只读一次。轮廓和度量与 fontTools 生成的参考数据比对，COLR 与浏览器、sbix 与 CoreText 的画面比对；合成字体覆盖测试字体用不到的表；变异和截断的字体做模糊测试，只会抛 `InvalidFontException`，且有时间和分配上限；本机安装的全部字体都能读（只有嵌入位图的字体按设计拒绝）。Unicode 18 的字素切分、词边界（UAX #29）、断行和双向算法通过官方一致性数据。整形从 HarfBuzz 移植（GSUB/GPOS/GDEF、`kern`、`kerx`、`morx`、`trak`，默认、阿拉伯文/叙利亚文、希伯来文、韩文、泰文/老挝文、高棉文、缅甸文、印度系文字、USE 整形器），与 hb-shape 生成的参考数据逐字形一致（HarfBuzz 输出 cluster 乱序、它自己的 `--verify` 也不接受的少数情况下，这里把乱序的部分合并成一个 cluster），`CIS_SHAPING_REFERENCE` 指向本机生成的参考文件可对照系统字体。`FontLibrary` 按 CSS 规则匹配字体面（`opsz` 随字号），字体来自可注入的 `IFontSource`（应用用 `SystemFontSource`），按字素簇沿回退链选面。`TextLayout` 做段落排版：分段、整形、断行、断字（`Hyphenator`：Liang 算法，英文模式由生成器从 TeX 断字项目取来，与 pyphen 对照；放不下的词在语言允许的最后一处连同连字符断开，最多连续两行，哪行都放不下的词不受此限；软连字符只在断开处显示；哪行都放不下的词默认在字素间断开，`BreakWithinWords = false` 保持整词、伸出行外，零宽度下最宽的行就是最小内容宽度）、逐行双向排序、对齐（含两端对齐）、制表符，保留 cluster 映射和双向层级，断行时间与长度成正比，稳定状态下重新排版和绘制零分配（文字也可以以字符给出，复制进自己保留的缓冲区）；文字段可设画刷编号（绘制时给调色板）、下划线和删除线、基线偏移（上下标）、OpenType 特性（小型大写），段落可设行高和首行缩进，行内可嵌对象（U+FFFC），可只画其中几行。`FlowDocument` 是块组成的文档（段落、标题、列表项、图片、分隔线、简单表格），位置是它文字里的偏移；`FlowDocumentLayout` 把它排成一栏（`FlowSettings.Hyphenate` 断段落和列表项里的字，标题、图注、代码和表格不断），在行边界切页（孤行寡行、标题随后文），给出行、词、命中测试和选区，以及按键移动的位置（按字符和词跨块前后移动、在屏幕上左右移动、行的两端和上下行，换行处用 affinity 分清是上一行的末尾还是下一行的开头）。
- **Cis.Rendering.Software**：实现全部 `SceneOp`，每类操作都有快照测试；只重绘 damage 与整帧重绘逐字节一致；稳定状态下每帧零分配（变换每帧都在变的路径除外，见路线图 1.9）。混合在向量的四个通道里做（`BlendTerm`），覆盖率按相同值的连续段合成，不透明的段整段填充；光栅化器跳过全零的累加段；阴影模糊（`MaskBlur`）不重复计算直接卷积会算出相同结果的行和窗口，模糊后的遮罩从第二帧起按几何保留（`ShadowMasks`）。这些都不改变输出：每项都有与原标量定义逐字节比较的测试，改动前后所有参考场景和 Gallery 的原始像素逐字节相同。彩色字形（COLR、sbix）经 `ColorGlyphCache` 绘制，取画刷在原点处的颜色；旋转、斜切或超出 atlas 页面的字形分块直接光栅化。
- **Cis.Rendering.Metal**：实现全部 `SceneOp`（实例化的统一着色器，图层按嵌套层级打包进共享页面），离屏渲染与读回，呈现到 `CAMetalLayer`（录制完才取 drawable；拿不到时这一帧照常画进帧纹理，由下一帧呈现；改变窗口大小时与 UI 线程的事务同步呈现），设备丢失后可重建，多个渲染线程共用设备；彩色字形用 RGBA atlas，与 CPU 渲染器共用同一缓存逻辑；参考快照在误差范围内通过，只重绘 damage 与整帧重绘逐字节一致，稳定状态下零托管分配（变换每帧都在变的路径除外，见路线图 1.9）、显存不增长，帧时间基线记录在 `FrameTests`。
- **Cis.Platform.Headless**：实现平台接口，能驱动完整的出帧流程；调度器的时钟只随 `AdvanceTime` 走，途中到期的定时器各在自己的时刻按顺序触发，投递的工作在 `RunPending`、`AdvanceTime`、`RenderFrames` 时运行，起始的墙上时间由选项给定；应用代码运行时，线程的同步上下文是平台的调度器（同真实的 UI 线程），所以 `await` 之后的部分作为投递的工作在测试下次驱动时运行，`RunUntil` 等其他线程投递回来的工作（只用真实时间限时，超时算失败，不动时钟）；已安装字体由选项给定；扮演输入法向文本输入客户端送入文本和组合，并检查客户端照契约应用了它们；扮演打开文件的对话框（`OpenFileRequest`、`AnswerOpenFiles`、`CancelOpenFiles`，检查回答符合选项，对话框开着时不收指针输入）；可选地逐帧检查 damage（与整帧重绘比较）、Scene 寿命（渲染线程可能还在读的 Scene 没被改动）和无障碍通知（只靠通知更新的镜像与重新读取的树一致，也可在帧之间随时检查）；`RunUntil` 可以每轮也出帧（`frames: true`），真实时间的上限乘以 `CIS_WAIT_SCALE`，超时说出等的条件；`RunInRealTime` 让时钟跟着真实时间走（定时器到时触发，walk 脚本这样跑）。
- **Cis.Platform.MacOS**：NSApplication 事件循环兼作 UI 线程的 Dispatcher 循环（CFRunLoop source，common modes）；NSWindow + 宿主的 `CAMetalLayer`，由视图的 `CADisplayLink` 按显示器刷新出帧，空闲和被遮挡时暂停；每个窗口一个渲染线程（两个 Scene 交替，UI 线程最多领先一帧，设备丢失时重建，没有 Metal 时用 CPU 渲染器）；改变大小时同步出帧；鼠标、触控板滚动与手势、数位笔、键盘（物理键与逻辑键）、焦点、剪贴板、内存压力、窗口置顶（浮动层级，其余照普通窗口：留在自己的桌面、参与 Command+` 切换）；不用 AppKit 的窗口恢复（窗口不可恢复，启动时忽略保存的状态，所以崩溃或被结束后再启动不会被“要不要重开窗口”的模态框挡住）；跟随系统外观（读 `NSApp` 的 `effectiveAppearance`，用 KVO 监听，不读视图自己的，所以窗口被设了外观（`NSWindow.appearance`，显示前就设好）时也听得到系统切换）；应用图标（按主屏缩放比例给的 `NSImage`，像素不被缩放，运行结束时还原）；app 菜单的名字取 bundle 的 `CFBundleDisplayName`/`CFBundleName`，不在 bundle 里时取进程名；叠加标题栏（full-size content view、透明标题栏、不画标题，安全区来自 `safeAreaInsets`，标题栏处的按下用 `performWindowDragWithEvent:` 拖动窗口，双击照系统设置缩放或最小化）；通过 CoreText 列出系统字体（可在任意线程调用，按本地化家族名也能找到，只有不会被改写的文件才内存映射：用 `statvfs` 判断在只读的系统卷上，或用 `getattrlist` 判断带 SIP 的 restricted 标志且在系统的数据卷上（macOS 下载的资源字体，如 PingFang））；异常不跨越原生边界：应用抛进平台的第一个异常记进系统日志（`vsyslog`，长消息分条）、停下事件循环，此后只调用 `OnClosed`，循环停下后告知应用（`IApplication.OnUnhandledException`）、关窗口，由 `Run` 重新抛出；`Run` 返回后可以再次调用。文本输入：视图实现 `NSTextInputClient`，按键按 AppKit 的顺序路由（输入法先看，然后是处理器，再把按键绑定给出的编辑命令交给客户端，最后交给系统），菜单快捷键先给处理器；应用移动选区后告知系统，并回答选区和文字可见区域在屏幕上的位置（本机 macOS 26.6 上，系统听说选区移动后不检查就问，不答就崩）；Edit 菜单；密码框只允许罗马字输入源，窗口有键盘时打开安全输入（严格配对）。打开文件用窗口上的 `NSOpenPanel` sheet（文件类型经 UTType 给出，关窗口时先收起它，完成回调是 `EscapingBlock`，结果在投递的工作里给出）。无障碍：视图本身被 AppKit 忽略，处理器的节点是它的子元素，每个节点一个 `NSAccessibilityElement` 子类对象（静态文本的文字读作值，列表报告总项数，滑块和进度条报告数值和上下限、滑块可增减，不确定的进度读作忙碌指示器，动作名由对象自己回答，因为父类没有这些方法；显示右键菜单是 AXShowMenu，方法和动作名都能调用；帮助文字是 `accessibilityHelp`，没有时不允许问；勾选的菜单项按 AppKit 自己的菜单项那样在 `AXMenuItemMarkChar` 里写勾，只把这一项加进 AppKit 列出的属性，其余属性仍由 AppKit 回答），节点删除后对象仍有效但什么都不回答；通知转成 AppKit 的通知；链接是文本区的子元素（AppKit 读作它自己的链接），选中状态用 `accessibilitySelected`；单选按钮、单选组（radio group，子元素是它的单选按钮）、开关（复选框加 switch 子角色）、切换按钮（复选框加 toggle 子角色，值是按下与否）、弹出按钮（选中的项读作值）、菜单和菜单项、工具栏照 AppKit 的角色读；标签组读作 tab group，标签读作 tab button 子角色的单选按钮（选中时值为 1），展开三角读作 disclosure triangle（展开时值为 1），数值调节（时间里的时、分）读作 incrementor（值是它的文字，增减动作调节它），值变了发 ValueChanged；树读作 outline，它的项是 outline row（层级、是否展开（照 VoiceOver 设展开）、它展开出的行和展开它的行，由建出的同级行的层级推出），展开收起时发 RowExpanded/RowCollapsed；分隔条读作 splitter；表格同 `NSTableView` 那样读：表格报告行、选中的行、列数和列头，行是 table row 子角色，单元格按列和行找到、报告所在的行列范围，列头是 sort button 子角色的按钮、报告排序方向，选中和行数的变化由表格发通知；读屏的通知（`Announce`）是 app 发出的 announcement-requested 通知，带消息和优先级。打开 URL 用 `-[NSWorkspace openURL:]`。指针形状用 `NSCursor`。系统的滚动条样式取 `NSScroller.preferredScrollerStyle`，随 `NSPreferredScrollerStyleDidChangeNotification` 更新。自动操作的输入合成 `NSEvent` 交给 `-[NSWindow sendEvent:]`，经过输入法和按键路由（`mouseEventWithType:` 造的事件按类型读出是哪个按钮）。纯逻辑（渲染线程交接、指针状态、键码表、事件转换、按键路由、编辑命令选择器、无障碍桥）有单元测试，无障碍对象的每个方法通过假宿主在活节点上调用过；真实窗口里的键盘、鼠标、滚轮、live resize、外观切换、叠加标题栏、打开文件的 sheet（选项、取消、关窗口；它拿走键盘后焦点回到视图这一项只在应用活跃时检查）、在事件处理中关闭窗口、按时间请求帧、文本输入协议（输入法调用视图，以及应用告知的每种变化）和无障碍由 WindowTests 端到端覆盖（都已在解锁的屏幕上通过，只有经 `NSApplication` 送 Command+C 那一项因本机从终端启动、应用不活跃而没检查），失败处理（从投递的回调、定时器、点击、帧、关窗口抛出，告知回调自己抛出）由 WindowTests 里之后的几次运行覆盖，整个出帧流程由 Gallery 冒烟运行覆盖。
- **Cis.Desktop / Gallery**：`DesktopApp.Run` 按操作系统选后端；允许自动操作的应用在开发构建里（运行时选项 `Cis.DevTools` 或环境变量 `CIS_DEVTOOLS` 给出 DevTools）没有 `CIS_AUTOMATION` 也在私有 socket 上服务（`DevelopmentServer`：按应用名起名，`dotnet watch` 重启后还是同一个路径；起不来就说明原因、不开 DevTools，应用照常运行），DevTools 的快捷键由 `DevToolsLauncher` 在单独的进程里启动它（程序集用应用所在的 `dotnet` 主机跑，不传 `CIS_AUTOMATION`、`CIS_DEVTOOLS` 和 `dotnet watch` 给应用设的变量），用 `MacPlatform.ActivateProcess` 交出激活（macOS 14 起应用自己启动时激活会被拒绝，前台的应用可以替它激活），等它启动完为止；`Cis.Desktop.Tests` 在 Headless 上测这些，DevTools 用记下参数和变量的脚本代替；Gallery 是只用控件函数搭建的控件目录：标题栏叠加在内容上，侧栏（主题的 `Muted` 色）铺到窗口顶部，里面是名字、`SearchBox`（按标题、组名或控件名查找）和十组（文字、按钮、输入、日期和时间、集合、布局、内容、反馈、浮层、绘图）标题下 49 页的 `NavigationList`（`Catalog` 一张表列出每页的组、标题、说明和控件，侧栏、运行脚本和测试都照它），右边顶上一行是所在的组和页名、只显示图标的深浅主题分段控件；右边用 `Switch` 只建当前那一页，每页是 `Pages/` 下一个文件里的普通函数：`PageHeader` 加一节节的用法、样式和状态（禁用、出错、只读、加载中：每节是标题和 `Muted` 色的舞台，页面最宽 860 点），末尾是“键盘”和“读屏”两节，共用的页面、示例卡片、变体和说明在 `Components.cs`，页面、主题这些运行脚本也要驱动的状态在 `GalleryState`；每部分都有无障碍名称。`Runs/` 下是运行脚本：`--smoke` 用于本机验收和 CI，依次显示每一页，再滚动列表并检查只创建了可见的行；`--soak` 反复走一遍 Gallery 能变的一切（每个周期轮一遍各页，在滑块页设等级并检查滑块和进度条显示它、在输入页改名字、在绘图页检查图形在动，在变化的列表页每 6 帧逐项改一次列表并检查两边都显示了，滚到列表底再回来、四种窗口大小、切主题、开关停在绘图页的第二个 Gallery 窗口，每个第二窗口都要真的出过帧），检查托管堆、常驻内存、显存和线程数不增长，`ViewStatistics.GpuMemory` 报告设备显存；`Cis.Gallery.Tests` 在 Headless 后端上跑最短的 soak 和同一个冒烟流程（逐帧检查 damage、Scene 寿命和无障碍通知），检查滚动列表零分配且没人读时不建无障碍节点、每一页的每个控件在无障碍树里都有名称、换页后上一页的元素都被回收（页面上开着的吐司、对话框、弹出面板和菜单也不妨碍）、目录里每页一次、每个公开的控件函数都在某页上，每页整窗重绘各有预算；绘图页动画的零分配测试因转动的星形而跳过（见路线图 1.9）。页面有最小宽度（`minContentWidth:`，窗口更窄时横向滚动），按钮和滑块的行用会换行的 `Flex`，在 soak 开的 400×300 小窗口里也不出界；`walk.cis-automate` 走遍各页、检查每个控件做了什么、截图。
- **Todo 示例**（`samples/Cis.Todo`）：仿 macOS 提醒事项的待办应用，只用控件函数写成，没有 `+=` 事件。侧栏是搜索框、五个智能列表（今天、计划、全部、旗标、已完成）的卡片和用户的列表；右边是列表标题（可原地改名、换色、确认后删除）、已完成数和清除，以及按天或按列表分组的提醒：圆形复选框、原地输入的标题和备注、日期和列表、旗标、优先级，选中后可设日期、旗标、优先级、删除；Command+N、Command+F（快捷键修饰键按平台的按键约定，别处是 Control）、方向键、空格、回车、Delete、Esc。模型（`TodoStore`、`Reminder`、`ReminderList`）的字段都是 signal，每个窗口的视图状态在 `State/ViewState`（显示什么、搜索、选中、键盘在哪（`Focus` signal，控件用 `focused:` 绑定），不引用任何元素，可以不开窗口单独测试），组件在 `Views/`，颜色用 `Themed` 和 `Palette` 的方法；数据存在 `~/Library/Application Support/Cis Todo/todos.json`（手写 JSON 读写，不用反射，容忍未知字段），改动半秒后和关窗口时写入，过了午夜换到新的一天（两者都用窗口的调度器计时）；`--sample` 用内存里的示例数据；跟随系统深浅色，标题栏叠加在内容上，侧栏铺到窗口顶部。`Cis.Todo.Tests` 测模型、文件往返与容错、延迟保存和跨午夜换日（拨动 Headless 的时钟），并只经公开 API 在 Headless 上启动整个应用，像用户那样按无障碍名称找控件、点击、打字、按键，逐帧检查 damage、Scene 寿命和无障碍通知，另有四张快照（含深色），Release 下滚动零分配；NativeAOT 发布没有警告；`walk.cis-automate` 在示例数据上走一遍（完成、添加、搜索、各列表、改名换色删除）。
- **计数器示例**（`samples/Cis.Counter`）：最小的完整应用，一个窗口，状态是组件里的两个 signal（数目和步长）：减、加按步长改数目，步长用下拉框选，重置在数目为零时禁用；有图标、walk 脚本（`walk.cis-automate`）、Headless 上的测试和浅深两张快照，NativeAOT 发布成签好的 `Cis Counter.app`，零警告。
- **表单示例**（`samples/Cis.Form`）：注册表单，模型 `SignUpForm` 的字段都是 signal，不引用窗口，单独测试：每项错在哪由字段算出，离开这一项（`onLostFocus`）或试过提交后才显示，改对立即消失；文本框和下拉框用 `invalid:` 标红，错误写在下面；提交时有错就用焦点 signal（`focused: focus.Is(Field.X)`）把键盘带到第一处错（滚到可见处），否则换成注册好的摘要和“再建一个”；密码强度用进度条和文字；国家用下拉框，方案用单选按钮，通讯和条款用复选框。有图标、walk 脚本、Headless 上的测试（模型、Tab 顺序、提交、强度、四张快照），NativeAOT 发布成签好的 `Cis Form.app`，零警告。
- **设置示例**（`samples/Cis.Settings`）：仿系统设置，侧栏四节，每节是分组的卡片，每行左边是标题和说明（`LabelStyle.Secondary`）、右边是开关、单选按钮、下拉框或滑块；依赖别的设置的行在它关着时禁用、变灰，Tab 跳过；模型 `Preferences` 的字段都是 signal，`ThemeFor(系统外观)` 算出主题（浅、深或跟随系统，强调色按深浅取两档、白字对比度不低于 3:1，字号），窗口用 `Window(theme: preferences.ThemeFor)`，所以选了立即作用于整个窗口；重置在原处再问一次（键盘落在取消上），确认后一次改回；设置存在 `~/Library/Application Support/Cis Settings/settings.json`（手写 JSON，缺的、类型不对的、超出范围的项保持默认，读不了的文件挪到一边），改动半秒后和关窗口时写入；`--defaults` 只在内存里。窄窗口里页面有最小宽度，横向滚动。有图标、walk 脚本、Headless 上的测试（模型、存储、延迟保存、导航、主题、禁用、重置、五张快照），NativeAOT 发布成签好的 `Cis Settings.app`，零警告。

- **电子书示例**（`samples/Cis.Books`，路线图 1.11，进行中）：仿 Apple Books。
  - 数据与读取：
    - 书库存在系统自带的 SQLite 里（`Data/`：手写 P/Invoke 绑定，连接交给 `ExclusiveWorker`，在它自己的线程上一次跑一件事）。
    - `Epub/` 把下载来的书当作不可信文件读：只抛 `InvalidBookException`，有大小和 XML 嵌套上限，不读 DTD。`Epub/Css/` 解析书的样式表并层叠。
    - `ChapterConverter` 把书脊里的一项转成 `Chapter`：`FlowDocument`、id 的偏移、链接。文字只取决于书的文件。
  - `Library/BookLibrary`：
    - 导入（SHA-256 去重，各自复制成临时文件再换上），阅读位置（书脊第几项加文字偏移，与排版无关），书签，高亮（颜色、笔记，重叠的合并），阅读设置，删除。
    - 书内搜索的全文索引：FTS5 trigram，存 `Reading/TextFolding` 折叠过的文字，原文放在旁边。
    - 返回的每个任务都在 UI 线程上完成（`OffThread`），测试用 `HeadlessPlatform.RunUntil` 等。
    - `Covers` 和书中图片共用 `ScaledBitmaps`：后台解码、缩到显示的像素、有预算。
  - 书源：`Online/` 读 Gutendex 和 Standard Ebooks（不登录读公开的最新书目 Atom feed，不能搜索；Patrons Circle 会员用邮箱登录后读 OPDS，可以搜索），回答都当作不可信的读。下载管理：进度、停止、断线续传、放弃卡住的服务器、校验是完整的书。
  - `Reading/ReadingSession` 是一本打开的书：
    - 在 `ExclusiveWorker` 上一次转换并排版一章，预先排好前后两章；
    - 翻过章末进下一章，跳过排不出来的章，跟随链接和目录，后一次移动取代前一次；
    - 位置延迟一秒保存，关书时立即保存；
    - 书签、高亮；书内搜索（`BookSearch`：输入停顿后搜索，给出每处所在的章和前后的词）。
  - 界面：
    - 窗口：侧栏（正在读、全部、读完的、书源，书库搜索）加封面网格，书的详情是模态面板，书源页可以搜索和下载。
    - 阅读界面（`Views/ReaderView`）是纸色的：
      - 标题和工具栏在读起来后淡出，鼠标移动或 Tab 走到按钮时出现，指针在上面或面板开着时不淡出；
      - 工具栏有目录、分页或滚动、搜索、高亮、书签和 “Aa” 设置（字号、纸色/米黄/夜间、字体、两端对齐，默认两端对齐）；
      - 正文断字；书脊写明（或书的语言是）从右往左时从右往左翻页；
      - 目录标出当前所在的一项、打开时滚到它，下方列出书签和高亮；搜索结果里匹配的词加粗；
      - 页脚是页码和本章剩余页数，翻页零分配（页脚写进 `TextBuilder`，位置由一个反复启动的计时器保存）；
      - 搜索的匹配和高亮用 `highlights:` 画在文字下面；
      - 正文里指向书内的链接可以点，读屏能读能按（`links:`）。
    - 书架的格子和卡片用 `Flex`、`Spacer`、`minLines:` 搭成：格子留两行书名和一行作者的位置，高度来自内容，不再手算。
    - 命令行给的文件会被导入，只给一本时直接打开。
  - 测试：
    - 在 Headless 上像用户那样操作整个应用（逐帧检查打开），有快照；
    - `ReaderPerformanceTests` 计时翻页、拖动改大小、预排下一章，两个 soak 检查内存有界、关掉的会话被回收；
    - `CIS_BOOKS_CORPUS` 指向本机的书时逐本打开、翻完、解码全部图片；
    - `walk.cis-automate` 用 `walk.epub`（`Cis.Generators walk-book` 生成的四章小书）在临时书库、离线（`--offline`：书源照没有网络回答）走一遍阅读、目录、链接、书签、设置、搜索、书库和书源。

- **Cis.UI**：`Application` 与 `Window`（承载控件树：布局、保留的绘制、damage、输入路由，可见性与关闭）；`Element` 由 signal 驱动失效，落在设备像素上，测量在大小不依赖子元素的元素处停止，内边距和圆角没设时取控件的默认值（`DefaultPadding`、`DefaultCornerRadius`，可来自主题，背景、边框、阴影和裁剪共用这个圆角），可以有阴影（`Shadow`：画在背景下面、跟随圆角、同 CSS 只画在边界外，自己的 `ClipToBounds` 不裁它，祖先的裁；没设时是控件的 `DefaultShadow`，设成 null 就没有：标准按钮、文本框、下拉框和日期时间字段取主题的 `ControlShadow`，弹出面板、菜单、吐司、对话框和工具提示取 `PopupShadow`），控件可以自己动画（`IsAnimating`、`OnAnimationFrame`：只在画了出来时每帧运行、请求下一帧），`Element.BringIntoView` 让外面的滚动容器在布局后显示它（刚建的也行）；`Box`、`StackPanel`、`Grid`；`Label`（`MaxLines` 限制行数，放不下的部分以省略号结尾；`style: LabelStyle.Secondary` 用主题的次要文字色，禁用时照样变灰（自己设的前景色禁用时不变）；文字可以写进 `TextBuilder`：数字就地格式化、可有另一种字重的段，每帧变的文字零分配）、`Button`（用文字建的按钮比文字宽或高时文字居中，应用给的内容照它说的放；`ButtonStyle.Destructive` 用主题的 `Error` 色填充、字用 `ErrorForeground`，给毁掉东西的操作）、`CheckBox`（与 `Button` 共用 `ButtonBase`：指针、空格和回车按下，无障碍读作复选框和勾选状态；`CheckBoxStyle.Switch` 画成文字在前、末端是滑动圆钮的开关，读作开关）、`RadioButton`（同一组是一个 Tab 停留点，方向键移动并选中，读作单选按钮）、`ComboBox`（弹出按钮：和最宽的项一样宽，没选时显示占位符；按下、空格、回车或方向键在下面（放不下时上面）打开选项的 `Menu`：选中的项打勾、打开时高亮，菜单至少和它一样宽，有菜单的首字母跳转，焦点回到它之后才设选中；读作弹出按钮，选中的项是值，列表是菜单和菜单项；控件函数 `ComboBox(signal, 项, itemText:, placeholder:)`）、`Slider`（上下限、步长，拖动、方向键、Page Up/Down、Home/End，无障碍读作滑块，有值、上下限和增减）、`ProgressBar`（0 到 1 的进度，或来回扫过的不确定进度，读作进度条或忙碌指示器）、`ProgressRing`（圆形的进度：边从顶上按进度画一圈，不确定时一段弧转着伸缩；与 `ProgressBar` 共用 `ProgressBase`，用弧画，转圈零分配）、`Link`（强调色的文字，指针是指向的手，按下先运行应用的处理器再用系统给的应用打开 URL（`Window.OpenUrl`）；夹在别的文字里时带下划线（`Label.Decoration`：下划线或删除线，在字体给的位置）；读作链接）、`NumberBox`（按区域格式显示数字的文本框，末端是上下两半的步进器（按住连续步进）；上下键按步长、Page Up/Down 按十步，值保持在上下限内、按小数位取整；输入的文字在回车或离开时成为值，不是数字就恢复原值；读作文本框，辅助技术能增减）、`Calendar`（月历：一个 Tab 停留点，方向键按天和周、Page Up/Down 按月（加 Shift 按年）、Home/End 到一周的两头，键盘所在的那天（选中的、否则今天、否则月初）在焦点可见时带焦点环，回车和空格选中；上下限外的日子不能选；周从区域的第一天开始；日期总按公历排和写（`Calendar.GregorianCulture`，区域自己的历法不是公历时也一样）；“今天”在窗口打开后由调度器的计时器过午夜时更新；每天读作按钮，名称是完整日期，选中的带选中状态）、`DatePicker`（显示区域短日期的字段，同下拉框那样画：按下、空格、回车、上下键在下面（放不下时上面）打开日历，焦点在日历里，选中一天先关、焦点回到字段再告知应用，Esc 或在外面按下关上、日期不变；和最长的日期一样宽；读作弹出按钮，值是完整的日期）、`TimePicker`（按区域的顺序（`ShortTimePattern`，显示秒时用 `LongTimePattern`）显示时、分、秒和上下午，每部分单独改：一个 Tab 停留点（上次用的那部分），左右键换部分，上下键在本部分内绕回、不进位到别的部分（分按 `MinuteIncrement`，落到它的倍数），数字两位一输、不可能再接一位时跳到下一部分，A、P 或上下午名称的首字母设上下午；没有时间时各部分显示“--”，第一次改从午夜开始；不补零的数字靠着分隔符；每部分读作数值调节，整个读作组；宽度不随时间变）、`ScrollView`、`VirtualList`（按序号：应用给出数目和行；`VirtualList<T>` 跟着 `ReactiveList`，数目是列表自己的、外面改不了，两者共用 `VirtualListBase`）、`FlowDocumentReader`（阅读 `FlowDocumentLayout`：一页或左右两页、滑动翻页（`PageProgression` 可从右往左：一组的第一页在右，下一组在左），或一栏滚动，滚到头后再拉过一段、或滚轮停一下再转，就告知越过了头（`TurnedPast`，应用据此翻到前后的章）；位置是文档偏移，改大小、换模式后不漂移；键盘、触控板、滚轮翻页，选择和复制（拖动选择停在页的左右边缘片刻就翻页，在一栏的上下边缘就滚动，越过边缘越快，都不越过文档的头尾），Shift 加方向键等扩展选区（什么都没选、光标又不在视野里时从显示的地方开始），高亮（`highlights:`，画在选区和文字下面，换一组只重画标记变了的页或栏里画过的部分），`BringIntoView` 翻到或滚到一段文字、不动选区，只读文本输入，无障碍读整章文字）、`Image`（按拉伸方式把位图放进自己的空间）、`Icon`（`VectorIcon`：方格上描边或填充的路径，用 SVG 路径数据写；`Icons` 是自带的 39 个；用周围的文字颜色画，禁用时同文字变灰；线宽在文字旁的大小保持约 1.5 点、更大时随之变粗；有无障碍名称才读作图片）、`Separator`（主题边框色的线，横或竖）、`Card`（主题的表面色、一点宽的边框（像自己给的边框一样占布局，控件可经 `DefaultBorderWidth` 给默认边框）、`Theme.CardCornerRadius`、16 点内边距，自己给的各项取而代之）、`Group`（设置页那样的分组：卡片里一行行，显示着的行之间有缩进的线，上有标题、下有说明；有标题时读作以它命名的组）、`FormRow`（左边标题和较小的说明，右边是它的控件）、`Badge`（胶囊里的短字，只占一行、放不下时以省略号结尾，`BadgeStyle` 中性、强调色、错误色，错误色上的字用 `Theme.ErrorForeground`）、`PageHeader`（页面的粗体大标题、副标题和尾部的操作）、`EmptyState`（没东西可显示时居中的图标、标题、说明和操作）、`KeyValueList`/`KeyValue`（两栏的事实：键是次要色，键栏同最宽的键、至多五分之二宽，值对齐；面板在测量时改了子元素要读的东西就用 `RemeasureNextTime`）、`SearchBox`（搜索用的文本框：前面是放大镜，空着时显示“Search”或自己的占位符，有字时后面有清除按钮，Esc 清空（没字时照普通文本框继续往外传，对话框和弹出层照样关），清除按钮不是 Tab 停留点）、`ToggleButton`（按下后保持的按钮：按下时画成按住的样子、内容用强调色，读作切换按钮）、`SegmentedControl`（几个选项并排在一条轨道里，选中的那个在会滑动的凸起上：各段等宽，放不下时文字以省略号结尾，可以有图标或只显示图标；一个 Tab 停留点，方向键、Home/End 选择，不绕回；读作单选组和单选按钮）、`NavigationList`（侧栏的导航：`NavigationHeader` 分组标题，`NavigationItem` 带图标、尾部计数和可放别的东西的前置位置；一个 Tab 停留点，上下键和 Home/End 跳过标题、隐藏和禁用的项并选中，按下即选中；选中的项用主题中性的 `SelectedFill`（列表有焦点时深一些），图标用次要文字色、选中时同文字色；读作列表，选中的项是选中状态）、`Table<T>`（行由同样几列讲出的 `ListBox<T>`：`TableColumn<T>` 给文字或应用建的单元格、宽度（拖动列头后的分隔条改变，有最小宽度，`Fills` 的列分掉剩下的空间、从显示的宽度开始拖）、对齐、能否排序；列头在 `Scroller` 的头部条里，随内容横向滚动、纵向不动；列合起来比表宽时横向滚动（`VirtualListBase.MinRowWidth`）；按可排序的列头升序、再按降序（`Sort`、`SortChanged`），箭头在文字的另一侧，表格不自己重排，应用排好后重设列表、选中不变；行是一个 Tab 停留点，列头是下一个（左右键、Home/End 移动，空格和回车排序，Option 或 Alt 加左右键调宽，下键回到行，第一行按上键到列头），行里左右键横向滚动；读作表格：列头（带排序方向）在先，再是行和带列序号的单元格；控件函数 `Table(items, columns, ...)` 和 `Column<T>(header, text: 或 template:, width:, fill:, align:, sortable:)`）、`ListBox<T>`（可选中的虚拟列表：单选或多选，选中按项（或 `itemKey`）保存，项增删移动时不变，项被移除就离开选中、在列表告知完变化后再告知应用；方向键、Page Up/Down、Home/End 选一项，多选时 Shift 选一段、快捷键修饰键只移动当前项，空格选中（加快捷键修饰键是增减），快捷键修饰键加 A 全选，回车和双击激活；相邻的选中行连成一片；`selected:` 或 `selection:` 双向绑定）、`SwatchPicker`（几个色块里选一个：选中的外面有一圈它自己的颜色，颜色和背景差不多亮时这圈用次要文字色；放不下时换行，左右键前后、多行时上下键换行；读作单选组，每个色块按名字读作单选按钮；颜色按主题算）、通知（`NoticeStyle` 信息、成功、警告、错误选图标和主题色（主题加了 `Success`、`Warning`），也决定读屏读出的急迫程度；`Window.ShowToast(Toast)` 在窗口底部显示吐司：消息、可选的操作、时长，最新的在最下面、最多同时三个、其余排队，指针或焦点在上面、窗口在后台时计时暂停，有操作的在读屏读窗口时不自己消失，不取焦点、Tab 在内容的最后一站之后到达它，Esc 关掉、焦点回到原处，操作在它关上后运行，读作以消息命名的组、出现时读出（错误立即）；`InfoBar` 是页面里的横幅：按样式着色和选图标，粗体标题、折行的消息、下面的操作，可关闭时有关闭按钮，关上时隐藏、不占位置，用按钮关上时焦点交给后面的东西、绑定的 signal 设回，在显示处打开时读出）、`Popover`（贴着按钮的弹出面板：主题的表面色、边框、阴影，文字用主题的前景色（不继承锚点的），读作以名称命名的组；函数 `Popover(open, anchor, content)` 在 signal 为真时显示，用户在外面按下、Esc、换窗口时关掉并把 signal 设回，每次打开时建、关上时释放，默认取得焦点）、`Dialog`（盖住变暗的窗口、问用户一件事的卡片：标题、说明、应用建的内容（`Body`）、按钮行（应用自己的按钮在前，取消在继续的按钮前）；显示时是模态的：键盘留在里面，在变暗的窗口上按下什么都不做（`CancelsOnOutsidePress` 时取消），读屏只读它、读作以标题命名的对话框，换窗口时不关；焦点先给内容里第一个能取得的，否则给默认按钮；Esc 取消，回车在有焦点的东西不用它时按默认按钮：继续的那个，毁掉东西的（`IsDestructive`，按钮是 `Destructive` 样式）默认是取消，所以回车从不毁掉东西；回答时先关、焦点回到原处，再告知应用（`Confirmed`、`Cancelled`），别的方式关上的两者都不告知；函数 `Dialog(open, title, content:, message:, confirm:, onConfirm:, confirmEnabled:, destructive:, buttons:, ...)` 和 `Confirm(open, title, message:, confirm:, onConfirm:, destructive:)` 在 signal 为真时显示，每次打开时建，用户回答后把 signal 设回，随块离开时不改 signal、块回来时再显示，显示途中焦点移出时运行的处理器把它关了就不往里建应用的东西）、`AskFirst`（原地确认：内容（开始这一步的按钮，设 `asking`）在 signal 为真时让位给问题、取消和继续的按钮；键盘到默认按钮（毁掉东西的是取消），焦点在问题里时 Esc 取消，回答（或应用不再问）时焦点在问题里就回到开始的按钮，再告知应用；问题读作以它命名的组，在不限宽的位置（`Grid` 的 `Auto` 列）不折行）、`Expander`（展开区：标题是箭头、粗体的字和应用放在后面的东西，按下、空格或回车显示或收起下面的内容，内容缩进到与标题的字对齐；第一次显示时才建、收起时保留；标题读作展开三角，辅助技术能展开收起）、`TabBar`/`TabItem`/`TabView`（标签：标签条是一个 Tab 停留点，左右键和 Home/End 选择，按下即选中；可关闭的标签在选中和悬停时显示关闭按钮，关闭按钮、Delete、中键都关闭，选中的先把选择交给后一个（末尾时前一个）再告知应用；放不下时缩到最小宽度（`TabItem.LeastWidth`），再窄就横向滚动并让选中的保持可见；`TabBar.ShowsSelection` 为假时不显示选中（抽屉收起时）；`TabView` 里每个标签的页第一次选中时建、换走后保留、随标签释放，带页的标签只能放在 `TabView` 里；读作标签组和标签）、`Drawer`（抽屉：应用的内容加上沿一条边（`DrawerEdge`：下、上、右、左）的抽屉，标题沿分隔条，上下边是一行、左右边是一列，末尾是开关它的按钮，标题总显示，正文只在打开时显示、第一次打开时建、关上后保留；关上时抽屉就是标题那么长；分隔条拖到标题处关上、从那里往上拖打开并跟着指针，拖动结束时是关着的就保留拖动前的长度，用按钮、分隔条的键、辅助技术或 signal 打开时至少 `MinLength`（默认 120）；窗口变大时抽屉长度不变，内容有最小长度（`MinContentLength`），放不下时标题优先保持可见（按排版时实际给的长度算，在栈里也一样）；标题栏可给长度、背景和内边距（`headerLength:`、`headerBackground:`、`headerPadding:`）；焦点在正文里时收起，键盘留在它的按钮上；建的时候就开着时长度照应用给的，不拉到最小长度；分隔条和按钮读出抽屉的名称）、`Menu`/`MenuItem`/`MenuSeparator`（菜单：项有勾、图标、快捷键文字（`KeyGesture`，Apple 写 ⌃⌥⇧⌘ 符号，别处写 Ctrl+Alt+Shift 加键名）和子菜单；上下键、Home/End 移动（不绕回，跳过禁用、隐藏的项和分隔），右键打开子菜单、左键或 Esc 回到上一层，字母和数字跳到下一个以它开头的项，指针悬停一会儿开关子菜单；子菜单的第一项与它的项对齐；选中后先关整个菜单、焦点回到原处，再运行项的动作；读作菜单和菜单项，勾选的读作勾选）、`MenuButton`（按下就打开菜单的按钮，可有下拉箭头，读作可展开的弹出按钮；`MenuButton(menu: () => { MenuItem(...) }, text:)`）、`Toolbar`（一行命令：里面的按钮按下时不改变焦点（`FocusOnPress` 没设时），Tab 仍逐个停留；放不下时从末尾把命令收起，由末尾的“更多”按钮的菜单代替（按钮是按它的菜单项、勾选照搬，菜单按钮和下拉框是子菜单，分隔线是分隔），不是命令的先缩到最小；收起哪些只取决于宽度和各项要的长度；收起的元素 `IsVisible` 读作 false，由面板在排版时隐藏（`Element.IsPutAway`，与应用设的可见性分开，照样测量；控件也可以自己隐藏（`HidesItself`，同样与应用设的可见性分开），关上的 `InfoBar` 不管应用的可见性绑定说什么都隐藏），有焦点的被收起时焦点交给“更多”；读作工具栏）、右键菜单（通用参数 `contextMenu:`，即 `Element.ContextMenu`：右键或 Apple 上的 Control 加点击（元素看到的是右键，按下的其余部分不再送出）在按下处显示，Shift+F10 或菜单键在焦点处第一行下面（列表在当前行下面）显示，读屏的 Show Menu 在节点下面显示；没有自己的就用最近的祖先的，节点的 Show Menu 也照这个范围；显示前从被问到的元素到菜单的主人逐个告知（`OnContextMenuRequested`），列表和树的行据此先选中自己（已选中时不变），菜单作用于选中的项；关上后释放）、工具提示（通用参数 `toolTip:`，即 `Element.ToolTip`：鼠标停在元素上约 0.6 秒后显示在指针下面（没地方时上面），刚显示过一个时沿着工具栏移动立即换；按下、按键、滚动、窗口失去焦点时收起，指针离开元素前不再出现；按住按钮、触摸、模态之外不显示；禁用的元素也显示；气泡不接收输入（`Popup.PassesThrough`：不被命中、在它上面按下算在弹出层外面、读屏不读），下面的元素不会因此收到指针离开；键盘不显示它（同 macOS 和 Windows），读屏把它读作节点的帮助文字；每个窗口一个计时器和一个复用的气泡，移动不分配）、`TextBox`（`TextBuffer` 模型：选区、组合文本、可合并的撤销步骤；`IsInvalid`（表单认为不对：边框和焦点环用主题的 `Error` 色，下拉框也有）；输入法、按键绑定、指针选择（双击选词、三击选段）、剪贴板、密码与只读、单行横向滚动与多行换行、光标闪烁只在变化时出帧）；命中测试、指针捕获、焦点与 Tab 导航（Tab 移动的和代码给的焦点（`Focus()`、`autoFocus`、`focused:`）都滚到可见处，指针按下的不滚），按键事件能问快捷键（`KeyEventArgs.IsShortcut`，按平台的约定）和按键是否送往正在接收文字的元素（`IsTextInputActive`），窗口和应用的调度器（`Window.Dispatcher`、`Application.Dispatcher`，即平台的），窗口的缩放比例（`Window.Scale`，可跟踪），读屏的通知（`Window.Announce`，只在有人读窗口的树时发出），应用图标（`Application.Icon`：不在 bundle 里运行时显示的图标，启动前设好就从一开始显示；带着自己图标安装的应用（`IPlatform.HasInstalledIcon`）保留系统画的那个），打开文件（`Window.OpenFilesAsync`），`GotFocus`/`LostFocus` 事件（焦点移动、窗口得失焦点时触发，元素因移除、隐藏、禁用而失去焦点时不触发，同网页；处理器再移动焦点时以它为准）；无障碍树（有角色的元素是节点，面板让位给子元素，叶子角色把内容读作名称；列表的行换了项就是新节点；变化在显示处通知，边界每帧通知一次；没人读之前不建也不通知）；主题（窗口或元素级；默认外观是中性、紧凑的当代风格：13 点正文，白（深色下近黑）的底，更安静的 `Muted` 面（侧栏、轨道、示例的舞台），一点宽的淡分隔线 `Border` 和稍深的控件边框 `ControlBorder`，控件的轻阴影和浮层的阴影，卡片圆角 12；按钮的字是中等字重（`ButtonFontWeight`，无边框的按钮除外），悬停和按下是叠在填充上的半透明色，禁用是半透明（`DisabledOpacity`、`Theme.Disabled`，上面的字和图标经 `Element.DisabledContentForeground` 一起淡），焦点环 3 点宽、强调色的淡色，控件圆角 8、内边距 12×8，毁掉东西的按钮填 `ErrorFill`；前景、次要、强调、错误、成功、警告色在底、表面和 `Muted` 上对比度都不低于 4.5:1，强调和错误色上的字也有下限，`ThemeTests` 守着；窗口默认跟随系统的浅色或深色外观，`Window(theme: scheme => ...)` 由系统外观算出窗口主题（系统切换和它读的 signal 变了都重算）；`Theme.ColorScheme` 说主题是浅是深，应用设了窗口主题时标题栏、窗口按钮和附着的对话框按它画，`Window.Appearance` 可以另给（Books 读书时按纸色给））；窗口的安全区（`SafeArea`，可跟踪）和 `ExtendsIntoSafeArea`；窗口按内容定大小（`SizeToContent`：打开时、第一帧前按内容要的宽、高或两者定窗口大小，之后不再跟着变，macOS 上随之重新居中）；弹出层（`Window.ShowPopup`、`Popup`：画在窗口内容之上、锚点旁边，下面放不下就放上面并截到可用的高度，可与锚点同宽；先于内容命中和绘制，主题和文字颜色取自锚点；在外面按下或滚动、Esc、窗口失去焦点时关闭（`lightDismiss`），锚点被移除、隐藏、禁用或窗口关闭时跟着关；取得焦点的弹出层打开时是模态的（这是弹出层自己的，不改元素的 `IsModal`），关闭后焦点回到原处；几个模态一起关掉、移除或隐藏时，焦点沿各自打开前的位置回到最外面那个之前的地方；弹出层可以再开弹出层；可以沿锚点的边偏移（`offset:`，子菜单这样上移自己的内边距）；可以盖住锚点（`PopupPlacement.Over`，按它要的大小盖住锚点在窗口里的部分，锚点是窗口内容时盖住内容排版的整块区域，对话框的遮罩这样用）；弹出层可以是锚点的一部分（`holdsAnchorFocus`，下拉框的列表这样）：焦点在里面时对应用来说锚点仍有焦点，进出时不告知它失去和得到焦点、焦点绑定不变，焦点去了别处才告知失去，同原生的弹出按钮；因树的变化而关闭时 `Closed` 在投递的工作里告知，不在元素离开树的途中运行应用代码；也可以不要锚点、显示在窗口自己上面（窗口内容排版的区域里，贴着放置方式说的边，跟着窗口大小，取窗口的主题，内容换掉、热更新都留着，直到关掉或窗口关闭；在锚点旁的弹出层之上），吐司这样用；没有模态时 Tab 依次走过窗口的内容和不让输入穿过的弹出层（按打开的顺序），焦点进了不取焦点的弹出层、它关上时焦点回到原处；只在窗口之内，不是单独的系统窗口；布局审查、描述、自动操作的 `elements` 和 DevTools 的元素树都含弹出层）；控件函数（`Cis.UI.Markup`：每个控件一个函数，自己的参数后接同一组通用参数，由 `tools/Cis.Generators` 的 `markup-functions` 生成；函数名遮蔽同名的控件类型，C# 在 `is not X`、`or` 模式、switch 分支和 `case X:` 里会把它解析成函数（CS0428），要写全名，`is X`、`as`、强制转换不受影响；`content` 块按顺序建子元素，`Show`、`Switch`、`For` 在兄弟之间保持位置，事件是回调参数（`onClick`、`onPointerDown`、`onPointerEnter`/`onPointerLeave`、`onKeyDown`、`onLostFocus`、`onCancel` 等），外观用 `style:`（`ButtonStyle`、`TextBoxStyle`、`CheckBoxStyle`），`autoFocus` 在最外层的块建完后取得焦点，`focusOnPress: false` 让按下这个元素不改变焦点（工具栏按钮，Tab 仍能走到），`focused: focus.Is(value)` 把焦点和一个 signal 的值绑在一起（signal 设成这个值就取得焦点，没建出来的建好后取得；焦点怎么移动 signal 都跟着变，移到没绑定的元素、元素被隐藏或移除时变回默认值，窗口退到后台时不变），`TextBox` 的 `selectAllOnFocus` 在取得焦点时全选（点击仍把光标放在点击处），布局和外观参数（大小、边距、对齐、圆角等）都可给固定值或 signal，绑定的值在不追踪、不归属的上下文里应用（控件因此触发的处理器照应用自己的代码运行：读到的 signal 不让绑定重跑，建出的元素不归绑定），双向绑定的值控件取不到时（滑块的上下限和步长），控件持有的值写回，`UseTheme()` 是块所在的主题，`Themed(t => ...)` 是按它算出、随它更新的值（`background: Themed(Palette.Sidebar)`），`UseWindow()` 是块所在的窗口，`Paint` 自绘，`Clock` 提供帧时间，`Animate(() => 目标, 时长, 缓动)` 是随目标移动的值（数字、颜色，或给出插值的任意类型；底下是 `Animation<T>`，缓动 `Easing` 同 CSS 的 cubic-bezier）：从当前值出发走完整个时长，目标变了的下一帧就开始动、离终点不到半帧的那一帧显示终点，只在移动时每帧运行、零分配，随建它的块停下；它自己会停，所以不算一直在动的动画，自动操作的 `settle` 等它走完，`DescribeFrameRequests` 列出它，`Load(() => 键, (键, token) => 加载, 初始值)` 是块按键异步加载的数据（底下是 `Resource`，随块释放，窗口打开前建的在窗口打开时才开始加载），`OnCleanup` 在块建的东西被移除（分支、项、元素换掉或销毁，窗口关闭）时清理组件自己开始的事，块外调用抛异常）；每个窗口一个 `Recycler`，每帧的事件处理器放在复用的数组里（动画开始停止不分配），稳定状态下整帧零分配；移走的子元素先从父元素里拿掉、告知父元素，再离开窗口，所以离开时运行的处理器可以改动或销毁父元素；`Grid` 里跨 Fill 轨道的子元素按轨道的空间测量（同 WPF）；`Flex`（同 CSS 的 flexbox：方向、换行、主轴分布、交叉轴对齐、子元素的 `grow:`、`shrink:`；排列时只重测沿主轴长度变了的子元素，横向按测量时的空间；收缩不短于子元素的最小内容长度，用 `Element.MeasureLeast` 量（同 CSS 的 min-content：标签不在词中间断开、尺寸不截到给的大小、滚动视图沿滚动方向算零、以省略号结尾的标签照旧能缩））和 `Spacer`，`StackPanel` 是 `Flex` 的预设（默认竖排，子元素默认不收缩，与原来的栈逐个位置相同，`StackPresetTests` 拿原算法在随机树上比较），`Label` 的 `minLines:`，`VirtualList` 不给行高时按建出的行里最高的那个，`For` 和 `VirtualList<T>` 接 `ReactiveList` 时照它的变化逐项增删、移动、重绑（插一项只建一项、只重绑序号变了的行，行换了序号就换无障碍节点），`itemKey:` 给出项的键（同一序号的行显示了另一项时是新的无障碍节点），`SplitView`（两个窗格和中间的分隔条，左右或上下：拖动、方向键、无障碍增减，窗格有最小长度，分隔条在窗格放不下时也不出界，读作 splitter；`fixedPane: SplitPane.Second` 让位置是第二个窗格的长度，改变大小时它不变，多出的给第一个，抽屉这样用；`onDraggingChanged:` 告知拖动的开始和结束，之间的位置是同一次拖动的各步），`TreeView`（应用按序号给出显示的项、层级和是否展开的大纲：只建看得见的行；一个 Tab 停留点，方向键选中、展开、收起、进出，按三角或双击请应用展开收起；选中双向绑定，选中换到另一项（用户或应用）时滚到它；`onHover:` 告知指针在哪项的行上；读作树和带层级的项，辅助技术能展开收起），元素的指针形状（`cursor:`，子元素没设时沿用，拖动时保持按下处的），`Clock` 只在运行时处理窗口的帧（停了不算在每帧运行的东西里），`ScrollView` 的 `minContentWidth:` 和 `ContentShrinks`（横向滚动时内容和视口一样宽，能缩的缩到最小内容宽度，再窄才滚动，标签条这样用），`ScrollView` 和 `VirtualList` 的 `followEnd:`（滚到底时跟着新内容走，日志、控制台用），滚动条照系统的样式（叠加的停下一秒后淡出，一直显示的占一条轨道）；无障碍的链接角色（`FlowDocumentReader` 的 `links:`、`onLinkActivated:`）和选中状态（`accessibilitySelected:`），没有文字的 `Label` 不进无障碍树；布局审查和描述（`Window.AuditLayout`、`DescribeLayout`）、请求帧的原因（`DescribeFrameRequests`）、`WindowDriver` 和自动操作服务（`Cis.UI.Automation`），见“Agent 怎么验证界面”；开发者工具的快捷键（`DeveloperToolsShortcut`：Apple 的约定下 ⌥⌘I，别处 Ctrl+Shift+I 或 F12），应用设了 `Application.DeveloperTools`（`IDeveloperTools`）时窗口在元素之前拿走它，文本框有焦点也一样，按住只打开一次；分析器读的标记 `[RequiresContentBlock]`、`[ContentBlock]`；`SystemFontSource` 把平台列出的已安装字体和回退列表接到 Text 的 `IFontSource`。

路线图进度：1.1、1.2、1.3、1.4、1.5、1.6、1.7、1.8 已完成（1.8 的拼音输入法和 VoiceOver 已手动检查，日文输入法等几项还没查，见路线图）（1.4 的冒烟运行、soak 和窗口端到端测试在 CI 上也通过）；1.9 进行中：CPU 渲染器提速、基准进 CI、NativeAOT 发布 Gallery 已完成（本机和 CI 上的冒烟运行都通过）；压力测试和长时间运行测试已实现（控件树模糊测试、各缓存超出上限的测试、Gallery soak），在 JIT 和 Metal 下跑过 60 个周期的 soak，以 0 退出（`vmmap` 显示常驻内存的增长只是共享的只读代码页，没有原生泄漏），CPU 渲染器和 NativeAOT 下的完整 soak 也通过，堆快照显示托管堆的慢涨是复用缓冲区长到最大容量（不同次运行的起点不同，差在字形图集页面，原因待查）；崩溃处理已完成（失败后不再调用应用、告知一次、记进系统日志、`Run` 重新抛出）；复杂文字的整形器已全部移植（泰文、老挝文、高棉文、缅甸文、印度系文字、USE），本机与 HarfBuzz in-house 测试全部一致（缺必需表的字体按设计拒绝）。发布预览版挪到 1.10 之后。1.10（API 与代码质量：声明式写法、WPF 式命名、Solid 式 signal、面板加 flexbox）进行中：语法已定为函数写法（路线图 1.10 第 1 项），`.cis` 暂不做；控件函数、`Show`/`Switch`/`For`、`UseTheme`、`Paint`、`Clock`、事件回调参数、模态元素（`modal:`）、`CheckBox`、`Slider` 和 `ProgressBar` 已实现，Gallery 已改用它们并重组为侧栏导航的多页，新增仿提醒事项的待办示例 `Cis.Todo`（为它加了指针进出和按键回调、按钮/文本框/复选框的样式，修好了悬停在树变化时不更新和 `Grid` 在无限宽度下测量后 Fill 列不再分配空间的问题），流式修饰方法已删除；分析器在 1.12 第 5 项做完；`StackPanel` 成了 `Flex` 的预设（第 4 项），`Animate` 做了第 6 项，第 3 项已做：异步数据（`Resource`、`Load`，DevTools 的详情和 Books 的书内搜索改用它）和可观察集合（`ReactiveList`，`For` 和 `VirtualList<T>` 逐项跟着它变，Todo、Books、DevTools 改用它；store 就是字段为 signal 的普通类，`[State]` 生成器先不做），退出条件里的示例：计数器 `Cis.Counter`、表单 `Cis.Form`、设置页 `Cis.Settings` 都已做（设置页路上修了 `Flex` 的最小长度：原来按钮会被挤成两行）。1.11（电子书示例 `Cis.Books`）进行中：第 1 到 8 项都已做，退出条件已对照；跨章的高亮按设计不做（选区在一章的文档里），两个书源的下载还要在应用里手动各取一本，见路线图。1.12（Agent 体验）：第 1 到 7 项都已做（布局审查和描述、统一的驱动、真实窗口的自动操作和三个示例的 walk 脚本、`Flex`、分析器、诊断、本节“Agent 怎么验证界面”），路上发现的无障碍问题（链接、选中状态、空标签、右键、滚动条样式）一并修了，三个示例有了图标、发布成签好的 `.app`；`StackPanel` 已改成 `Flex` 的预设。1.13（开发循环：自动化协议、热更新、目标窗口上的调试层、用 Cis 写的 DevTools）进行中：第 1 项（元素 id、结构化的 `elements`/`element`、推送事件）、第 2 项（热更新，三个示例在 `dotnet watch` 下验证过）和第 3 项（目标窗口上的调试层：高亮、闪烁、拾取）已做，第 4 项（DevTools 应用 `tools/Cis.DevTools`）已做：元素树（可查找）、详情（盒子图、属性、绑定）、控制台、事件日志、性能、帧时间线、拾取、闪烁，在 Headless 上连同一进程里的目标应用测试，有自己的 walk 脚本和图标，NativeAOT 发布零警告；为它在 Cis.UI 加了 `SplitView`、`TreeView`、树的无障碍、指针形状；在 Books 上用它查出停了的 `Clock` 仍算作每帧运行（已修）；之后（用户提出）DevTools 改成在应用里按 ⌥⌘I 弹出：开发构建自动在私有 socket 上服务，快捷键在单独的进程里启动 DevTools 并调到最前，自动操作加了 `stopping` 事件（最后一个事件，说明应用是退出还是失败），DevTools 据此跟着应用关闭或留下。1.14（自带的控件库）进行中：第 1 到 4 项的控件已做（图标、分隔线、卡片、分组、页面标题、空状态、徽标、键值列表、搜索框、分段控件、切换按钮、可选中的列表、侧栏导航、色块选择），第 5 项（`Toolbar`，放不下的命令收进“更多”菜单）、第 6 项（`Popover`、菜单、菜单按钮、右键菜单、工具提示，下拉框改用菜单）、第 7 项（`Dialog`、`Confirm`、`AskFirst`，按钮的 `Destructive` 样式，盖住锚点的弹出层）和第 8 项（`Expander`、`TabBar`/`TabView`、`Drawer`，`ScrollView.ContentShrinks`）和第 9 项（`NumberBox`、`Calendar`、`DatePicker`、`TimePicker`）和第 10 项（`Table`、`Toast`、`InfoBar`、`ProgressRing`、`Link`）已做，新的无障碍角色（单选组、切换按钮、工具栏、标签组和标签、展开三角、数值调节、表格和表格行、单元格、列头）、动作（显示右键菜单）、帮助文字和读屏的通知（`Announce`）已加到平台、macOS 的桥和 WindowTests（都已在解锁的屏幕上通过）；第 11 项已做：Todo、Settings、Books 和 DevTools 改用这些控件、删掉各自拼的那份（为此 `NavigationItem`、`TabItem`、`SegmentedControl` 的选中可以是一对读和写，经应用自己的步骤）。第 12 项已做：Gallery 改成 49 页、十组的控件目录（侧栏 `NavigationList` 加 `SearchBox`，每页有样式、状态、键盘和读屏说明，每页有重绘预算），路上修了分段控件按整点要宽度、数字框的步进器按给的高度定箭头大小。路上修了虚拟列表在行按像素取整后变窄、文字多折一行时布局来回振荡；窗口在一帧的处理器里被关掉后这一帧不再往下做；子元素加入窗口时抛异常不再弄坏面板（`InsertChild` 先告知面板再加入窗口）；模态弹出层在焦点为它落定前就关掉时焦点回到打开前的地方；双向绑定的写入只在用户改变时运行（绑定把读到的值设给控件时不转发）。 1.15（当代的外观）已做：框架的默认主题改成中性、紧凑、靠色调分层的样子（13 点正文，`Muted`、`ControlBorder`、`ControlShadow`、`PopupShadow`、`SelectedFill`，控件的阴影是 `Element.DefaultShadow`），Gallery 换成叠加标题栏、铺到顶部的侧栏和一节节的舞台，Todo、Settings、DevTools 从主题取色，快照重画并逐张看过。
