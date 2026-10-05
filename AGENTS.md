# Project Memory - LanStartWrite.Inkcanvas

## Critical: This is a Jalium.UI project

**THIS IS NOT WPF. THIS IS NOT WinUI. THIS IS NOT Avalonia.**

This project uses **Jalium.UI** framework. All UI code, markup, and patterns must follow Jalium.UI conventions.

---

## Critical: 墨迹引擎是 Dusk，以闭源 SDK 引入

自 2026-09-23 起，本项目的墨迹引擎是兄弟仓库 `C:\git\ink\Dusk`，**以闭源 SDK 形式**进入：

| 事实 | 位置 |
|---|---|
| 唯一墨迹承载面 | `CanvasSurface`（应用侧一个类）**里面** `new JaliumInkCanvas()`；两块画布（屏幕批注与白板）各持一份 `CanvasSurface`，塞进各自 `.jalxaml` 的 `InkHost` |
| 包从哪来 | `C:\git\ink\Dusk\sdk\build-sdk.ps1` → 单程序集 `Dusk.dll` → `C:\git\ink\dusk-feed\` |
| 源从哪读 | `NuGet.config` 里的 `dusk-sdk` 源；**本仓库里没有 Dusk 源码，也不许加 ProjectReference** |
| 引擎文档 | `C:\git\ink\Dusk\docs\`（仅本地保留，未入库）；公开 GPL 源码仓见 Dusk 的 `PackageProjectUrl` |

三条不要碰的规矩，都是这次迁移用实测换来的：

1. **不要在 `.jalxaml` 里写 Dusk 的类型名**。引擎类型只出现在 code-behind。这样万一日后把混淆保留面从"全 public"收窄成"契约闭包"，应用侧零 diff。
2. **不要再往墨迹层加反射补丁**。本项目原先有 ~600 行围着 `Jalium.UI.Controls.InkCanvas` 打的补丁（反射取 protected `DynamicRenderer`、反射改私有 `MinPointDistance`、等距加密补点、探测喂点入口、DispatcherTimer 手搓激光淡出）——全部已删，Dusk 内核对这些都有原生对应物（`InkInputProfile` 按设备档位、`StrokeKind.Laser` + 覆盖层淡出、`GetIntermediatePoints` 直连湿墨、`Metrics` 埋点）。加回来就是重新制造上游版本依赖。
3. **`JaliumInkCanvas.Dispose()` 必须显式调**。Jalium 不代调、类型无终结器；漏掉且 Document 被外部持有会留住整棵墨迹视觉树。现有做法：两个窗口的 `Closed` 里各调一次 `CanvasSurface.Dispose()`（它内部再调引擎的 `Dispose`）。

行为以 Dusk 语义为准，不还原旧手感（用户明确要求"应用侧是墨迹系统重构，不追求完全还原功能"）。当前与旧版的已知差异与当前事实：

- 橡皮有两种，由橡皮二级菜单选：**面积擦**＝引擎点擦（一笔可能被切成几段），**笔迹擦**＝整笔摘除（`InkEditingMode.EraseByStroke`）。选择落盘在 `AppPreferences.EraseMode`，半径只在选择面积擦时给出（笔迹擦用不到它，那一行直接隐藏而不是留个假滑块）。
- **清空**在二级菜单里，需二次点击确认（3 秒超时回弹）。
- **撤销/重做已接**：`AnnotationOverlayWindow` 自建 `InkHistory` 挂到文档上，工具栏两个按钮的可用态由 `Document.Changed` → `HistoryStateChanged` 驱动。一次擦除拖拽＝一步撤销（历史批开在 Dusk 的 `InkCanvasCore` 手势边界上，不在应用侧）。
- 激光笔**不进文档**、总 600ms 淡出（旧版是 600ms 停留 + 600ms 淡出），并带"亮芯 + 外扩晕"：光晕的宽度倍数与不透明度比例定在 Dusk 的 `InkGlow.For(kind)`，宿主只负责画，不自己决定观感。
- 设置页的墨迹区原有 6 项，其中 4 项（平滑等级、最小采样点距、实时采样通道、倾斜数据采集）在 Dusk 上没有注入口（内核每次落笔按设备类型自己覆盖采样档位，见 `InkCanvasCore.BeginGesture`），已下架而不是留成空壳；保留的是画笔粗细与压力感应。

### 笔锋（2026-09-24 落）

引擎侧的笔锋本来就有（`StrokeTipParameters` 描述符表 / `StrokeTipPreset` 预设向量 / `StrokeTipSettings` / `StrokeTipProfile` 兼容枚举）。这一步做的是**把它变成用户能用的东西**：预设可选、参数可调、存得下来、看得见效果。

| 事实 | 位置 |
|---|---|
| 全应用唯一一份笔锋状态 | `InkTipOptions`（app）：一个 `StrokeTipSettings` + 当前档位标识 + 「我的笔锋」 |
| 参数面板（18 行滑杆） | `StrokeTipEditor`：**整块从描述符表生成**，一行参数都没手写 |
| 试写区 | `SettingsWindow` 里一台真的 `JaliumInkCanvas`，读同一份设置 |
| 快捷选档 | `PenSecondaryMenuWindow` 的「笔锋」下拉（内置七档 + 自定义） |
| 推到画布 | `AnnotationOverlayWindow.ApplyTipOptions` → `InkTipOptions.ApplyTo(_surface.TipSettings)` |

几条换了设计也换不回来的判断：

1. **画布那份 `TipSettings` 是"被推过去的"，不是真相来源。** 应用的真相在 `InkTipOptions`；推的方式是引擎的快照往返（`CaptureSnapshot` / `ApplySnapshot`，按参数名对齐、批量写）。这样"改成什么样"只有一处可读，而参数表将来增删也不会让旧档对不上号。
2. **自定义档位的标识一律带 `custom.` 前缀**（`AppPreferences.CustomPresetIdPrefix`）。这保证它不可能与内置七档撞名 —— 否则存档就能绕过引擎那条"内置不可覆盖"的规则，把所有使用者的手感一起改掉。
3. **参数面板的分组是应用侧唯一的手写信息**（`StrokeTipEditor.Sections`，按稳定标识归栏）。引擎的参数表是扁平的（顺序即预设向量顺序，不能动），所以分组只能在这儿；漏归类的新参数会落到末尾的「其它」栏，**不会从界面上消失**。UiSmoke 有一条 `滑杆数 == StrokeTipParameters.All.Count` 的断言守着"引擎加了参数而界面没跟上"这件事。
4. **`.jalxaml` 里一个 Dusk 类型名都不出现**（规矩 1）：参数面板在 code-behind 里生成，标记里只有一个空容器 `TipParameterSections`。
5. **试写区必须显式 `Dispose()`**，与 `AnnotationOverlayWindow` 同一条理由（Jalium 不代调、类型无终结器）。
6. **荧光笔与激光笔不受笔锋影响**（等宽几何不读压力）。笔菜单里那一行**灰掉并写一句原因**，而不是像橡皮菜单那样藏起来 —— 浮窗的位置是按旧尺寸算好的，藏一行会让它跳一次；灰掉则零布局变化。
7. **速度那三项（`velocityInfluence` / `velocityReference` / `velocityWindowPoints`）刻意不属于预设作用域**（引擎的规定：需要标定过的毫秒时间戳，不该因为切档位被关掉），但**会随当前取值一起落盘**。本应用的时间戳在 Jalium 适配层由 `StylusBatchTiming.Stamp` 按毫秒摊开，所以这一档是可用的。
8. **数组进 `PreferenceSnapshot` 会破坏"存盘再读回来相等"那条断言**（record 合成的 `Equals` 对数组按引用比）。所以 `TipValueVector` / `TipPresetRecord` / `TipPresetCollection` 是**显式按值比较**的类型，共用 `TipValue` 那对比较/哈希助手。加新的数组字段时照抄这三者的写法，别直接放 `double[]`。
9. **档位归属靠"取值反查"而不是记忆**：任何参数一变就重认一遍（`FindMatchingPresetId`），认不出任何一档就落到「自定义」。所以界面不会出现"档位显示毛笔、参数早就不是毛笔了"。程序化套档时会压住这次反查（`_suppress`），因为两个档位取值相同时反查会认到先登记的那个。
10. **笔菜单的档位下拉不缓存一份状态**：它读 `InkTipOptions` 显示、把用户的选择发出去（`TipPresetChanged` → 宿主转交）。档位不像颜色 / 粗细那样在本窗口留副本 —— 设置页也在改它，留副本就是两个真相。

笔锋的塑形算法一行都没在应用侧重写，也没在这里测 —— 那是引擎自己的探针（`Dusk.KernelProbe` 的七档压力剖面表）的事。UiSmoke 只钉"应用侧这一层接线没断"：选档写到设置、微调掉成自定义、存/删自定义档、描述符面板行数、读档把自定义档装回库里、以及换档之后**画布的 `TipSettings` 晚一拍跟上**。

引擎版本与 SDK 线：`sdk/build-sdk.ps1` 每次改动后升 `1.0.N`（同版本禁覆盖），三门（元数据面比对 / 消费面编译 / 包内容审计）全绿才投放 feed；应用侧再改 `PackageReference` 版本号。Dusk 侧的 `tools/check.ps1` 十二项性能门槛里八项是墙钟时间，本机同一指标四轮实测在 205–771 毫秒之间摆动（771 那轮当场红），三条分配门槛则四轮字节不变 —— 把它当"这台机器当下忙不忙"的读数看，红了一定要复跑再结论。

混淆是**轻档**（public 面全保名，只改不可见名字 + 加密字符串），实测数字与升档通路记在 `Dusk/sdk/obfuscar.xml` 顶部；这一档的实际保护来自单程序集合并与不投 pdb/源链接/xml。

---

## Critical: 控件层是 FluentJalium（Astra），以源码直引

自 2026-09-24 起，本仓库**不再有自己的一份 Fluent 主题层**。原先的 `Themes/Fluent/`（10 个 `.jalxaml`，1,067 行 —— 其中 `FluentTheme.jalxaml` 那份合并清单运行时根本不装载）与四个自建控件类型（`FluentToggleSwitch` / `FluentNavigationItem` / `FluentSettingsRow` / `NavigationIndicatorAnimator`，310 行）整体下架，改由兄弟仓库 `C:\git\Jalium\FluentJalium` 提供。

| 事实 | 位置 |
|---|---|
| 怎么引入 | `LanStartWrite.Inkcanvas.csproj` 里 `<ProjectReference Include="..\..\..\..\Jalium\FluentJalium\src\FluentJalium\FluentJalium.csproj" />`。**源码直引**，不走 feed —— Dusk 那套版本仪式是为闭源+混淆建的，这里没有那个理由 |
| 怎么装 | `Program.cs`：`RenderContext` → **`ThemeLoader.Initialize()`** → `new Application()` → `FluentThemeManager.Apply(app, variant)` → **然后**才准构造任何控件。`Apply` 晚于控件就会读到旧排版表（库里 spike/TypoProbe 量过） |
| 应用侧还剩什么 | `FluentTheme.cs`（把偏好翻译成库的主题变体 + 两项应用自有 token）、`Themes/AppTokens.jalxaml`、`Themes/AppControls.jalxaml` |
| 标记里的命名空间 | `xmlns:fluent="clr-namespace:FluentJalium.Controls;assembly=FluentJalium"` |
| 深浅与高对比 | 全部由 `FluentThemeManager` 决定；它改的是**已发布的画笔实例的颜色**，所以 `{StaticResource}` 消费者能跟着翻 —— 这条和本仓库旧实现是同一个设计，不是巧合，是前提 |

`ThemeLoader.Initialize()` 这一行以前没有也照样跑（应用的 `.jalxaml` 是编译期生成的），但库的字典是**运行时用 XamlReader 解析**的，缺了它就是在未初始化的加载器上解析。

### 换层实测换来的判断，别改回去

1. **派生控件不保证命中隐式样式。** `RadioToolToggleButton : ToggleButton` 拿不到 `TargetType="ToggleButton"` 的隐式行，必须显式点键（现在点的是应用自己的 `ToolToggleButtonStyle`）。库自己的派生控件也一律这么做，附带注释说明原因。框架类型（`Slider` / `RadioButton` / `ComboBox` / `Button`）的隐式命中已实测有效。
2. **别拿 `GetStyle("Default*Style")` 判"命中没有"。** 隐式行是 `BasedOn` 出来的**另一个 Style 实例**，按对象身份比必然红（踩过）。要么验模板部件名 —— `SliderContainer` / `RadioRing` / `HighlightBackground` 这三条在 UiSmoke 里守着笔菜单那三个控件；要么验可观测的几何与色阶身份（工具栏那六颗走的是后者，见下条）。注意 `ComboBox` 的盒子模板里没有 `Pill`，那是"下拉项"的模板，未展开时根本不建 —— 第一次就踩在这儿。
3. **浮动批注栏那六颗钮不是 `AppBarButton`。** 第一次换层时按名字对号入座换了 `AppBarButton` / `AppBarToggleButton`，当场就是错的：那一族是命令条上"图标 + 下方标签"的 **68x64** 按钮，`IsCompact` 只是把标签收起来，内层边框仍然留着 22 DIP 的标签带（库里 `AppBarButtonInnerBorderCompactMargin = 2,6,2,22`）—— 于是整条明显过长、**选中实底只盖到上面一块**。批注栏要的 40x40 图标居中、未选透明、选中整块铺 accent，对应的是 `Button` / `ToggleButton`：库里 `ToggleButtonBackgroundChecked` 就是 `AccentFillColorDefaultBrush`、`ToggleButtonForegroundChecked` 就是 `TextOnAccentFillColorPrimaryBrush`，与旧手写模板同一套色阶。样式在 `Themes/AppControls.jalxaml` 的 `ToolActionButtonStyle` / `ToolToggleButtonStyle`（40x40 方格 + 清内边距；切换钮未选那一半换成 Subtle 阶梯，因为它默认是带边框的实体按钮底）。**换层是按用途挑控件，不是把类型名换掉。**
   附带一条：库的 AppBar 那一族不写 `FocusVisualStyle`（对 `Button` / 导航项都写了）。本应用现在不走它了，焦点环由 `ButtonLayoutStyle` 直接带进来；但谁要用 `AppBarButton` 做命令条，得自己补。
4. **库的指示条走的是 WinUI 曲线**：`MoveTo` 会先把新目标写进**基值**再用动画盖上去，且 `top` 一路先伸到目标那一头、高度再跨住整段距离收回到 16。于是旧那条"选中瞬间读到的还该是起点"的判据不成立了 —— 时钟走过第一格之前读到的就是基值。现在钉的是"两条动画时钟都挂着"（库在不动画那条分支上是直接落值、不挂时钟的，所以这就是"没传送"的充分证据）。**"续起的起点取的是当前显示值"这一条本套 320ms 步进量不出来，没有当成已经验过**（试过按高度采样，三轮里红过一次，已撤）。
5. **库的 `FluentNavigationView` 不在窗口高度变化时重算指示条**（实测：停在 637.43，页脚项已在 717.43）。宽度变化会走它自己的 `AdaptPane → InvalidateMeasure` 因而跟着走，高度变化没有那条路。UiSmoke 现在如实打一条 SKIP 并改验"落点来自当前布局、不是缓存行高"。**这条也该往库里提。**
6. **图标走 `FontIcon` + 显式 `FontFamily="Segoe Fluent Icons"`。** `SymbolIcon` 在这个运行时不暴露 FontFamily，被框架钉死在 `Segoe MDL2 Assets`（Win10 形状），且 764 格里 120 格画不出墨。码点一律取自库的实测表 `FluentJalium/spike/GlyphInkProbe/glyph-ink-symbol.csv`，不许凭记忆写。当前七个：`E7C9` 鼠标 / `E76D` 笔 / `E75C` 橡皮 / `E7A7` 撤销 / `E7A6` 重做 / `E713` 设置 / `E786` 白板，`ink` 均 > 0；
   另有 `E8B3` 选择（白板里那颗鼠标钮的替代形状，ink=401）。`EF20` Marquee 与 `EDA4` Touchscreen **ink=0**，看着对却画不出墨，禁用。**不要给图标设本地 `Foreground`** —— 一设就压住库 `IconInk` 那条活绑定，选中态"白字在 accent 上"当场失效。
7. **量导航面板宽度要先关掉动画。** `PART_PaneRoot` 的宽度带 0.2 秒过渡（读 `SplitViewPaneAnimationOpenDuration`），"下一拍就该读到 48"是道时序题 —— 实测三轮里红过一次。现在那三步在 `ReduceMotion=true` 下量，两态真的换了与否由 `IsCompact` 与 `PART_Label` 折叠那两条管。
8. **库没有的就继续自实现**（用户定的范围）：九色画笔色板 `PenColorSwatchStyle`、两个实体浮层表面 token（`ToolbarSurfaceBrush` 白 / `#2C2C2C`，`FlyoutSurfaceBrush` `#F9F9F9` / `#2C2C2C`；WinUI 的对应物 `FlyoutPresenterBackground` 是亚克力，本应用刻意不用，所以也不能借那个键名）、`FlyoutPlacement` 的原生坐标定位、`RadioToolToggleButton.Reactivated`、四个窗口的分工（Design.MD §1）。应用侧的 `HelperTextStyle` / `SectionTextStyle` / `SettingsCardStyle` 是**基于库的键往上加**的三行扩展（库按 WinUI 原样发布尺度，不替宿主定辅助文字颜色与卡片行距），不是第二套尺度。

UiSmoke 现状：**381 条连跑全绿 0 失败**（队列在更后面的 PDF 抖动上中止，见视频展台那节），另 1 条 SKIP（`dotnet build tools/UiSmoke/UiSmoke.csproj -c Debug -p:OutputPath=bin/Verify/` 后直接跑 `tools/UiSmoke/bin/Verify/LanStartWrite.Inkcanvas.UiSmoke.exe`）。
设 `LANSTARTWRITE_PDF_SAMPLE=<某个.pdf>` 才会跑 PDF 那组端到端；不设就自己找，找不到如实 SKIP。
导航动画那组里 `Retargeted animation settles...` / `A live intermediate frame...` 两条会**自己红**（2026-09-25 实测：改动前后都会 3 次里红 1 次，量的是库的动画时钟，不是白板的账），
而 `Check()` 一红就中断整条队列 —— 所以**基线要复跑两三次再取数**，单看一次的红绿不可信。注意本应用的 `.exe` 若在运行中会锁住 `bin/Debug`，构建一律带 `-p:OutputPath` 绕开。**跑之前先看 exe 的时间戳** —— 跑一份旧 exe 会安静地验一套旧检查，数字看着还挺像样（踩过一次：46 条全绿其实是几个月前的产物）。另外 Main 一进来就把 `ReduceMotion` 设成 true：第一拍就要量导航面板宽度，而面板打开带 0.2 秒过渡 —— 320ms 的第一拍实测仍会抖（6 个导航项那次就是它红的）；导航动画那组需要动的时候自己会再打开。

另有一处会骗人的陈旧产物：`src/LanStartWrite.Inkcanvas/obj/Debug/net10.0-windows/generated/Jalium.UI.Xaml.SourceGenerator/` 里那份 `*.g.cs` 停在 2026-09-17 没再更新过（**当前管线真正用的是 `obj/<cfg>/net10.0-windows/Jalxaml/Razor/*.jalxaml`** —— 想确认"标记改动进了构建没有"就 `grep` 那里，别 `grep` 那份 `.g.cs`）。



## Critical: PDF 是第四块画布（第五块是视频展台），而它是唯一「整份文档一个世界」的

`CanvasScene.PdfCanvas = 3`，窗口 `PdfViewerWindow` + `PdfViewerFilmstrip`，入口是工具栏固定项「PDF」。

| 事实 | 位置 |
|---|---|
| **一页一个世界** vs **一份文档一个世界** | 白板与图片是前者（`PagedCanvasWindow` 一次只挂一块 `CanvasSurface`，翻页 = 换挂）；PDF 是后者 |
| 翻页 = **挪视口** | `ScrollToPage` → `PanByScreen`。**不换任何东西** |
| 世界几何 | `Pdf/PdfPageLayout`：页矩形纵向排、单位是**点**（100% 时 Letter = 612 DIP = 8.5 英寸真纸大小） |
| 每页一个图层 | `Border`（纸色）里套 `Image`。**不是一张大图** —— 每页的档位必须能独立换 |
| 页图宿主 | `InkHost` 里一张 `Canvas` 插在**索引 0**（墨迹面底下） |
| 缩略图来源 | **缓存里那一份低档位图**（与主视图共用，键是 (页,档)）。不是另渲一遍 |
| 工具栏 | 永远接进 PDF 窗口（它没有全屏档） |
| 命令行 | `Program.Main(string[] args)` → `FirstPdfArgument` → `BeginStartupPdf`（排到队列尾，等批注栏显形） |
| 关联注册 | Windows 只写 `ProgId`+`OpenWithProgids`，**不碰 UserChoice**（Win10 1703 后有哈希保护，碰了会被系统静默还原） |
| **选择与变换** | `InkSelectionController`（从 `PagedCanvasWindow` 抽出的一块，与底下铺什么无关） |

### 十一条判断

1. **它不能继承 `PagedCanvasWindow`。** 那个基类的 `ActivatePage` 会把上一页的
   `CanvasSurface` **从视觉树上摘掉**再挂新的（`PagedCanvasWindow.cs:489-512`），
   所以"N 页同时在屏"在它那里根本无法表达；而 A 方案要的正是这个。
   它的选择/变换又全是 `private`。**继承它会被迫在"翻页模型"里实现连续滚动。**
2. **不继承的代价是选择/变换要自己写一遍 —— 已经写完了，在 `InkSelectionController`。**
   它是**从 `PagedCanvasWindow` 里抽出来**的那一块（点选 / 框选 / 套索 / 整块挪 /
   九颗手柄 / 旋转柄 / 双指平移捏合），**与"底下铺的是什么"无关**。
   PDF 用它接上了选择与变换，验收 15 条全绿。
   **`PagedCanvasWindow` 还在用它自己那份 `private` 副本**（那份也还在原地），
   所以**这里有两份同源实现** —— 改任何一条规则都要记得同步另一条。
   改成委托是下一步，而那一步的验收判据是"**那份副本被删掉之后断言还绿**"，
   不是"新副本也能跑"。
3. **选框是屏幕坐标、页图是世界坐标，两套坐标系在同一个宿主里。**
   漏了 `OnViewportChanged` → `PushFrameGeometry` 的同步，症状是"缩小之后九颗手柄
   停在屏幕上不动，而选中的墨迹已经缩走了"。验收钉的是"缩放后手柄的屏幕 y 真的变了"。
4. **选择层必须压在墨迹面之上**（`InkHost` 的最后一个子元素）。压错了页图会盖住选框，
   而"看不见选框"很容易被当成"没选中"。
5. **程序化变换要走 `TransformSelectionBatch`**，不能直接调 `Selection.Translate` ——
   引擎重写点数据时会发一串 `Document.Changed`，而 `IsTransforming` 只在拖拽期间为真，
   所以直接调会让选择**当场消失**。症状与"引擎外部改了选择集"无法区分。
6. **页矩形之间的空隙返回 −1，不归任何页。** `PageAt` 在空隙里给 −1（"这一笔没有归属"），
   而 `NearestPageTo` 取最近的（页码不许空着）。两个函数**故意不一样**：
   前者问"这一点属于哪页"，后者问"用户正在看哪页"。混成一个就会出现
   "空隙里的笔迹跟着下一页跑"。
7. **恰好平分时归前一页**（`NearestPageTo` 用严格小于）。用户是从上往下滚过来的，
   卡在分界上时他还在上一页末尾；报下一页会让胶片先跳一步再回弹。
   **断言要钉"过渡"（中线 ±1 分别报两页），不要钉那一点** —— 那是零测度的。
8. **横向不齐按最宽的居中，不拉伸。** 拉伸是 PDF 里最刺眼的错（字会变形）。
   不变量是"中心对齐 + 各自尺寸不变"，**不是"左边缘对齐"**（居中的话左边缘本来就不同）。
9. **`Image` 没有 `Background`**，页矩形外面要包一层 `Border` 当纸 ——
   否则空隙透出窗口底色，整份文档看着像浮在空中的散页。
10. **每页一个档位，不是整份一个档位。** 第 1 页看清了、第 2 页还在糊（用户正在滚第 2 页），
    这是对的。合成一张大图就退化成"整份一个档位"，而那恰好是连续滚动最不能要的东西。
11. **滚轮翻页、Ctrl+滚轮缩放。** 同一个滚轮事件不能既翻又缩，两者在 PDF 里都有人要。
    `PreviewMouseWheel` 里 `Handled = true` 是必须的，否则引擎那份默认缩放会同时生效。
12. **胶片缩略图与主视图的预加载是同一批请求。** 两边都要 72 dpi 低档，
    缓存键是 (页, 档)，所以胶片上那一格拿到的**正是**主视图滚动过去时会用到的那一块 ——
    一份位图两处用。分成两条路就得把每一页光栅化两遍（**低档真实耗时 8–90 ms**，
    见下面那张实测表；原先这里写的"各 4 ms"也是那次假渲染量出来的），
    300 页的文档光这一项就多花好几秒。
13. **PDF 入口是 toggle。** 点第二下是"我要回去"，不是"再开一份"。
    一份 PDF 一个窗口是刻意的：两份 PDF 的页码、撤销账、档位缓存各一份，
    塞进同一窗口会立刻开始互相串。命令线路径**不弹文件框**（用户已经双击过具体文件了）。
14. **取消文件框 = 什么都不发生**，不是退回去。用户是"还没决定"，不是"决定不打开"。
15. **`LastPdfDirectory` 与 `LastImageDirectory` 分成两份。** 两类用户几乎不重叠，
    共用一份会互相顶掉起始目录（"刚看完合同，打开图片时起始目录跑到合同文件夹了"）。

### 两条关于**验收顺序**的判断（`CheckWindowLayers` 教出来的）

`CheckWindowLayers` 量的是"整桌面上还剩几个窗口"，而**前面每多留一个窗口，
它的排名就整体挪一位** —— 于是它对**跑在它之前的任何一组**都敏感。
PDF 那三组各起真窗口，所以它们必须排在它**前面**；反过来 `Check()` 一红队列就停，
排在它后面的组**永远跑不到**，等于没写。

顺带查出的：PDF 窗口**从没 `Show()` 过**时 `InkHost.ActualWidth` 是 0，
于是"视口中心在第几页""选框的屏幕位置""指针路由落点"三件事全都没有值，
而症状只是断言红、没有任何报错。**先 `Show()` 再量**，白板那几组也是同一件事。

### 验收

`UiSmoke.CheckPdfViewerWindow`（**跑真 PDF**，样本搜索逐目录走、跳过读不进去的，
可用 `LANSTARTWRITE_PDF_SAMPLE` 指定）：真文件能开、每页一个图层、页图压在墨迹面底下、
**翻页是世界原点真的动了**（量 `WorldOriginScreenY`，-32 → -1664）、
当前页是**从视口反算**的（不是"翻到哪页说哪页"，否则滚轮连续滚过去会说错）、
往返能回来、切页/连续两种模式下胶片条的显隐、连续模式下平移不被吸附。
`CheckPdfPageLayout` 钉几何（纯计算，17 条）。

**修好绑定之后重跑，这一组才第一次真的验到了东西。**
`Filmstrip thumbnails actually land in the cards instead of leaving a blank column`
与 `At least the pages near the viewport have thumbnails (16 filled)`
在绑定还错着的时候也是**绿的**——因为那时渲染是空操作，胶片格里本来就该是空的，
而断言只问"有没有格子里放过图"。**这类"绿得没有意义"的断言只有功能真的通了才转成有意义的。**
现在它们过，是因为真的有 16 格缩略图渲出来了。

**`INSTALLER.NSI` 的关联段没在本机验过**（这台机器装不上 NSIS，见后面那一节），
只做了 BOM、语法与 MUI2 顺序契约的人工核对 + CI 门禁。

## Critical: 视频展台是第五块画布，而它的底是**活的**

`CanvasScene.DocumentCamera = 4`，窗口 `DocumentCameraWindow` + `DocumentCameraPage`，
帧源 `Camera/DocumentCameraFrames.cs`（可注入，真机那份包着 Jalium 的 `CameraView`）。

**前三块画布底下铺的东西都是静态的** —— 一张图、一份文档、一页笔记，铺上去之后世界原点就不再动。
展台底下是**摄像头**：每秒二三十帧新像素推进来，而墨迹在它上面不动。整块画布的设计都是这一句推出来的。

| 事实 | 位置 |
|---|---|
| **固定逻辑页面** | 横向 A4（1122×793 DIP），`DocumentCameraPage.LogicalWidth/Height` |
| 视频怎么铺上去 | 一张 `Image` 压在 `InkHost` **索引 0**，`Stretch=Fill`，`RenderTransform` 由 `View.WorldToScreen()` 两点采样重建 |
| **形状与白板完全一致** | 全屏、无边框、批注栏**是独立浮窗**（`ApplyToolbarHosting` 里**没有**展台那一支） |
| 底栏复用基类点名要的元素 | 翻页两颗折叠、页码文字改当**状态文字**、加页键改当**「存成页」** |
| 闸口 | `CanRasterize` 恒为 `true`（它挡的是原生崩溃，托管侧接不住） |

### 七条判断

1. **世界必须固定成一张逻辑页面，不能是"当前帧的像素大小"。**
   设备重新协商到别的分辨率时，若把世界设成视频像素，用户会看见自己的字"跑到别处去了"——
   而他并没有碰任何东西。固定之后换分辨率 / 换设备 / 掉线重连，墨迹坐标一动不动。
2. **固定页面顺带白送一条：抓拍的坐标与图片画布那一页天然重合。**
   所以"存成页"搬笔迹**不需要任何换算**——而换算是这类功能最容易出错的地方。
3. **画面变形是可接受的，边框不可接受。**
   A4 横向 1.41:1，摄像头 4:3 或 16:9，所以用 `Stretch=Fill` 而不是 `Uniform`：
   `Uniform` 会留边，而"纸上写着字、字却被挤在中间"比轻微变形更让人分心
   （与图片画布那条"横向不齐按最宽的居中、不拉伸"同源）。
4. **索引 0 是硬要求，且会被顶走。** 压错了墨迹面盖住画面，而"看不见画面"很容易被当成
   "摄像头没开"——**不报错**。而 `ActivatePage` 每次换面都会把上一面摘掉再挂新的，
   所以要重新断言（与 `ImageViewerWindow.ReassertImageLayer` 同一件事）。
5. **镜像只翻画面，不翻墨迹。** 它插在变换链最前面（`Scale(-1,1)` + `Translate(页宽)`）。
   翻墨迹的话字也反了，而实物展台要翻的只是"看到的画面"——纸上写的字本来就是正的。
6. **冻结与"存成页"都必须先拷一份，不能留引用。**
   帧源在下一帧到达时就释放上一张；留引用的症状是"冻结之后过一会儿画面变白"。
   走 `CopyPixels` + `FromPixels`，不用 `RawPixelData`——后者是内部缓冲，
   **可能不是当前显示的那一份**。
7. **搬过去的是笔迹，不是"烤进位图的墨迹"。**
   引擎没有导出能力，烤进去之后那页就再也选不中、擦不掉、撤不了；
   搬 `Strokes` 则两套世界坐标重合即可。**搬完两边都要 `History.Clear()`**：
   引擎"换文档不清历史"，撤销一旦跨文档就会弹掉用户"上一步真操作"
   （症状"我什么都没干，撤销把字擦了"，与"文档坏了"完全同形；白板文件踩过）。

### 本机为什么验不了真机画面（已查清，不是代码问题）

设备在、后端在，**但一帧都开不出来**。`CameraProbe --capability` 是这件事的诊断口，
而它区分两种长得一模一样的情况：

| 情况 | 含义 |
|---|---|
| 枚举得到 **0** 台 | 真没插摄像头 / 驱动没装 |
| 枚举得到 **N** 台但 `Open` 失败 | **采集链缺一环**，不是"没插摄像头" |

本机（Win11 25H2 26200.9457）是第二种：`USB Camera`（16 种格式）+ 一台虚拟摄像头都枚举得到、
`IsCaptureSupported=True`，而 `Open` 一律 `UnsupportedFormat`。根因在框架自己的
`jalium.native.media.windows/src/win_mf_camera_source.cpp:272` —— 它向 source reader 要
`MFVideoFormat_RGB32`，而 UVC 原生产 **NV12/MJPG**，中间必须过一道**色彩转换器 MFT**；
本机 `MFT_CATEGORY_VIDEO_PROCESSOR` 整个类别未注册、转换器 CLSID 也不存在
（`MFPlat.DLL` / `mf.dll` 都在，所以枚举/激活/建 reader 都正常）。
**所以那句"没找到摄像头"与"电脑缺组件"必须分开说**——两句给用户的指引完全不同。

### 因此验收用合成帧

`DocumentCameraWindow.FrameSourceOverride` 是**仅供验收**的一个口。
`CheckDocumentCamera` 用 `SyntheticCameraFrames` 驱动整条路，验的是
**"拿到画面之后本应用做的事对不对"**——那恰好是这个仓库能自己负责的部分
（垫底、坐标、冻结、镜像、存成页、三种降级文案），而且**每次都绿**。
真机那一段（热插拔、掉线重连、真实曝光）如实留在 `tools/UiSmoke/README.md` 的人工清单里，
**不假装验过**。

**顺带一条：展台那组排在 PDF 那三组之前**，因为 `Check()` 一红就中断整条队列，
而 `CheckPdfViewerFilmstrip` 最后一条在本机是**预先存在的时序抖动**
（已用加展台之前的旧构建核对：同样红，而同一个 exe 早些时候 493 全绿）。
**排在抖动组后面的组等于没写。**

### 零新增依赖

Jalium.UI 26.10.9 自带一整套采集栈：`CameraView`（自己就把 `MediaFrame` 转成 `BitmapImage`
并在 UI 线程发事件）、`NativeCameraSourceFactory`、`MediaFrame`（池化）、`BitmapImage.FromMediaFrame`，
而 `jalium.native.media.dll`（454 KB，Media Foundation 后端）**本来就随每个包发布**。
**本应用不用 `AppBuilder`**，所以 `UseNativeMediaPipeline` 那条 DI 注册从未发生——
`CameraView.EnumerateDevices()` 与 `IsCaptureSupported` 都是 **static**（反射 dump 当时没区分
instance/static，写成实例调用是 CS0176），`SetCameraFactory` 不需要调。

三条由此而来的实现细节：

- **`CameraView` 换帧时从不释放上一张**（框架源码 `lock (_frameLock) _currentFrame = image;`
  没有配对的 Dispose）。单独用它就会漏，**释放是我们的事**。
- 那台 `CameraView` **挂在 0×0 的角落**：它是 `Control` 不是服务，而它自己会在 `OnRender`
  里画预览——我们要的预览是"一张带 world→screen 变换、压在墨迹面底下的 `Image`"，形态不同。
- **设备与分辨率不进存档**：它们是每台机器自己的（插在上面的摄像头不同），
  放进通用档案就等于把本机状态抄到另一台电脑上必然对不上。所以设置页里只有"镜像"一项。
## Critical: PDF 曾经"渲染第 2 页起就崩"——那是**我们自己的绑定错了**（已修，2026-09-27）

**这一节整段重写过。** 旧版写的是"`bblanchon.PDFium 156.0.8066` 渲染第 2 页起
`0xC0000005`，换掉那份原生库即可"。**那是误判**，`bblanchon.PDFium 156.0.8066`
没有任何问题，一行原生代码都不用换。

### 根因：`FPDF_RenderPageBitmap` 的第二个参数是**页句柄**，我们传的是**页号**

PDFium 头文件写得很清楚，实现第一行就是：

```c
// page - Handle to the page. Returned by FPDF_LoadPage function.
void FPDF_RenderPageBitmap(FPDF_BITMAP bitmap, FPDF_PAGE page, int start_x, ...);
// 实现：if (bitmap == NULL || page == NULL) return;
```

我们把 `int pageIndex` 直接塞了进去，于是两种症状各自对应一种页号：

| 传进去的 | PDFium 看到的 | 症状 |
|---|---|---|
| 页号 **0** | 空指针 | **立刻 return**：不崩、不报错、**一格像素都不画** |
| 页号 **≥ 1** | 指针 `0x1` / `0x2` … | 解引用近空地址 → **0xC0000005 硬崩** |

合起来就是那句把整件事带偏的观察：**"第 1 页好、第 2 页起崩"**。
而"第 1 页好"其实是"第 1 页传了 NULL 所以函数什么都没做"。

### 为什么带偏了这么久（三条都踩过，别再走一遍）

1. **"渲染成功"与"画上了东西"是两件事，而前者的表现是后者的反面。**
   页号 0 走进 `if (page == NULL) return;` 是**最安静的一种坏**：
   不抛异常、退出码 0、位图句柄有效、`FPDFBitmap_FillRect` 照样写得进去。
   探针里那次"612×792 渲染耗时 **1 ms**"就是量了一次提前返回。
2. **"换外部依赖症状一字不变"是最强的自方信号，我们却一直往外部找。**
   依次换过：6 个版本的 `bblanchon.PDFium`（156/155/152/150/148/140）、
   另一个血统的 `PdfiumViewer.Native`（2018 年那份 4.3 MB 的）、
   外部缓冲 vs `FPDFBitmap_Create`（PDFium 自己的缓冲）、
   `FPDF_RenderPageBitmap` vs `FPDF_RenderPageBitmapWithMatrix`、
   四种 `FPDFBitmap_*` 格式。**每换一样，症状完全一样。**
   这本身就是答案，只是当时读成了"库普遍有问题"。
3. **"已排除的假设"那张表把自方变量全排掉了，却没排掉最容易的那条。**
   表里查了并发、线程池、生命周期、页号越界、标志位、两份库抢符号 ——
   而**"我们把页句柄当页号传"**根本没在候选里，因为
   `FPDF_GetPageWidth(page)` 用同一个句柄读出来尺寸全对，看起来"句柄是好的"。

### 定案用的判据（比"崩不崩"可靠得多）

**墨量**：白底建位图 → 渲染 → 数非白像素。关键是**尺子先校准**：
`FPDFBitmap_FillRect` 填黑必须是 100%、填白必须是 0.00%。
不校准的话，"0.00%"有两种可能——真的没画上，或者尺子坏了——**读数上一模一样**。

交叉验证（每一条都排掉一类嫌疑）：

| 实验 | 结果 |
|---|---|
| 页数 / 页尺寸 / 文本抽取（`FPDFText_*`） | **全部正常**（16 页、612×792、2350 字符）→ 文档读得懂，问题只在光栅化 |
| `FPDF_GetPageWidth(页句柄)` | 正常 → 页句柄有效（所以"尺寸对"不能证明渲染参数对） |
| 缓冲归属：我们的 vs `FPDFBitmap_Create` | 都 0% → 与缓冲无关 |
| 入口：`RenderPageBitmap` vs `WithMatrix` | 都不画 → 与入口无关 |
| 格式：Gray / BGR / BGRx / BGRA | 全 0% → 与格式无关 |
| **改传页句柄** | **13% / 19.7% / 18%，132–186 KB 的 PNG，版式文字页码全对** |

**别只信数字，落成 PNG 看一眼。** 通道顺序错一位、上下颠倒、缩放取反，
都还是"有很多非白像素"——只有人眼（或真页面）能认出"这就是那一页"。

### 现在的状态

- `PdfiumNative.FPDF_RenderPageBitmap` 第二个参数是 `nint page`（页句柄）。
- `PdfPageRasterizer.Rasterize` 用 `using var page = new PageHandle(...)` 把页
  **整个渲染过程持有着**（不是"Load 完就 Close、再按页号去画"）。
- `PdfViewerWindow.CanRasterize` **恒为 `true`**。闸口留着，但挡的是另一类故障：
  光栅化抛得出托管异常（尺寸不可用、位图建不出来），原生崩溃接不住。
- 16 页真实论文实测全部渲出；那一组 PDF 断言当时是全绿的（跑完是 493 条 + 1 条 SKIP），
  其中 `Filmstrip thumbnails actually land in the cards instead of leaving a blank column`
  与 `At least the pages near the viewport have thumbnails (16 filled)`
  **只有真的渲出像素才可能通过**——它们以前是"绿的但没意义"的那类断言。
- `RenderNoAnnotations` 那个"被 0xC0000005 教出来的真 bug"**已撤销归因**：
  常量本身没错（`0x01` 确实是 `FPDF_ANNOT`，我们不传它也是对的），
  但它从来不是崩因——那时函数第一行就 return 了，标志位压根没被读到。

**本机跑不了 makensis，原因已查清是"执行被拒"，不是下载不了。**
官方 setup.exe **现在能正常下下来**（SourceForge 的 `nsis-3.12-setup.exe`，1,566,914 字节，
带 `NullsoftInst` 标记，PE 头合法，curl 要重试几次才拿全），但**这份可执行文件被本机
策略拒绝执行**（`cmd /c` 直接回"拒绝访问"，`Start-Process` 报
`An error occurred trying to start process`）。choco 那条路是锁文件 + 权限都不行。
所以每次改脚本仍然只能靠 CI 验。
**这正是 `packaging/windows/check-mui2-order.py` 存在的理由**（见下一节第 3 条）——
但它只覆盖 MUI2 的顺序契约，"引用了未定义的宏"那一类它管不着
（`${RunningX64}` 写错 include 就属于那一类，run 36301326091 就是这么红的）。

## Critical: Windows 安装器换成了 MUI2（NSIS 3.12）

上一版是 NSIS 3 的**裸页面**流程（`Page Directory` + `Page InstFiles`），
也就是 NSIS 1.x 那个"选目录 → 进度条 → 完事"的骨架。现在是 MUI2 四页向导
（欢迎 / 目录 / 安装 / 完成），中英双语，装完有"立即运行"勾选，深色系统随主题。

**改这个脚本前先读文件顶部那六条自查清单**，每条都踩过：

1. **`MUI_*` 的 `!define` 必须在 `!include "MUI2.nsh"` 之前。** 顺序反了它读到空值，
   症状是"界面还是默认那套、没有任何报错"。
2. **不要引用不存在的文件。** 本仓库**既没有 LICENSE 也没有 .ico**，所以
   `MUI_PAGE_LICENSE` 与 `MUI_ICON` 故意没写 —— 写一个不存在的路径进去，
   makensis 在 CI 上直接红，比少一页严重得多。
3. **页面全在 `MUI_LANGUAGE` 之前；一种语言只有一个 `MUI_LANGUAGE` 块**
   （安装器与卸载器的键都写在那一个块里）。**这两条都只给一行不带说明的错** ——
   首跑（run 36256606331）就红在 `installer.nsi:98`，日志里是
   `Error in script "installer.nsi" on line 98 -- aborting creation process`，
   没有任何解释；**真正的线索是它前面那六条警告**：
   `MUI_LANGUAGE[EX] should be inserted after the MUI_[UN]PAGE_* macros` 两条、
   `MUI_PAGE_* inserted after MUI_LANGUAGE` 四条、`MUI_UNPAGE_*` 两条。
   - 页面写在语言块**之后**是错，反过来同样错（MUI2 靠"读到某行为止声明了哪些页面"生成向导）。
   - 同一种语言出现**第二个** `MUI_LANGUAGE` 块是错：MUI2 内部那个栈后进先出，
     第二遍读到的是上一次压进去的那种语言，于是随后的 `MUI_UNLANGUAGE` 必然对不上而中止。
   - **卸载器的键不需要 `MUI_UNLANGUAGE` 另起一块**：键名以 `MUI_UN` 开头
     （`MUI_UNCONFIRMPAGE_*`），MUI2 按前缀自己认。
4. **字符串里没有 markdown**：`\*\*粗体\*\*` 在 NSIS 标签里是字面的星号。
5. **别用全局 `!define` 给"运行期才取值"的外观键加文案 —— 也不会有更糟的写法。**
   `MUI_FINISHPAGE_TITLE` / `MUI_FINISHPAGE_RUN_TEXT` 在
   `Contrib/MUI2/Pages/Finish.nsh:155` 是这么给默认值的：

   ```nsi
   !insertmacro MUI_DEFAULT MUI_FINISHPAGE_TITLE "$(MUI_${MUI_PAGE_UNINSTALLER_PREFIX}TEXT_FINISH_INFO_TITLE)"
   !insertmacro MUI_DEFAULT MUI_FINISHPAGE_RUN_TEXT "$(MUI_TEXT_FINISH_RUN)"
   ```

   默认值是**运行期字符串表引用**（`$(...)`），不是字面量。于是：
   - `!define` 覆盖它 = 一个值对两种语言 → 英文机器上最后一页写着中文标题。**这是现状。**
   - **想按语言给，要改 `MUI_TEXT_FINISH_INFO_TITLE` / `MUI_TEXT_FINISH_RUN` 这两个
     字符串表键。给 `MUI_FINISHPAGE_TITLE` 加一条 `LangString` 看着最像那么回事，
     而没有任何代码去读它** —— 界面照旧用 `!define` 那个值，脚本照样编得过。
      **这一条改过一次又撤回来了**：本机跑不了 makensis，为一个验不了的 NSIS 细节
      赌一次十分钟的 CI 不划算，于是连同"怎么改对"一起记在这里。
6. **`${RunningX64}` 来自 `x64.nsh`，不是 `WinVer.nsh`。** 写成后者的话那个宏未定义，
   makensis 报的是 `Error in script "installer.nsi" on line 143 -- aborting creation
   process`（run 36301326091）—— 而第 143 行是 `${IfNot} ${RunningX64}`，
   **看不出任何问题**。两个宏别混：`${RunningX64}` = "这个安装器跑在 64 位 Windows 上吗"
   （本项目要的就是它，包是 x64 的），`${IsWow64}` = "32 位程序跑在 64 位系统上"
   （那是把 x64 包当作 ARM64 上原生的那种场合）。
   NSIS 自带的 System Information 例子 `LogicLib.nsh` / `WinVer.nsh` / `x64.nsh` 三个都 include。
   **本脚本用不到 WinVer 的任何宏，所以不 include 它** —— 多一个用不到的 include
   就是多一个"它到底给了什么"的疑问，而这次就是被它带偏的。


**教训：NSIS 的 warning 与 error 分两类，而这一类全在 warning 里。**
退出码 1 只告诉你"第 98 行"，不告诉你为什么；把上面那六条警告当装饰就永远查不出来。


CI 侧：`choco install nsis --version 3.12`，**跑完拿 `makensis /VERSION` 与点名值对账**。
不钉版本的话，下个月跑出来的包可能由另一个版本编出来，
而症状是一条与本仓库任何一行都无关的 NSIS 语法报错。

`SHChangeNotify` 的后两个参数是 `LPCVOID`，脚本里用 `p` 而不是 `i`：
x64 上按 int 传会让后面的栈参数错位。

## Critical: 窗口层级由 WindowLayerManager 统一排

自 2026-09-24 起，**窗口之间的 Z 序不再由各窗口自己喊 `Topmost`**，而是登记给一套系统算。三个文件：

| 文件 | 职责 |
|---|---|
| `WindowLayer.cs` | 层级枚举。整数就是顺序 |
| `NativeWindowZOrder.cs` | 只做 Win32 互操作（`SetWindowPos` / `GetWindow` / `GetTopWindow` / `GetWindowLongPtr`），不含策略 |
| `WindowLayerManager.cs` | 策略：谁在谁上面、谁压得住其他应用、什么时候重排、怎么自检 |

层级从低到高（数字即顺序）：

| 层 | 谁 | 要求 |
|---|---|---|
| `Canvas` | 批注画布（全屏透明）与白板（全屏有底） | **只要在屏就必须压过其他应用**；在本应用内部最低。同层允许并存，但两块画布不会同时在屏 |
| `Toolbar` | 批注栏 | 在画布之上 |
| `Panel` | 笔 / 橡皮二级菜单 | 在批注栏之上 |
| `Dialog` | 设置 | 全应用最高，**画布也不许盖住它** |

**两条不变量**，由 `WindowLayerManager.Verify()` 回读**真实桌面 Z 序**来验（不是回读我们设过的属性）：

1. 同一时刻在屏的两个窗口，层级高的在层级低的之上；
2. 该压过其他应用的窗口都带 `WS_EX_TOPMOST`，不该带的都不带。

**新加窗口的规矩**：构造函数里 `WindowLayerManager.Register(this, WindowLayer.X, "名字")`，
然后这个类里**一行 `Topmost` 都不该有**（`.jalxaml` 里也不声明 `Topmost` —— 四处旧声明已删）。

### 这套系统换掉的是什么

以前是三个调用点各写一遍：显示画布时顺手把工具栏 Topmost 关一下再开、再 `Activate`，还排在 Dispatcher 队列末尾补一次（因为 Jalium 的透明窗口 `Show()` 会自己动 native Z 序）；打开设置时先把工具栏降下来；菜单再抄一份工具栏的 `Topmost`。
**谁也说不清"现在到底谁在上面"，加第四个窗口只能靠试。** 现在层级是登记表里的数据，剩下的事交给系统。

### 十条判断（都是这套系统的承重墙）

1. **带与序是两件事。** `Topmost` 只能表达"在不在置顶带里"，而**同一带内部的先后没有公开 API** —— 只能靠激活或 `SetWindowPos`。所以：在不在带里走框架属性（顺带把 `WS_EX_TOPMOST` 设对），谁在谁上面走 `SetWindowPos` 贴到上一个（更高）可见窗口的下面。从最高那层往最低那层排一遍即可。
2. **排 Z 序一律 `SWP_NOACTIVATE`。** 排序不是"把谁叫到前台"。少了它，每次维护层级都会把键盘焦点从当前控件上夺走 —— 表现是"拖滑杆拖到一半焦点跳走了"，很难往"窗口管理"上想。
3. **句柄走 `Window.Handle`。** Jalium 两处都有（`Window.Handle` 与 `WindowInteropHelper.Handle`），前者更短且同一件事。句柄为 0 表示原生窗口还没建出来 —— 当作不可见跳过，等 `Shown` 那一拍。
4. **可见性只听 `Shown` / `Hiding` 事件**，不看 `Window.Visibility`：后者在"从没 `Show` 过"的窗口上初值不可靠（WPF 那一族默认 `Visible`），而判错的后果是把没显形的窗口也拿去排 Z 序。登记那一刻用一个保守初值，之后一律听事件。
5. **钉住向上继承。** 下面有置顶窗口，上面那些就**必须**也置顶 —— 否则非置顶窗口永远在所有置顶窗口之下，"层级"自相矛盾。所以调用方只需要说"画布可见 / 工具栏要不要始终置顶"，菜单与对话框的置顶是从下面推出来的，不用各记一份。
6. **画布层"可见即置顶"写成层自带的性质**，不是某个窗口的开关：一个吃满全屏的透明画布若不置顶，就成了"被任何人压住、又压住桌面"的中间层。写在窗口上，迟早会有一个新窗口忘了打开它。
7. **对话框在场时整个应用退出置顶带**（`ComputeStack` 里那一句）。两条理由：设置窗口要能被压到别的应用后面（这是原有行为）；"压过其他应用"承诺的是**批注这件事**，不是这个应用永远在最上面。**注意这只影响带、不影响序** —— 对话框 > 菜单 > 工具栏 > 画布 两种情况下都照排，靠的是 `SetWindowPos`。
8. **画布在设置窗口打开期间仍然收起（`Hide`），但那不是为了层级。** 层级已经保证"设置压得住画布"，两者都可见时也成立（UiSmoke 就是这么验的）。收起它是为了让**桌面可用** —— 画布是一个吃满全屏输入的最顶层窗口，留着它别的应用点不动。
9. **自愈那道网先回读再动手。** 破坏源不只是本应用：外壳重排置顶窗口、目标机上的常驻置顶工具都能把顺序挪走，事件驱动盯不住，而"每拍无脑 `SetWindowPos`"又太吵。所以 `DispatcherTimer` 每 1.5 秒 `Verify()` 一次，**只有真偏了才 `Reconcile()`**，正常时只是一趟 Z 序遍历。`AutoRepairChecks` / `RepairCount` 是它的体检口（UiSmoke 有一条断言它确实在跑 —— 写了没接上的定时器不会有任何症状）。
10. **`DllImport` 而不是 `LibraryImport`**：后者要求整个工程开 `AllowUnsafeBlocks`（SYSLIB1062），而这里六个入口的参数全是 `IntPtr`/`int`/`bool`，源生成器给不出更快的东西。为六个调用把整个项目的不安全代码闸门打开，换不来任何收益。

### 验收方式

`UiSmoke.CheckWindowLayers` 起四个真窗口（画布缩成 320×240 推到屏幕外，别真盖住桌面），然后：

- 断言四个窗口**在桌面 Z 序里的排名**满足 设置 < 笔菜单 < 批注栏 < 画布（排名越小越靠前）—— 问的是操作系统"现在谁在上面"；
- **故意把画布顶到最前**（`NativeWindowZOrder.PlaceAfter(handle, Top)`），断言 `Verify()` 报得出来、`Reconcile()` 修得回去；
- 收起画布 + 对话框在场 → 断言工具栏与设置都**没有** `WS_EX_TOPMOST`（"应用退出置顶带"这条规则）；
- 画布回来 → 断言**画布与对话框都置顶**（向上继承的直接后果，也是它的验收）。

`Verify()` 只覆盖"本应用内部的先后"与"带"。**"不被其他应用的窗口盖住"这一条由 `WS_EX_TOPMOST` 本身保证** —— 置顶是外壳维持的，普通窗口永远盖不到置顶窗口上面，所以那条断言就落在"这个位有没有设对"上。


## Critical: 工具栏是数据驱动的（可自定义 + 每项自带数据）

自 2026-09-24 起，批注栏的按钮不再写死在标记里 —— `.jalxaml` 里只有一个空的 `ToolsPanel`，
钮由 `ToolbarTools` 那份列表建出来。**每一项自带一套数据**，于是"放两个笔按钮、他俩的数据还要独立"
不需要任何新机制：它就是两条记录（用户要的正是拿按钮当色板用）。

| 文件 | 职责 |
|---|---|
| `ToolbarToolKind.cs` | 八种用途：鼠标 / 笔 / 橡皮 / 撤销 / 重做 / 设置 / 分隔线 / 白板 |
| `ToolbarTool.cs` | 一项的数据（扁平的，按 `Kind` 决定哪几个字段有意义）+ 按值比较的集合 |
| `ToolbarTools.cs` | 模型：有哪些项、什么顺序、选中谁、增删改序、与笔锋的来回同步 |
| `ToolbarToolVisuals.cs` | 外观：图标码点、色标、"40×40 一格长什么样"（批注栏与设置页共用） |
| `ToolbarLayoutStrip.cs` | 设置页「工具栏」那一页：工具栏此刻那些项摆成一排，**拖动改序**、可删的带 × |
| `ToolbarToolCatalog.cs` | 工具的**元数据表**（对应 Class Island 的 `ComponentInfo`）：名字 / 图标 / 描述 / 能否重复 |
| `ToolbarToolLibrary.cs` | 设置页「工具菜单」那一页：**组件库**（WrapPanel 网格），每格可拖出 |
| `AnnotationToolbarWindow.jalxaml.cs` | 只做三件事：渲染列表、把"点哪一颗"翻译成"选中哪一项"、转发二级菜单的编辑 |

### 十二条判断

1. **画笔粗细 / 橡皮擦法 / 橡皮半径 / 笔锋取值都属于"某一项"**，不再是 `PreferenceSnapshot` 上的全局字段 ——
   留一份全局的做镜像就是第二个真相。**那些旧字段是删掉而不是留着兼容**，所以存档格式变了
   （旧档会得到一条默认工具栏）。
2. **笔锋的归属**：`InkTipOptions` 仍是"当前生效的那一份"（画布只认它，设置页也只改它）；
   选中一支笔时 `ToolbarTools` 把那支笔存的形状推过去（`LoadState`），用户改了参数再**写回选中的那一支**。
   一来一回之后两支笔各有一套 —— 若只存"档位标识"，手调的参数会在两支笔之间串味。
3. **写回要压住"读"那一趟**：`ApplySelectedTipToEngine` 里的 `_loading` 开关压的是**写回**，
   而引擎那边的通知照发（画布靠它更新 `TipSettings`）。不压的话，每选一次笔都会把"跟着档位走"
   的那支物化成一份显式拷贝，而通知还会白跑一趟。
4. **固定项不可删**：鼠标模式（退出这块画布）、白板（进那块画布的唯一入口）、设置（改工具栏的唯一入口）、撤销、重做 ——
   补齐时落在它该在的那一格（白板紧跟鼠标），不是一律追加到尾巴 —— 否则"首启"与"从旧档升级"看到的顺序不一样，
   而这只会以"我的按钮顺序怎么变了"的形式被用户看见。
   各只允许一个、不许缺失，`ValidateTools` 会把缺的补回来。
   **而"列表整个是空的"必须落回 `DefaultItems()`**：否则首启会得到一条一支笔都没有的工具栏
   （补的是五个门槛项，笔和橡皮是用户数据，不会凭空长出来）。
5. **与类型无关的字段一律洗回默认值**：分隔线身上不该留着颜色 —— 否则存档会被后人误读成"这个按钮也有颜色"。
6. **新项复制当前选中那一项的数据、并插在它后面**：用户说的"再放一个"几乎总是"再放一个跟这个差不多的"，
   空白的第二支笔只会让人再调一遍。加完顺手选中它，因为接下来几乎一定要调它的颜色。
7. **图标就是原来的六个形状，不按笔型 / 擦法细分**。试过按用途换（荧光笔用 Highlight、
   激光笔与笔迹擦用"实心"变体 E829 / E82C），用户一句话否了：实心那几个在 40×40 的小格里
   读起来就是一团黑（"有的按钮它是黑色的"），而笔迹擦"仍然是原来那个图标，你没有必要换"。
   **两个信息合起来是同一条判断**：擦法与笔型之间的差别靠名字、菜单与色标说清，
   不该靠把图标换成另一团黑。码点因此回到 E7C9 / E76D / E75C / E7A7 / E7A6 / E713 六个。
   （这个运行时确实没有激光笔与整笔擦的专用字形 —— `StrokeErase` / `PointErase` / `Marker`
   那批 `ink = 0`，`Laser` 这个名字压根不存在 —— 但"没有专用字形"不等于"要借用实心变体"。）
8. **色标是笔按钮的第二标识，且必须另画一条而不是给图标上色** ——
   图标的前景是继承来的，一设本地值就压住"选中态白字在 accent 上"那条绑定。
9. **结构签名决定"重建"还是"只刷新"**：数据变了有两种（改颜色 / 增删换序），
   前者只刷新那一颗的外观，后者才重建控件 —— 重建会丢掉键盘焦点，而拖滑杆每一拍都会走到这条路上。
10. **`ToolbarToolVisuals` 是唯一的码点来源**：批注栏与设置页那份列表都要画同一个按钮，
    码点抄两份的代价是"改了一处另一处不跟着改"，于是"列表里是荧光笔、工具栏上却是书写笔"会静默存在。
11. **色板只有一份**（`InkPalette`）：笔菜单的九格、工具栏摘要的文字、"红色 · 4 px"里的颜色名都读它。
    颜色之前抄在标记的 `Background="#..."` 里，等于两张表 —— 已改成由代码刷进去。
12. **笔菜单 / 橡皮菜单编辑的是"当前选中那一项"**，不需要记住"是哪个按钮打开的菜单"：
    菜单只能从已选中的那颗钮打开（`Reactivated` 只在选中态下才发），所以两者天然是同一个。
13. **改工具数据必须当场落到画布**（`SyncToolControls` 末尾的 `SyncSelectedToolToCanvas`）。
    这条是用户报的严重缺陷：菜单里拖粗细毫无反应，要切到别的工具再切回来才看得到 ——
    根因是数据模型改了、按钮图标刷了，**但没有人把新值写进引擎**。
    教训很具体：把"全局值"改成"每项一份数据"时，旧代码里"改值 → 顺手应用到画布"的那一步
    是跟着旧通路走的；通路换了，这一步就丢了，而构建、渲染、菜单全都正常。
    **数据驱动的界面必须有一条"数据变了 → 界面跟着变"的完整清单，缺一步就是静默失效。**
14. **工具栏的设置独立成页**（设置页导航七项：外观 / 墨迹 / 画布 / 文件 / 工具栏 / 窗口与交互 / 关于）：
    「始终置顶工具栏」与「工具栏按钮」都搬了过去。用户点名的不是"多一个分组"，
    而是"工具栏这件事有自己的入口" —— 它会越长越多（对齐、吸附、透明度…），一开始就该有自己的页。
15. **出现位置是算出来的，不是写死的**（`ToolbarPlacement`，在 `Program.cs` 里 Show 之前一次）：
    主屏**工作区**下方居中、可见表面底边离任务栏 12 DIP。三件事分开看：
    工作区读 `Jalium.UI.SystemParameters.WorkArea`（**已实测是 DIP**，与 `Window.Left` 同坐标系，
    所以这里一次换算都没有 —— 单位换错不报错，只是栏跑到屏外）；
    宽高读构造函数里 `FitSizeToContent` 量出来的实测值（栏宽随按钮数走，标记里的 300 早就不成立）；
    标记里那对 `Left="120" Top="120"` 只剩兜底。另外 `FitSizeToContent` 在宽度变化时**守住中心**
    而不是把右缘推出去 —— 用户摆的是一条居中的栏，加第二支笔就整条往右挪半颗钮，"居中"当场失真。
    已知边界：`WorkArea` 说的是主屏（任务栏在副屏时会落在主屏下方）。

### 工具栏设置页：一页两段 + 组件库（2026-09-26 重构两次，原 `ToolbarToolListEditor` 已删）

**一页，上下两段，不套标签页：**

```
┌ 工具栏 ────────────────────────────────┐
│  下面这一排就是工具栏此刻的样子（横向）  │  ← ToolbarLayoutStrip：拖动改顺序
│  [笔][笔][橡皮] | [撤销][重置][设置]…  │     拖过来 = 新建；选中才出现 ×
├────────────────────────────────────────┤
│ 工具菜单                              │
│  ┌─────┐┌─────┐┌─────┐                │
│  │ ✎ 笔 ││ ▨ 橡 ││ ┃ 分 │                │  ← ToolbarToolLibrary：WrapPanel 格子
│  │描述… ││描述… ││描述… │ + │ …         │     拖到上面 = 新建；+ 加到末尾
│  └─────┘└─────┘└─────┘                │
└────────────────────────────────────────┘
```

拖动结构与元数据模型抄 **Class Island**（<https://github.com/ClassIsland/ClassIsland>），
见下面那张对应表。**`FluentTabView` 用过一次、已撤掉**，理由是判断 3。

### 与 Class Island 的对应关系

| Class Island | 这里 | 抄的是什么 |
|---|---|---|
| `ComponentInfo`（Guid/Name/IconSource/Description/Type） | `ToolbarToolCatalog` + `ToolbarToolKind` | **元数据与实例是两张表**：`Kind` 说"这是支笔"，"红色 0.5 细的那支"是用户数据。不拆开就是"菜单里改颜色所有笔一起变" |
| `ComponentSettings.AssociatedComponentInfo` | `ToolbarTool.Kind` | 实例指回元数据 |
| `ComponentRegistryService` | `ToolbarToolCatalog.Entries` | 组件库**由元数据生成**，界面上没有一行手写的类别 |
| `ComponentsPanelStyles`（`WrapPanel`） | 「工具菜单」的 `WrapPanel` | 组件库是**会换行的格子货架**，不是竖排一列 |
| `EditableComponentsListBox` | `ToolbarLayoutStrip` | 容器**一个落点接两种拖** |
| `EditableComponentsListBoxDropHandler.GetTargetIndex` | `ShowDropMarker` | 落点 = 落在目标**左半边插前 / 右半边插后** |
| `DragEffects.Copy`（从库拖 `ComponentInfo` = 新建）/ `Move`（列表内 = 换序） | `OnDrop` 里 `fromKind.HasValue` 分流 | 同一条落点、靠拖动的东西分流 |
| `EditableComponentsListBoxDragData` | `DataObject` 格式串 | 拖的是**标识 / 种类**，不是对象引用（拖动中列表会重建） |
| adorner on selected | 操作条 `Visibility` 按选中翻 | 每项常驻按钮的话，一排十几个全亮着，没有一处能看 |

### 十三条判断

1. **不套标签页。** 曾经把两段拆成 `FluentTabView` 的两个页面，理由是"各答一个问题"——
   看着整齐，实际把"**从下面拖到上面**"变成了"先切过去拿、再切过去放"：
   **手势的方向被界面结构抹掉了**，而那是这一页唯一要表达的事。
   而且这一页外面已经是设置页的导航，再套一层标签控件就是导航里套导航。
2. **加进去靠拖，加号是第二条路。** 拖给"我知道我要放哪"的人，加号给"我就想再加一个"的人；
   只留拖的话，后一类每次都得先想好落在哪。两条都通，且都顺手选中新项。
3. **`FluentTabView` 的标签项只从 `TabItems` 那个集合取**（正文绑的是 `SelectedContent`）。
   把 `<fluent:FluentTabViewItem>` 写成标记里的内容子元素，集合是空的 ——
   **标签条是一条空行、正文也是空的，而界面上没有任何报错**（这一页曾这样坏掉，用户报的是"空行"）。
   顺带：**集合非空也不等于有标签页显形**，`SelectedIndex` 默认 −1 而正文只画选中那一个。
   两条都记在这里，是因为它们是同一类错误：控件建了不等于显形了。
4. **落点判据必须在目标自己的坐标系里做。** 早先那版把中点 `TranslatePoint` 到宿主坐标
   再去比 `ActualWidth / 2` —— 两个不同的坐标系，于是"左半边 / 右半边"**从来没生效**：
   算出来永远是"右半边"，症状是"拖到哪都插在后面"，完全看不出是坐标算错了。
   `DragEventArgs.GetPosition` 原样返回生产方给的点（`relativeTo` 被忽略），按约定传目标自己就对了。
5. **零宽目标不能判成右半边。** 刚重建未排版时中线是 0，任何非负 x 都 `>= 0`，落点整体后移一格。
   宁可按左半边（不移动）处理 —— 那是不动，而不是把东西放到用户没指的地方。
6. **换序语义是"落在哪一格"，不是"往那边走几格"**（`ToolbarTools.MoveTo`）。
   后者在拖过头再拖回来时会来回跳。`Move(id, delta)` 现在委托给它。
7. **拖过头要夹到边上**，不是"不挪"：手指拖过头时人期望落在最后一项后面。
8. **固定项在库里有格子，但拖不动、加号是灰的**，并说清为什么（本来就有一枚，拖进来就是第二枚）。
   三个固定入口（退出画布 / 进白板 / 进图片）同时也是唯一入口，删掉等于把门从里面锁上。
9. **固定项的 × 是"没有"，不是"有但按不动"。** 建一个不挂进视觉树的按钮，
   界面上看不出来，但它仍是活对象：探针摸得到、自动化点得着，"能不能删"于是有了第二个来源。
10. **键名写错是静默的。** 标签底色用库里真实发布的 `TabViewItemHeaderBackground` /
    `TabViewItemHeaderBackgroundSelected`；写成想当然的名字 `SetResourceReference` 什么也不做，
    于是整排标签没有底色 —— 而"标签没有底色"看着还挺像设计。
    码点同样不许写空串：`Glyph = ""` 不报错，只是**什么也不画**。
11. **一排工具可能比设置页还宽 → 外面套横向滚动。** 排不下就滚，而不是把项压扁或者换行
    （换行会让"第几格"与用户看到的不一致，而落点正是按第几格算的）。
12. **「已放 N 个」角标与数据逐类一致**，不把整格灰掉 —— 灰掉看着像"这一类不能用了"，
    而事实是"这一类已经有了，还能再加"。
13. **两个宿主面板在标记里，编辑器在 ctor 里建。** 不为了"由代码生成"而把宿主也搬进代码 ——
    那一页的结构在标记里一眼看得完（上下两段），这正是它该有的样子。

### 验收

`UiSmoke.CheckToolbarTools` 里那几条：**组件库在那一排下面**（`TransformToVisual` 量上下位置）、
每一项与每一格都量得出实际尺寸（元素建了但没排版时 `ActualWidth` 是 0，看着就是一条空行）、
每一格都有加号、**拖入新建落在手指放开的那一格**、点加号也加、角标与数据一致、
**固定项拖不进来且加号是灰的**、左右半边两个方向、夹边、拖不存在的项不动数据。
### 验收（原「工具栏」那部分）

`UiSmoke.CheckToolbarTools` 起一条真工具栏，钉的是：默认项与顺序、加一支笔（复制了当前那支、插在它后面）、
**两支笔的颜色 / 粗细 / 笔锋互不影响**（含"手调之后切走再切回，那一支的形状还在"）、两把橡皮同理、
固定项删不掉、删掉选中项之后选中态落回一个能用的工具、以及设置页那一排的**项数必须等于数据项数**。
`CheckToolbarTouch` 另外钉住七颗钮仍是 40×40、焦点环仍在、"选中铺 accent / 未选透明 / 图标继承 on-accent 墨色"。
`CheckToolbarPlacement` 钉摆位：算术（合成工作区，不碰真屏幕）、接线（摆的是实测宽高、加一颗钮之后中心不跑）、
单位（框架那份 `WorkArea` 与 `GetMonitorInfo` 的物理矩形 ÷ 该屏 DPI 对得上）。本机 2560×1516 @175% 实测：
工作区 1462.86×866.29 DIP，395×68 的栏落在 (534, 792)，可见表面底边 854 —— 离任务栏 12 DIP。


## Critical: 画布按场景配（穿透模式 / 冻结模式）

画布的行为**按场景存**：`CanvasScene`（`ScreenAnnotation` 屏幕批注 + `Whiteboard` 白板）+ `CanvasSceneSettings`
（`PassThrough` / `Freeze` / `BackgroundArgb`，进存档的 `PreferenceSnapshot.CanvasScenes`）+ `CanvasOptions`（按场景存取的**唯一**入口，
`For(scene)` / `Set*(scene, value)`，`Changed` 带着"是哪个场景变了"）。加一个场景 = 加枚举成员 + 设置页给它一节，**数据模型不用动**。
"此刻哪块画布在眼前"不在这里 —— 它是 `CanvasSceneState.Active`，**不落盘**（见下一节）。
设置页因此有一页「画布」，导航七项：外观 / 墨迹 / 画布 / 文件 / 工具栏 / 窗口与交互 / 关于。

两个开关都不是"点一下立刻改画面"，而是"下次进画布时按这个来"，所以它们的分支都挂在
`AnnotationToolbarWindow.SyncAnnotationOverlay` 这条必经之路上（鼠标模式干什么 / 进入画布那一刻干什么），
设置页那边还用一句话把当前行为念出来 —— 拨完开关没有任何即时反馈时，那是用户唯一能确认"它记住了"的地方。

### 穿透模式（`WS_EX_TRANSPARENT`）

鼠标模式下画布照旧盖在最上层，但鼠标与触摸直接落到它下面的窗口上 —— 批注留着不动，人继续操作电脑。

1. **是窗口样式位 + 分层，不是另开一块画布**（`NativeWindowZOrder.SetClickThrough`）：所以对已经在屏上的画布当场生效，
   不重建窗口、不重排 Z 序。验收回读的是样式位本身（`IsClickThrough`），不是"我们设过什么"。
   **配方是三件套**：`WS_EX_LAYERED` + `SetLayeredWindowAttributes(255)` + `WS_EX_TRANSPARENT`，
   外加画布窗口的 `WM_NCHITTEST` 钩子回 `HTTRANSPARENT`。
   **只有 TRANSPARENT 不够**：它单独用只对同一线程的兄弟窗口生效，"点到别的应用上"需要分层 ——
   用户报的正是这个（"穿透开着，点下去还是在写字"）。
   而"没设过分层属性的分层窗口根本不显示"，所以补 LAYERED 的同时必须把 attributes 设成完全不透明
   （改变的只是命中，不是显示）。
   **验收只能问外壳**：`WindowFromPoint(画布中心)` 必须不是画布 —— 这一条比任何属性断言都硬，
   因为命中测试本来就是外壳做的。
   **留给用户确认的一件事**：分层 + GPU 内容的像素级透明由 DWM 处理，但"穿透模式下笔迹是否照常显示"
   探针判不了，需要人眼确认一次（若被破坏，表现为画布变成一整块不透明的底；关掉穿透开关即恢复）。
2. **要补第二次（排到下一拍）**：外壳在 `Show` 与改置顶时会按自己的规则重算扩展样式，顺手把这一位抹掉。
   抹掉的两种后果都不报错 —— 穿透失效（点到了画布上），或切回书写时仍然穿透（落笔没反应）。
   旧代码"排到队尾再顶一次"踩的是同一个坑。
3. **顺序**：`Show()` 之后才设穿透。先设会被外壳抹掉。
4. **从没画过东西时不留空画布**：那是白多一个全屏最顶层窗口，而画布本来就是懒创建的。
5. **切回书写 / 擦除必须取消穿透**，否则落笔没反应（验收里有一条钉着）。
6. **穿透时必须撤掉冻结底图**：否则用户看着一张冻结的旧屏、点击却落在真实窗口上。

### 冻结模式（进入画布时截一张屏）

进入书写 / 擦除时把当前屏幕截一张图铺在画布最底下（`InkHost.Background = ImageBrush`），
底下的画面就停在那一刻 —— 视频、滚动页面、闪烁的进度条都不再变。

1. `ScreenCapture`：GDI `GetWindowRect` + `BitBlt`（**必须带 `CAPTUREBLT`**，否则别的应用的亚克力 / 分层窗口
   截出来是黑的）→ `BitmapSource.Create(..., PixelFormats.Bgra32, ...)`。
   不用 Jalium 的 `RenderTargetBitmap`：它只能渲染自己的视觉树，而这里要的是**别的应用**的像素。
2. **必须自己补 alpha**：GDI 的 `BitBlt` 只写 BGR 三个字节，alpha 留着那块内存里的旧值（多半是 0）。
   用 `Bgra32` 而不补成 255 的话整张图是全透明的 —— 不报错，只是画面空白，很难往"截图"上想。
3. **DPI 按 `ActualWidth`/`ActualHeight` 算，不用 `Width`/`Height`**：画布是最大化的，而
   `Window.Width` 在最大化窗口上报的是"还原尺寸"（WPF 一路是这个脾气，Jalium 照抄）。
   算错的表现只是"底图被缩放了一块"，同样不报错。验收钉的是"图的自然尺寸 == 画布尺寸"。
4. **截的时机在 `Show()` 之前**：这一刻屏幕上还没有画布。放到 Show 之后就是把自己（连同上一轮的笔记）
   一起截进去 —— 而底图是画在笔记下面的，烙进去就擦不掉了。
5. **同一轮画布里换工具不重截；离开过书写才重截**：那一刻屏幕上已经有笔记了。所以只在"画布从隐藏变为显示"时截
   （`_canvasPresented` 自己记，不读 `Visibility`）。
   **但穿透模式要单独记一笔**（`_leftDrawingSession`）：那时画布一直留在屏上，
   只看 `_canvasPresented` 的话，"用户去鼠标模式操作了半天再回来写"与"在画布里换了一下橡皮"
   长得一模一样，而这两件事该不该重截正好相反 —— 前者该截，后者不该。
6. **截的时候把自己的窗口用 `WDA_EXCLUDEFROMCAPTURE` 排除掉**（`SetWindowDisplayAffinity`）：
   否则批注栏被烙进底图，它一挪走原地就留一块"旧批注栏"的鬼影。这个接口要 Windows 10 2004+，
   本应用本来就只面向 Win11；不做事后兜底（"设不上就把窗口藏起来再截"会让每次进画布都闪一下批注栏，
   而这里只影响观感）。
7. 截不到（句柄没建出来、矩形为空、DIB 分配失败）就**没有底图**：画布回到透明，功能降级但不崩。


## Critical: 白板是第二块画布（选择 / 变换 / 漫游）

自 2026-09-25 起，本应用有**两块**画布。形状一样（全屏、由批注栏操作、在 `WindowLayer.Canvas`），
区别只在"有没有底"，而这一件把两边的行为分开得很彻底。

| 事实 | 位置 |
|---|---|
| 入口 | 工具栏固定项「白板」（`ToolbarToolKind.Whiteboard = 7`，图标 `E786` Slideshow，实测 ink=389）；点一次进、再点一次回屏幕批注 |
| 窗口 | `WhiteboardWindow`：`AllowsTransparency=false`、登记名「白板」、类与 `.jalxaml` 里一行 `Topmost` 都没有 |
| 墨迹面 | `CanvasSurface`（**两个窗口共用这一个类**）：引擎控件 + `InkHistory` + 属性/笔锋/压力下发 + 钳位 + 显式 `Dispose` |
| 底色 | `CanvasSceneSettings.BackgroundArgb` + `CanvasBackgroundPalette`（白 / 米灰 / 浅绿三档，**全是浅底**），在设置页「画布 › 白板」选，**当场生效** |
| 眼前是哪块 | `CanvasSceneState.Active`（不落盘）；`CanvasOptions` 退成纯按场景存取，`Changed` 如实报哪个场景变了 |
| 「选择」那颗 | 白板里 `Mouse` 这一项**换呈现不换身份**：图标 `E8B3`、念作「选择」、存档里 `Id="mouse"`/`Name` 一字不动 |
| 选择与变换 | 引擎半边：`SelectAt/SelectRect/SelectLasso` + `InkSelection.Translate/Scale/Rotate`（天生可撤销）；视觉半边在应用侧：`SelectionFrame` + `SelectionAdorner` |
| 漫游 | 引擎半边：`InkViewport` + `JaliumInkCanvas.PanByScreen/ZoomAt`；手势半边：`TouchGestureTracker`（框架自带的 Manipulation 只到单指平移） |

### 十二条判断（都是实测换来的）

1. **两块画布互斥为"在眼前"，但都不销毁**：藏起来不等于拆掉，各自的墨迹与撤销账会话内留着。
   以后"白板文件"就挂在 `CanvasSurface.Document` 上（引擎有 `Strokes` / `Replace` / `Clear` 这一对读写口），
   读档之后必须 `History.Clear()`（引擎注释：换文档不清历史，撤销会跨到另一份文档上）。
2. **共享靠组合，不靠基类窗口也不靠抄一份**：`AllowsTransparency` 必须在 `InitializeComponent` 之前定，
   所以"一个窗口两种形态"迟早变成满地 `if (_whiteboard)`；而抄两份引擎接线的代价是
   "橡皮钳位只在一块画布上修好"。`AnnotationOverlayWindow` 上那批**纯转发的成员已删**
   —— 白板那一块没有那层转发，留着就是静默断口的形状。
3. **所有"写到画布去"的动作一律经 `ActiveSurface`**（撤销 / 重做 / 清空 / 把选中项的数据下发）。
   不这么改的症状很具体：白板在眼前时按撤销，会安静地撤掉**另一块**画布的历史。
4. **不许给 `JaliumInkCanvas` 加 `RenderTransform` / `LayoutTransform`**：引擎已经把自己的视口矩阵写在
   内部层载体上，并且每个输入点在进内核前就按视口换算过。宿主再包一层 = 画面双份变换 + 落点错位。
   漫游只有 `ZoomAt` / `PanByScreen` 一条门。验收钉的是"控件 `RenderTransform` 为 null 而层载体矩阵等于 `Viewport.Scale`"。
5. **选框是一份独立状态（`SelectionFrame`：中心 + 两半轴 + 转角），不每帧从 `InkSelection.Bounds` 反推**：
   那是"选中墨迹的正立外包盒"，转过 45° 再读它会随转角越算越大；拖完再从它反推一次会把转角清零
   （用户看见选框"啪"地回正）。只在"选择集换了"的那一刻取一次。
6. **引擎没有 `SelectionChanged`，也不反向清理选择集**（被擦掉的编号一直留在 `Selection` 里），
   所以"选择还新不新"只有宿主管得着：订阅 `Document.Changed` 一律作废，
   唯独自己正在做的那批变换例外（判据是 `IsTransforming`，**挪 / 缩 / 转三种都算** ——
   只放过"挪"会让缩放第一帧就把选择自己清掉，报出来是"对角漂了 300 DIP"）。
7. **一次手势 = 一步撤销**：宿主在手势边界 `BeginBatch/EndBatch`，`InkSelection.Apply` 尊重批所有权。
   但 **`EndBatch` 在零变更时不产生一步历史** —— 所以"作废这次手势"必须先读 `OpenBatchChangeCount` 再决定撤不撤，
   无条件 `Undo()` 弹掉的是**上一步真操作**（症状："捏一下合少一笔"，长得极像引擎历史回放有毛病；
   先在干净板上跑最小复现 3→3 才确认是自己的账，没有误报上游）。
8. **手指按在空处不当场清选择**：它可能只是一次还没捏起来的手势起点；拖出框（或抬手确认是点）才清。
   鼠标与笔不延迟 —— 它们不会变成双指，当场清才是"点空处取消"该有的手感。
9. **`EraserRadius` 是世界单位**（引擎文档明写"这一步四个适配端目前都没做"）：模型与滑块仍说像素，
   进引擎前除以 `Viewport.Scale`，并在 `Viewport.Changed` 上重下发。漏了后者的症状是
   "缩放之后橡皮忽然变笨 / 变肥"，不报错。
10. **屏幕批注的视口钉死 1:1**：滚轮缩放与中键漫游是引擎壳里硬开、无公开开关，而批注的墨迹讲的是
    "屏幕上这一块"，一漫游字就与它标的那句话错位、按屏幕空间铺的冻结底图也对不上。
    修法是在窗口根上截 `PreviewMouseWheel` 与中键的 `PreviewMouseDown`；**左键不许截**
    （框架是"鼠标事件未被处理才提升成指针事件"，截了就等于关掉鼠标书写）。
11. **算角度要拿上一拍的点**：`_lastScreen` 在 switch 之前就被覆盖成当前点，于是 `before == after`、
    旋转增量恒为 0 —— 症状是"拖旋转柄完全没反应"，而"中心没跑""半径不变"两条断言对"什么都没发生"照样绿。
    抓手柄类断言必须有一条量**转角本身变了多少**。
12. **画出来那颗与点得中那颗必须同一张表**：手柄编号 0..7 顺时针 + 8 旋转柄只有一份
    （`SelectionFrame` 里），命中在**屏幕空间**比（世界空间比的话，缩小之后手柄间距近到点不准），
    且容差比画出来的半径宽 4 DIP。

### 白板特有的输入规矩

选择态把引擎模式设成 `InkEditingMode.None`（注释里写明的宿主槽："不接收墨迹输入，宿主自己在处理"），
白板窗口用 `AddHandler(PointerDown/Move/Up/Cancel, …, handledEventsToo: true)` 收 ——
必须带 `handledEventsToo`：引擎在选择态仍会把指针事件标成已处理，不带就**永远收不到落点**，
而"收不到"没有任何症状，只是选择不动。

手指分工是 owner 定的规则：**选择态**下单指点选 / 拖框、双指缩放与平移；**笔或橡皮态**下单指写、
多指各写各的（不做手势）。参与手势的只有手指，笔与鼠标左键永不截。

### 验收

`CheckWhiteboardCanvas`（换画布、共用工具参数、不透明的底、橡皮单位换算、批注视口钉死）、
`CheckWhiteboardUndoLands`（撤销接的是眼前这块的账，下一拍才落地）、
`CheckWhiteboardSelect`（点选 / 框选 / 套索 / 整块挪 / 一步撤销 / 选择集过期两条方向 / 删除所选）、
`CheckWhiteboardTransforms`（九颗手柄、对角为锚的缩放、真的转了多少、双指捏合与漫游、缩放后橡皮重下发）。
**变换与漫游那组刻意用一块干净的板**：长流程里堆了多轮撤销之后，一条断言红了说不清是谁的账。

仍需真手确认（写进 `tools/UiSmoke/README.md`，不假装验过）：物理双指的识别时序与手感、
大选择集逐帧实墨跟随时是否掉帧、笔在白板上的落笔手感、白板压得住真正常驻置顶的应用吗。

## Critical: 图片批注是第三块画布，而它的底是一张图

自 2026-09-26 起第三块画布 `CanvasScene.ImageCanvas = 2`。它与白板共用 `PagedCanvasWindow`
（分页 / 缩略图 / 缩放漫游 / 选区变换 / 批处理 / 撤销全在那儿），差别只有一件：底下**先铺一张图**，
笔迹写在它上面。

| 事实 | 位置 |
|---|---|
| 入口 | 工具栏固定项「图片」（`ToolbarToolKind.Image`，图标 `E8B9` Picture，实测 ink=433） |
| 窗口 | `ImageViewerWindow` + `ImagePage`；一页一文件 |
| 图的宿主 | `ImageViewerWindow.InkHost` 里 `Image` 是**独立子元素**，不是 `InkHost.Background` |
| 位图类型 | **必须是 `BitmapImage`**（见下面第 1 条） |
| 摆放 | 每次视口变动按 `View.WorldToScreen()` 重建 world→screen（见下面第 2 条） |
| 打开方式 | `AppPreferences.ImageOpenMode`：`Window` / `FullScreen` |

### 十条判断

1. **喂错位图类型<b>不报错，只是不画</b>。** 症状是"标题栏说已打开，窗口一片黑"——
   而黑底 + 一张没画出来的图，和"还没选文件"在眼里完全同形，排查只能靠猜。
   根因：`Image` 的解码与 GPU 上传只认 `BitmapImage`（`RequestBitmapDecode` 第一句
   `if (Source is not BitmapImage) return;`），而 `BitmapDecoder.Frames[0]` 给的是 `BitmapFrame`，
   它的 `NativeHandle` 恒为 0。所以读文件一律 `BitmapImage.FromFile(path)`，
   测试造图一律 `BitmapImage.FromPixels(...)`，**都不许退回 `BitmapSource.Create` / `BitmapDecoder`**。
2. **图不能挂在 `InkHost.Background` 上。** `Background` 属于元素坐标，不随 Dusk 视口平移缩放 ——
   滚轮一缩放它就钉在屏幕上不动，而笔迹走了。所以它是独立 `Image` + `RenderTransform`，
   每次 `Viewport.Changed` 重建矩阵。判据用 `View.WorldToScreen()`，**不用** `Viewport.Scale` 手乘
   （那个不含平移，缩放中心一换图就跑偏）。
3. **图永远不烘进位图。** 90° 旋转走 `Document.SelectAll() → Selection.Rotate → Clear()`，
   笔迹一起转；`ImagePage.QuarterTurns` 只管**尺寸**（奇数步宽高对调），
   位图保持原朝向 —— 烘进去就得复制一份几千万像素的缓冲。
4. **批注栏在窗口模式下<b>是图片窗口的一个控件</b>，不是一个停在它下面的独立窗口。**
   实现是 `AnnotationToolbarWindow.RehostInto`：把批注栏的根视觉从它自己的 `Content` 摘下来
   挂进 `ImageViewerWindow.ToolbarHostGrid`。两个各画各的窗口永远对不齐 —— 图片窗口改尺寸它不知道、
   拖手柄一动两者用两套坐标算位移，错位修不掉。
   摘挂只有一条路：`Content = null`（`Window.Content` 是 DP，置空就是"视觉父亲变成 null"），
   再 `host.Children.Add(...)`。框架**没给 Panel 暴露 `DetachFromVisualParent`**（那是 Popup 的内部办法）。
5. **全屏模式下<b>不</b>搬。** 那时批注栏要盖在图上浮着，搬进去会占掉布局高度、把画面挤掉一块。
6. **「批注栏该待在哪儿」只有 `ApplyToolbarHosting` 一处算，且是幂等的。**
   这条是用户报的严重缺陷换来的：原先"搬进去"挂在 `PresentImageViewer` 上、"搬回来"散在几个分支里，
   于是**在图片窗口里点白板**走的是白板那条分支 —— 没人负责搬，批注栏留在一个已经隐藏的图片窗口里，
   屏幕上什么都没有；它又是 `app.MainWindow`，再关掉图片窗口就整条工具栏一起没了。
   教训不是"少调了一个函数"，而是**位置不能由事件推动**：「此刻该在哪儿」本来就是当前状态的一个函数。
   每条分支各自收拾，漏一条就是一个"东西消失了但没有任何报错"的状态。
   兜底还有 `ImageViewerWindow.Closed` → `RestoreFromHost`：图片窗口从视觉树上消失那一刻必须已经搬回来。
7. **窗口可见性只听 `Shown` / `Hiding`，不读 `IsVisible` / `Visibility`。**
   实测"搬进图片窗口又搬回来"这一趟里 `Window.IsVisible` 两次都不可靠（窗口已 `Hide()` 它仍报 `true`）。
   `AnnotationToolbarWindow.IsShown` 就是这对事件驱动的，验收与层级系统共用同一份真相。
   量布局用 `TransformToVisual`（这个运行时没暴露 `ArrangeBounds`）。
8. **位图要显式 `Dispose()`。** `BitmapImage` 是 `IDisposable` 且实现 `IReclaimableResource`，
   一张 4000×3000 的 BGRA 常驻 48 MiB，开几十页就是几个 G。`DisposeDerivedResources()` 是
   `PagedCanvasWindow` 给派生类留的唯一一个收尾钩子。
9. **缩放控件在底栏右边，形状与页码那一块同一族**：左加号 / 中百分数 / 右减号（用户定的次序）。
   粗调一步 1.25 倍，**锚在画布正中**而不是指针位置——底栏那排离图很远，指针多半不在图上，
   按指针锚会得出"图往边上跑了"这种莫名其妙的缩放。百分数那颗**显式**给 `MinWidth` 与字号：
   靠 Button 默认内容呈现器会按 "100%" 撑出一大块，整条控件于是又宽又高。
10. **缩放的浮层只有「一条滑块 + 一个只读数字框」，216×44，锚在右下角那排缩放控件上、正上方弹出。**
    *（判断 4 里"窗口模式工具栏是图片窗口的控件"与判断 6 一起决定了浮层该用 Popup 还是窗口。）*
    - **它是一个 `Popup`，不是窗口。** 判据：**锚在同一个窗口里的浮层就用 `Popup`**
      （`PlacementMode.Top` + `PlacementTarget` + `IsLightDismissEnabled` + `ShouldConstrainToRootBounds`，
      挂在窗口根 `Grid` 上）—— 与缩略图浮层（`PagedCanvasWindow.CreateThumbnailPopup`）完全同一手法。
      **锚在别的窗口里的才用登记过的独立浮窗**（笔 / 橡皮菜单就是：它们锚工具栏，
      而工具栏会被搬进图片窗口，跨窗口就不能用 Popup 了）。
      早先把缩放浮层做成了独立窗口，于是踩了四个坑，**每一个都是"自己摆位"独有的**：
      最大化窗口 `Left/Top` 报的是**还原位置**（窗口模式下两者恰好相等，所以只测窗口模式的断言全绿，
      一进全屏就偏出去）；`PointToScreen` 返回**物理像素**而 `Left/Top` 要 **DIP**；
      `Show()` 之后立刻量 `ActualHeight` 读到 **0**；兜底高度与真实高度不符时
      **菜单往下压在锚控件上面**（用户原话：「点开直接给你覆盖在缩放控件上面了」）。
      改成 Popup 后这四个问题一个都不存在——所以**别再自己算浮层的位置**。
    - **不要标题、不要说明、不要「适应窗口 / 原始大小」按钮**（第一版 264 宽带一堆字和两颗钮，
      浮出来是一整块面板，挡图）。它是"临时拖一下"的东西，不是第二套设置页。
    - **数字框是必需的**：滑块无级，而无级的东西不配一个数就没法"停到要的那一档"。
    - 范围 **0~300%**（100 = 原始大小），`IsSnapToTickEnabled=False`；真落到 0 倍等于没有图，
      所以**下限钉 10%**。控件范围（0.1~3.0）比引擎 `MinZoom/MaxZoom` 窄，好处是数字框与滑块
      **永远说得出真话**——否则加号能走到 500% 而滑块只到 300%，拖到头会看到 300% 却实际 500%。
    - 底栏百分数与浮层滑块**是同一个数的两次显示**，所以 `OnViewportChangedCore` 里一起刷。
    - 开合读 `Popup.IsOpen`（那是我们自己设的，可靠），**不读 `Window.IsVisible`**——
      后者在"刚 Show / 刚 Hide"之后不是立刻准的，连点两下会读到上一次的旧值。
11. **全屏那一档的"形状"是与白板同一组属性，不只是 `WindowState=Maximized`**：
   `WindowStyle=None` + 标题栏/最小化/最大化/关闭/系统菜单全关 + 不在任务栏 + `ResizeMode=NoResize`。
   带窗框的窗口最大化只到工作区（底下露任务栏、顶上留一条边），那不是全屏。
   **顺序是先摘窗框再最大化**：反过来外壳会按带框的尺寸算一次，留一条边再也补不回来。
12. **窗口形状只在「那一档真的变了」时摆，且 `Show()` 不许对已在屏的窗口再走一遍。**
   用户报的缺陷：「窗口最大化时在工具栏切一下工具就掉出最大化」。根因不是"摆错了"，
   是**摆得太勤**：`SyncImageViewerOverlay` 的每个分支都调 `PresentImageViewer`，
   而它每次都调 `ApplyOpenMode`，后者无条件 `WindowState = Normal` + 重设 `Left/Top`。
   要命的是**给最大化窗口设 `Left/Top` 本身就会把它打回 Normal**（外壳按还原尺寸摆）——
   所以"摆形状"与"改窗口状态"必须成对出现，不能分开做。
   `ApplyOpenMode` 因此记一份 `_appliedOpenMode`：换档才摆，没换就什么都不碰
   （用户自己拖的形状是他**当下的决定**，切个工具不该被"顺手复位"）。
   另一条独立的路是 `Show()`：它语义是"从没有到有"，对已显形的窗口再走一遍外壳会重摆状态，
   所以 `PresentImageViewer` 只在**从没收起转成收起**时 `Show`，而 `Activate` 保留（切工具该叫到前面）。

### 验收

`UiSmoke.CheckImageCanvas` 钉的是：多文件分页、宿主那一张的层序与尺寸、**源的运行时类型是
`BitmapImage` 而非 `BitmapFrame`（这条是黑屏那个坑的正面钉子）**、缩放后重定位、
90° 之后笔迹跟着转、批注栏搬进/搬出/再搬进、**页码与批注栏并排且离窗口边有边距**、
最大化状态下切笔/橡皮/选择都不掉出最大化、也不动窗口位置、而设置里换档仍然摆出新形状，
以及"在图片窗口里点白板 → 批注栏自己回来 → 再点图片 → 又搬进去"这条完整回路。

## Critical: PDF 的动态分辨率是按实测数字定的，不是拍的（阶段 0 已跑通）

`tools/PdfProbe`（**独立工程，不引用主应用**，用 `<Compile Include="..." Link="..."/>`
链进主工程的**同一份** `Pdf/PdfiumNative.cs` 与 `Pdf/PdfPageRasterizer.cs`）
已经对真实 10 页 PDF 量过（`tools/PdfProbe/bin/P0g/LanStartWrite.Inkcanvas.PdfProbe.exe <某个.pdf>`）：

| 档位 | DPI | 像素 | 单页字节 | 实测耗时 |
|---|---|---|---|---|
| 低 | 72 | 612×792 | 1 MB | **8–90 ms**（16 页中位 ~19 ms，全渲完 521 ms） |
| 中 | 150 | 1275×1650 | 8 MB | **42 ms** |
| 高 | 220 | 1870×2420 | 17 MB | **98 ms** |

**这张表原先是错的，比真实值快 2–25 倍**（写着 3–4 / 9–34 / 21–25 ms）。
原因是量它的那个探针在渲染**第一页**时拿到的是 `page == NULL` → 函数直接 return，
于是"612×792 渲染耗时 1 ms"量的是一次提前返回。
**任何"耗时"读数都要先确认那次调用真的做了事**，否则最省事的那条路恰好是最假的。
（改正后重测，见上节"定案用的判据"。）

**这些耗时是抖的**（同一台机、同一份文件，逐页 8 / 22 / 15 / 19 / 17 / 23 / 14 / 9 /
90 / 48 / 31 / 12 / 68 / 18 / 32 / 18 ms——第 9 页那 90 ms 是图多的关系页）：
所以**别拿单次读数去调阈值**，上表只够支撑"三档差一个数量级"这个结论。
流畅性真正的保障不是把数字调准，而是"停稳才升档"这条规则本身——
它对耗时抖动不敏感：抖一次也只是升档晚 100 ms，不会掉帧。
要更准的数就重复采样取中位数，那是性能优化阶段的事，不是现在。

三条由此而来的硬决定，别再改回去：
- **220 dpi 一页近 100 ms**（原先按 25 ms 估的）。滚动时每帧都发起一次高/中档光栅化
  = 每帧卡近 0.1 秒，**所以 `IsMovingFast` 时只给 `Low`** 这条不只是优化、是必需 ——
  移动期间**一个像素都不新栅格化**（宁可糊）。`PdfPageCache.TryGet` 的 miss 因此**不是错误**，
  它只是"这一格现在没有"——早期那版"miss 就同步光栅化"就是滚动变幻灯片的原因。
  同理**低档 8–90 ms 也不是免费的**：胶片与预加载会一次要十几格，
  所以那 150 ms 沉降时间在真实耗时下更有必要，不能因为"低档很快"就缩短它。
- **`FromPixels` 会再拷一份**，所以 220 dpi 一页的**瞬时**内存是 17 MB × 2 = 34 MB。
  缓存预算按一份算（256 MB ≈ 15 页满档 ≈ 200+ 页低档），但排 LRU 时要记得峰值是两份。
- **三档而不是连续值**。档位多了，"该换档"就会频繁发生，而每次换档都是一次重画。
  `Publish` 只在真的画上去之后才调，否则就成了"以为升过了"。

沉降时间是**手感**而非性能决定的：150 ms。短于此则用户还在滚、每次上档都被下一次滚动打掉；
长于此则用户已停手却在看糊的图。`FastMoveDip = 6`（约一行行高）：小于它的移动肉眼看不出滚动，
那时候升档只是白花钱。

**策略必须自己可测**：`PdfResolutionPolicy.Now` 是可注入的 `Func<TimeSpan>`。
用真实 `Stopwatch` 测"停稳 150 ms"只能写成"睡 150 ms 再看"，那种测试要么慢要么 flaky，
于是这条规则实际上永远没被测过。`UiSmoke.CheckPdfResolutionPolicy` 13 条断言就是这么钉的
（`SettleMilliseconds - 1` 那一刻必须**保持**已发布档位，靠的就是注入的时钟）。

这 13 条断言当场抓出过一个真缺陷：`_lastMoveAt` 零初始化会让"距上次移动"从 0 算起，
于是**文档刚打开的第一帧永远升不到高档**，得先随便动一下鼠标才升得上去。
修法是 `_hasLastMove == false` 时直接按缩放给档（"没动过 = 已经静止了很久"），
**不是**改断言。写这类策略时先想清楚"初始状态"是哪一种。

## Critical: 安装包走 CI（Windows 1 件 + Linux 每种架构 2 件），细节看 `packaging/README.md`

`.github/workflows/release.yml` 一次跑五个 job：`resolve`（版本号只算一次）→ `build`（矩阵三条腿：
Windows NSIS / Linux x64 / Linux arm64，后两条各出 deb + AppImage）→ `flatpak`、`linglong`
（都只装包，取 `linux-publish-x64-*` 那份产物，不重编）→ `release`。下面这些是"红一轮才知道"的，改工作流前先读：

1. **还原走的是双目标整张图**：应用在 `net10.0-windows` + `net10.0` 两条腿上，所以在 **Windows** 上
   `publish -f net10.0-windows` 一样会去问 FluentJalium 的 net10.0 —— 单目标时报
   `NU1201 Project FluentJalium is not compatible with net10.0`（实测红过一次，两端一起红）。
   FluentJalium 因此必须保持多目标（上游 `e1f3366` 起是；CI 里那条 sed 兜底已删），
   且签出 ref 是 **Astra** 而不是 `main`（main 那份布局里没有 `src/FluentJalium` 这个路径）。
2. **RID 不等于平台名**：`win-x64` / `linux-x64` / `linux-arm64`，写成 `windows-x64` 还原直接失败。
   dpkg 那一套又是另一种拼法（`amd64` / `arm64`），AppImage 内部还要再换成 `x86_64` / `aarch64` ——
   所以矩阵里 `rid` / `deb_arch` / `arch` 是三个键，别合并成一个。
3. **CI 上没有 FUSE**：AppImage 形态的工具挂不起来，`linuxdeploy` 又不认 `--appimage-extract-and-run`
   （回 `Flag could not be matched` 然后退出码 1）。改成用底下的 `appimagetool`：
   `--appimage-extract` 解包（不需要 FUSE）→ 点名跑 `extracted/usr/bin/appimagetool`。
   它还硬要 `desktop-file-validate`（缺了只打一行就退出码 1，runner 镜像没预装），
   且 `.desktop` / `.png` 必须有一份在 **AppDir 根**下（只在 `usr/share` 里 → `Desktop file not found`）。
4. **`choco install nsis` 之后同一步里 `makensis` 不在 PATH 上**（PATH 是进程启动那份）→ 按安装位置点名。
   NSIS 那两条：卸载侧 `UninstPage uninstConfirm` + `UninstPage instfiles` **两条都要**
   （关键字不是 `Confirm`；而少了 instfiles 那一页只警告不报错，卸载器一节都不跑）——
   工作流因此把 makensis 的日志读一遍，见 `no sections will be executed` 就红。
   **退出码 0 不等于包是对的**：这条是回读日志才发现的。

5. **Linux 每种架构的两个包共用该架构那一次 `dotnet publish`**：`flatpak` 与 `linglong` 两个 job
   下载 `linux-publish-x64-*` 那个中间产物，只装包不再编第二遍（各编一次迟早分出两个版本）。
   中间产物**不许**进 Release。名字必须带架构 —— upload-artifact v4 要求一次运行里产物名唯一。
6. **`download-artifact` 丢 Unix 的 +x 位**：所以每个装包脚本自己 `chmod +x` 那个 apphost，
   而 `build-deb.sh` 的入口守门只断言"文件在"。曾经过早上用 `test -x`：deb 静默变空串，
   错误报在玲珑的"取源失败"上，跟根因隔了三层。
7. **`ll-builder` 取 `kind: file` 用的是 `/usr/bin/wget`** → `file://` 与相对路径都不吃；CI 就地起
   `python3 -m http.server` 喂同一个 .deb。工具链在 `ppa.linyaps.org.cn` 的 OBS（Ubuntu 那份目录名
   `Ubuntu_24.04`，flat repo；官方 install.md 写的 `ci.deepin.com/…/xUbuntu_24.04` 已 404），
   而且 `linglong-box` 必须点名装 —— 它的 Depends 写 `linglong-box | crun`，runner 上有 crun，
   apt 便跳过 box，而 `ll-builder` 找的是 `ll-box` 这个可执行文件。
   产出的离线单文件是 **`.uab`**（`ll-builder export` 的默认），不是 `.lca`。
8. **APPID 一处定义、CI 扫一致性**：`packaging/linux/appid` = `io.github.wwiinnddyy.lanstartwrite`，
   `.desktop` / 图标按它命名，deb / Flatpak 清单 / 玲珑模板都读它；deb 那一步扫 `packaging/linux`
   下所有 `*.lanstartwrite` 形状的名字，出现第二个值就红（抄不一致的症状是"装了三个各带一张
   默认图的同名应用"，不会报错）。
9. **deb 的验收是"在 docker 的 ubuntu:24.04 里真装一遍"**：`apt install` + 落位条数 +
   `desktop-file-validate` + 白名单外的缺库即红。实测唯一缺的是 `liblttng-ust.so.0`
   （coreclr 的 LTTng provider，24.04 只给 `.so.1`，缺了只是没追踪）—— 所以它进白名单，
   不是往 `Depends` 里写一条装不上的包；`Depends` 实测只需 `libc6, libstdc++6`。
   **arm64 那一腿的读数与 x64 完全相同**（见第 12 项），白名单不扩、`Depends` 不改。
10. **Linux 腿的 `if` 一律看 `matrix.kind`，不看 `matrix.os`**：加了 `ubuntu-24.04-arm` 之后，
    "这是不是一台 Linux"用 os 等值判断会静默失配 —— AppImage / deb 两步整步不跑，
    而绿会一路留到"上传构建产物"那步才因 `if-no-files-found: error` 红，报得像打包坏了。
11. **16K 页对齐是一条门禁，不是口头承诺**：每个 Linux 腿在打包前跑
    `python3 packaging/linux/check-page-align.py publish --require-machine <名> --require-align <字节>`。
    arm64 要求 ≥16384（arm64 内核有 4K/16K/64K 三档，`p_align` 停在 4K 的包在页大于 4K 的内核上
    **装得上、跑不起来**，错在 exec / dlopen，CI 里零征兆）。**门槛按架构分档，不许一刀切**：
    实测 x64 那份产物 23 个 ELF 全是 `p_align = 0x1000`，抬到 16K 得到 23 条红 —— 而 arm64 那份
    实测是 `0x10000`（64K），比 16K 高一档。脚本纯 stdlib（本机没有 readelf，同一份要在本机与
    runner 上都能跑），四条红路各验过：改 `p_align`、换机器类型、空目录、抬门槛；
    **"一个 ELF 都没扫到"也算红**，目录写错的绿比没检查更坏。
12. **arm64 那一腿在真 runner 上已经跑绿**（探针 run 36106109770，`ubuntu-24.04-arm`）：deb 33 MiB、
    AppImage 40 MiB，容器里 apt 装得上、落位 296 条、`desktop-file-validate` OK，
    缺库只有白名单那一条（与 x64 完全相同，所以白名单没扩）。那台 runner **自带 docker**，
    不需要 qemu 模拟 —— `ubuntu:24.04` 在 arm 上解出来的就是 arm64 镜像，装的就是刚造的 arm64 deb。

实测（run 36030896388，v1.0.1，五个 job 全绿，Release 上正好五件资产）：setup.exe 32 MiB、
deb 35 MiB（296 条落位、apt install OK、desktop-file-validate OK）、AppImage 42 MiB、
flatpak 32 MiB（沙箱内自检 `/app/bin/lanstartwrite` 与 apphost 均可执行）、玲珑 uab 65 MiB。
**arm64 那一腿的数是后来探针跑 36106109770 补的**（见上一条第 12 项：deb 33 MiB、AppImage 40 MiB，
容器装包、落位条数与缺库清单都与 x64 一致）。所以一次完整跑的 Release 上是**七件**资产 ——
setup、两份 deb、两份 AppImage、flatpak、玲珑 —— 不再是五件。

## Critical: PPT 联动（2026-10-05）

细节、接入契约与探针命令见 docs/PPT_LINK.md。

- 公共接口在 src/LanStartWrite.Presentation.Contracts，不依赖 UI、Dusk 或 Office。
  档位值 BuiltIn=0 / PowerLink=1 / Pptmon=2 不可改；外置模式没有适配器时返回 NotImplemented，
  **不能回退成 COM**。新项目通过 SlideShowLinkProviders.Register 注册工厂。
- 全应用只有一套状态监听与控制队列（SlideShowWatcher + SlideShowLinkRunner）。
  适配器在独立 STA 线程上创建、调用、释放；不要在窗口里另开 COM 轮询。
- 跟随批注听宿主的完整快照，按 **DeckId + SlideID** 管墨迹。文稿页码和放映序号是两件事；
  范围 / 自定义放映跳页要映射，Next / Previous 交给宿主管动画步骤。
- Office 集合 Item 要允许方法访问；Office 的受限 HWND 使用可选 PIA 读取。
  WPS 主要成员走晚绑定，不能要求对象支持微软的 IID。
- Jalium 的 Window **不在 HwndSource.FromHwnd 表里**。放映的原生消息钩子使用
  NativeWindowMessageHook（SetWindowSubclass），关闭窗口必须拆；不要改回一个永远装不上的钩子。
- 批注记忆存于本机 PresentationInk，临时文件原子替换；损坏文件保留原件。
  未保存课件不写持久存档，激光笔不进文档，读回后清撤销栈。

## Jalium.UI Framework Reference

### What is Jalium.UI?
Jalium.UI is a GPU-accelerated UI framework for .NET 10. It combines:
- **WPF-style object model**: DependencyObject, DependencyProperties, visual tree, logical tree, routed events, data binding
- **JALXAML markup language**: Declarative UI markup with namespace `https://schemas.jalium.dev/jalxaml/presentation`, file extension `.jalxaml`, supports Source Generator compile-time code generation
- **Razor syntax extensions in JALXAML**: `@Path`, `@(expr)`, `@{ ... }`, `@if`, mixed text templates
- **GPU-native rendering backends**: DirectX 12 (Windows), Vulkan (Linux/Android), Metal (macOS), Software fallback

### Current Version
v26.10.2 (latest release as of 2026-05-06)

### Platform Targets
- **Primary**: Windows 10/11 x64 (DirectX 12)
- **Cross-platform**: Android (arm64-v8a, x86_64), Linux (Vulkan), macOS (Metal)
- **Runtime**: .NET 10 (net10.0-windows, net10.0-android, net10.0)

### Key Differences from WPF
- **Rendering**: DirectX 12 (not DirectX 9 like WPF). Uses Vello GPU compute pipeline.
- **Markup**: JALXAML (`.jalxaml` files), NOT XAML. Namespace: `https://schemas.jalium.dev/jalxaml/presentation` or `https://jalium.dev/ui`
- **Razor syntax**: JALXAML supports Razor-style syntax (`@Path`, `@(expr)`, `@{ ... }`, `@if`) as additive sugar on top of `{Binding ...}`
- **Startup**: Must call `ThemeLoader.Initialize()` BEFORE any JALXAML parsing
- **NOT a drop-in WPF replacement**: API names are close to WPF but differences exist intentionally

### Package Structure
| Package | Responsibility |
|---------|---------------|
| Jalium.UI.Core | Dependency property system, visual tree, layout, routed events, binding, animation |
| Jalium.UI.Media | Brushes, geometry, drawing, text formatting, imaging, visual effects |
| Jalium.UI.Input | Mouse, keyboard, touch, stylus input abstractions |
| Jalium.UI.Interop | Managed/native bridge, P/Invoke, runtime native dependency packaging |
| Jalium.UI.Gpu | GPU resource management, render graph, materials, shaders, backend abstraction |
| Jalium.UI.Controls | Controls, panels, templates, windowing, themes, docking, charts |
| Jalium.UI.Xaml | JALXAML parse/load pipeline, Razor syntax support, markup services |
| Jalium.UI.Build | MSBuild tasks for JALXAML compilation workflow |
| Jalium.UI.Xaml.SourceGenerator | Roslyn source generator for XAML/code-behind integration |
| Jalium.UI | Metapackage that references the full framework stack |

### Platform Packages
- **Jalium.UI.Desktop**: net10.0-windows distribution with native DLLs
- **Jalium.UI.Android**: net10.0-android distribution with native .so libraries

### Startup Pattern (Critical Order!)
```
ThemeLoader.Initialize() -> new Application() -> XamlReader.Parse(...) -> new Window { Content = ... } -> app.Run(window)
```
- Only ONE Application instance per process
- `[STAThread]` must be applied to entry method
- ThemeLoader.Initialize() must run before ANY JALXAML parsing

### Available Controls (80+)
- **Input**: Button, TextBox, PasswordBox, NumberBox, AutoCompleteBox, ComboBox, Slider, CheckBox, RadioButton
- **Data**: TreeView, DataGrid, TreeDataGrid, ListBox, ListView
- **Navigation**: NavigationView, TabControl, Ribbon, CommandBar, MenuBar
- **Documents**: FlowDocumentViewer, FlowDocumentReader, FlowDocumentScrollViewer, Markdown
- **Charts**: Category, DateTime, Logarithmic axes with chart legend
- **Rich**: InkCanvas, WebView/WebBrowser, EditControl, QRCode, TitleBar
- **Layout**: Grid, StackPanel, Canvas, DockPanel, WrapPanel, UniformGrid, VirtualizingStackPanel

### Visual Effects
- Liquid glass with refraction, chromatic aberration
- Backdrop effects: blur, acrylic, mica, frosted glass
- Transition shaders and element effects (blur, drop shadow)
- Custom shader support via HLSL

### Text Rendering
- ClearType sub-pixel text rendering with dual-source blending
- CPU rasterization fallback path
- Cross-platform text shaping via FreeType + HarfBuzz (Linux/Android)

### Resources
- GitHub: https://github.com/VeryJokerJal/Jalium.UI
- Official Site: http://jaliumui.top
- Docs: http://docs.jaliumui.top
- QQ Group: 1079778999
- License: MIT
