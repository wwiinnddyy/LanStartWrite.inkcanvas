# PPT 联动与接入契约

放映状态由宿主提供。批注按课件身份和稳定的 SlideID 关联；逐页画布各自保留撤销历史。
这一实现参考了 [ICC CE 的逐页批注行为](https://inkcanvasforclass.github.io/website/en/guide/ppt-guide)。

| 行为 | 当前实现 |
| --- | --- |
| 自动联动 | 一个监听器检测开始和结束；放映期间每 200ms 取一次完整状态，空闲时每 700ms。用户中途切走后不会每拍被拉回来 |
| 跟随批注 | 外部翻页切换到所属页的画布；回到旧页恢复笔迹；切课件、删页、重排按稳定身份对账 |
| 双向控制 | 上一页、下一页交给宿主，保留动画步骤与隐藏页顺序；跳页等待宿主确认，不先改本地页码 |
| 范围与自定义放映 | 界面显示文稿页码；适配器把文稿页码映射到宿主的放映序号；不在当前放映范围的页不可跳转 |
| 逐页记忆 | 默认本机保存，1 秒合并写入；翻页、切场景、退出时补存；已保存课件可跨启动恢复，未保存课件只保留会话内记忆 |
| 鼠标模式 | 可保留可见笔迹，画布区域把输入交给底下的演示程序；页面控制器仍可操作 |
| 位置与比例 | 覆盖放映窗口的实际客户区，按幻灯片逻辑尺寸等比适配，保留黑边；画布禁止手动漫游和缩放 |
| 故障 | 暂时忙碌不删除批注；两次确认空闲才结束联动；损坏存档保留原文件，设置页显示连接状态 |

墨迹位于 %LOCALAPPDATA%\LanStartWrite\PresentationInk。每份课件一个 SHA-256 命名的 JSON 文件，
通过临时文件替换写入。格式保留采样点、压力、倾角、接触尺寸、时间戳、笔宽、色彩、线型和笔锋快照；
激光笔不存入文档。跨启动不恢复撤销栈。课件按 Windows 绝对路径统一大写建立身份；
另存成不同路径按另一份课件处理。

## Power Link / pptmon

公共契约程序集是 src/LanStartWrite.Presentation.Contracts，目标 net10.0，无 UI、Dusk、Office 或 COM 依赖。
持久化档位值为 BuiltIn=0、PowerLink=1、Pptmon=2，保留了旧档位的数值。外置模式未注册时明确返回
NotImplemented，不会偷偷回退到内置 COM。

引用契约程序集，实现 ISlideShowLink，并在应用初始化期间注册：

~~~csharp
SlideShowLinkProviders.Register(SlideShowLinkMode.PowerLink, () => new PowerLinkAdapter());
SlideShowLinkProviders.Register(SlideShowLinkMode.Pptmon, () => new PptmonAdapter());
~~~

| 契约 | 约定 |
| --- | --- |
| Probe() | 返回独立、不可变的完整快照；失联后下一份完整快照足以恢复；返回普通数据，不返回 COM 对象或 UI 控件 |
| DeckId | 同一课件稳定；保存文件使用统一的绝对路径；两种适配器应使用相同的课件身份才能共享记忆 |
| SlideId / SlideIds | 稳定页身份与文稿顺序；插入或重排不改变身份；不要使用当前序号当作稳定 ID |
| CurrentSlide | 文稿内的 1 基页码；不是自定义放映中的序号 |
| NavigationSlides | 当前放映的文稿页码顺序；null 表示全部文稿页；空列表表示暂不支持跳页 |
| SessionId | 本次放映的身份，用于阻止过期指令误控另一场放映 |
| Bounds | 客户区的物理桌面像素；允许副屏负坐标 |
| SlideWidth / SlideHeight | 幻灯片逻辑尺寸，通常为点；墨迹在此坐标系保存，窗口变化只改变视口 |
| CanPersist | 身份可用于跨启动恢复时为 true；未保存文稿应使用带进程会话的身份并返回 false |
| State | Running、Paused、BlackScreen、WhiteScreen、EndScreen；黑白屏和结束屏暂时隐藏墨迹 |
| Capabilities | 按实际能力启用控件；不支持的指令必须返回明确的失败 |
| Execute(command) | 命令使用文稿页码；执行前核对 DeckId 和 SessionId；Next/Previous 保留宿主自身的动画语义 |
| Dispose() | 释放适配器自己的资源，不关闭用户文稿或退出办公程序 |

应用在独立 STA 线程上串行创建、调用与释放适配器。读取超时保留一个待完成任务，不堆积查询；
排队的控制指令取消后不会延迟执行。Power Link 和 pptmon 的实际传输协议尚未实现，
可以在各自适配器内部使用 IPC，不需要改动画布、记忆或工具栏。

## 内置 Windows COM

只附着已有宿主，枚举 Office、WPS 的 ProgID 和文稿 ROT。每轮 COM 引用逆序释放。
主要对象模型采用晚绑定；Office 的受限 HWND 成员通过可选 PIA 接口读取，
WPS 不要求支持微软的接口 IID。找不到该成员时尝试匹配已有的放映原生窗口。

Jalium Window 自己拥有 HWND，不在 HwndSource.FromHwnd 的表里。放映画布和工具栏使用
SetWindowSubclass 安装命中与不抢激活的消息钩子，窗口关闭时拆除。

幻灯片缩略导航当前显示页码和逐页墨迹预览；不导出 PPT 原始页面图片，不向 PPT 文件写入批注。
有关页身份和放映序号的依据见
[SlideID](https://learn.microsoft.com/en-us/office/vba/api/powerpoint.slide.slideid)、
[CurrentShowPosition](https://learn.microsoft.com/en-us/office/vba/api/powerpoint.slideshowview.currentshowposition)。

## 验证

~~~powershell
dotnet build src/LanStartWrite.Inkcanvas/LanStartWrite.Inkcanvas.csproj -c Debug -f net10.0-windows -p:OutputPath=bin/PptVerify/
dotnet build src/LanStartWrite.Inkcanvas/LanStartWrite.Inkcanvas.csproj -c Debug -f net10.0 -r linux-x64 --self-contained false -p:OutputPath=bin/PptLinuxVerify/
dotnet build tools/PresentationProbe/PresentationProbe.csproj -c Debug -p:OutputPath=bin/PptVerify/
.\tools\PresentationProbe\bin\PptVerify\LanStartWrite.Inkcanvas.PresentationProbe.exe --ui
.\tools\PresentationProbe\bin\PptVerify\LanStartWrite.Inkcanvas.PresentationProbe.exe --watcher-ui
.\tools\PresentationProbe\bin\PptVerify\LanStartWrite.Inkcanvas.PresentationProbe.exe --office-watch-ui
.\tools\PresentationProbe\bin\PptVerify\LanStartWrite.Inkcanvas.PresentationProbe.exe --builtin-watch-ui
dotnet build tools/SlideShowLinkProbe/SlideShowLinkProbe.csproj -c Debug -p:OutputPath=bin/OfficeVerify/
.\tools\SlideShowLinkProbe\bin\OfficeVerify\LanStartWrite.Inkcanvas.SlideShowLinkProbe.exe
~~~

PresentationProbe 检查非微软 IID 的对象模型、连接恢复、队列取消、存档往返、分页与界面，
--watcher-ui 另验自动联动和原生命中测试，--office-watch-ui 使用真实 Office 窗口验证跨进程穿透。
--builtin-watch-ui 才使用内置 COM 适配器，验证生产 STA 线程读取、真实翻页、界面切换与退出的完整链路。
Office 探针只创建、关闭自己的临时文稿；
已有 PowerPoint 进程时默认跳过，可用 --observe 只读现有状态。测试产物保留在探针目录的 test-state。

本机未安装 WPS。WPS 分支通过替代对象模型验证，真实 WPS 版本、物理笔和触摸设备的体验仍需要真机验证。

## Rider 调试目标

Windows 调试配置使用 .run/LanStartWrite Windows.run.xml，明确选择 net10.0-windows。
本机 Rider 的自动配置此前 PROJECT_TFM 为空。普通 net10.0 目标在 Windows 上构建且未指定非 Windows RID 时，
现在也会编入 COM 实现；不能仅按 WINDOWS 预处理符号把实际运行在 Windows 的通用构建变成占位实现。
显式发布到 linux-* 等非 Windows RID 或在 Linux CI 构建时，仍保留平台占位实现。
启动日志记录真实程序路径、目标框架；放映日志记录监听启动和状态变化，避免“无反应”且没有诊断信息。

验证 Windows 上的通用目标可以使用以下命令。TargetFrameworks 一并传入，确保探针和引用项目的
还原图与构建目标相同；不指定 Linux RID，否则测到的是平台占位实现。

~~~powershell
dotnet restore tools/PresentationProbe/PresentationProbe.csproj -p:TargetFramework=net10.0 -p:TargetFrameworks=net10.0 --force
dotnet build tools/PresentationProbe/PresentationProbe.csproj -c Debug -p:TargetFramework=net10.0 -p:TargetFrameworks=net10.0 -p:OutputPath=bin/PortableVerify/ --no-restore
.\tools\PresentationProbe\bin\PortableVerify\LanStartWrite.Inkcanvas.PresentationProbe.exe --builtin-watch-ui
~~~
