# 更新日志

> 结构沿用 A11yFramework 的约定：顶部固定「版本方案」「版本清单」两节，
> 每条写清「现象 → 后果 → 怎么修」。**没有实机复测的条目必须标注「尚未实机复测」**，
> 不许把「编译通过」写成「已验证」。

## 版本方案

- 版本号是**纯数字四段**（`System.Version`）：当前 `0.1.1.1`。带字母的版本号会让
  BepInEx **静默跳过整个插件**（日志只有一行 Warning）。
- **升版克制**（按项目要求）：只有「玩家能感知的新功能」或「实机事故修复」才 +1 最后一段；
  纯文档、纯打包、纯内部重构一律不动版本号。`0.0.0.1 → 0.0.0.2` 这种小步走是正常节奏，
  不要为了「看起来有进展」跳版本。
- `Plugin.cs` 的 `public const string Version` 必须与 `ManosabaA11y.csproj` 的
  `<Version>` 完全一致；`mod\build.ps1` 的第三道守卫会校验，不一致就中断。
- 语义：`0.0.x` = 仍在补完逐作层；`0.x` = 主线流程（对话 / 选项 / 审判辩论 / 魔女手册 /
  系统菜单）都经过实机验收；`1.0` = 可面向普通玩家发布。
- 发布 tag 写 `v<版本>`，例如 `v0.0.0.1`。

## 版本清单

### v0.1.1.1（修复魔女手册、地图浏览/选点与证物出示适配）

**现象（旧实现缺陷）**：
- 魔女手册 5 个页面常驻 active、靠 `WitchBookPageBase._canvas.enabled` 切换显示；旧 `ScreenAssist` 用 `Page_Maps.activeInHierarchy` 判定，导致打开线索/人物/规定/记录页全部被误判为地图页。
- 地图浏览态切楼层分支位于 `if (_entries.Count == 0) return;` 之后属于死代码，`CollectMapAreas` 又未查 `MapFloor._canvas.enabled`，切层后永远只读 1F。
- `WitchBookMapAreasPatch` 全量扫子树会把多版本楼层（如 `F2_1`/`F2_2`）重复写进 `_displayableAreas`；`MapChoice` 受 9 项旧分页限制且关闭数字键后仍播报假编号。
- `A11yFocus` 未对 `WitchBookUi` 做分页过滤和排序；线索/人物等纯图标卡片（`WitchBookItemButton`）缺少名称被静默丢弃。
- `Plugin.cs` 每帧重复调用两次 `Evidence.Tick()`；`Evidence.cs` 硬编码 `Page_Clues.activeInHierarchy`，靠 0.55 秒逐卡模拟点击抓取标题且仅支持数字键。
- `MapChoice`/`Evidence` 的 `Keyboard.current || KeyEdge` 短路写法在长按方向键时触发二次移动。

**怎么修**：
1. 新增 `WitchBookHelper.cs`（并引用 `GigaCreation.Essentials.Localization.dll`）：统一按 `WitchBookScreen._pageDataMap` + `_canvas.enabled` 判定当前页、按 `MapFloor._canvas.enabled` 判定当前楼层；结构化读取 5 类页面完整标题与正文（无 260 字截断）；直接从 `_itemButtons` + `_displayableItemMaps` 零延迟解析图标卡本地化名称。
2. 修复 `WitchBookMapAreasPatch.cs`：保留游戏已填的非空 `_displayableAreas`；为空时优先按 `GetDisplayableIdVersionPairs()` + `MapFloor.IsMatch()` 仅从生效版本楼层收集并按 `AreaKind` 去重。
3. 重写 `MapChoice.cs` 与 `ScreenAssist.cs`：选点态优先遍历 `MapPage._displayableAreas` 保证实例一致；上下键无缝遍历全部地点并补 `Home`/`End`；修复地图浏览态 `PageUp`/`PageDown` 切楼层并立即播报；朗读内容写入重读缓冲（`=` 可重听）；修复方向键短路双触发。
4. 更新 `A11yFocus.cs` 与 `UiNav.Game.cs`：为 `WitchBookUi` 增加专用过滤与排序（底部卡片 → 翻页键 → 当前页动作 → 可见页签 → 关闭按钮），接入 `WitchBookHelper.GetItemButtonLabel`，提交后立刻重扫与播报。
5. 修复 `Evidence.cs` 与 `Plugin.cs`：移除重复 `Evidence.Tick()`；证物选择与确认框补齐上下方向键 + 回车交互，并直接从数据表取名（尚未在审判证物场景实机复测）。
6. 测试基建：`SelfTest.cs` 新增 17 条魔女手册/地图断言；`tests/Suite.ps1` 强化 `map.select` 并新增 `book.browse`；`tests/lib/Harness.ps1` 改为通过 `steam.exe -applaunch 3101040` 启动并仅匹配 `manosaba` 窗口。

**实机验证（2026-12-24）**：
- `unit.selftest`：**PASS**（`SELFTEST SUMMARY total=87 pass=87 fail=0`）。
- `menu.title`：**PASS**（5/5，`A11yFocus: ui=CustomUI items=5`）。
- `map.select`：**PASS**（10/10，真实 `Adv08`：`WitchBookMapAreasPatch: _displayableAreas=5` 无重复，`End` → 牢房 (5/5)、`Home` → 淋浴房 (1/5)、`Down` → 招待所 (2/5)、`Enter` → `chosenAreaId=[String:FrontGuesthouse]` 并进入 `Adv10`）。
- `book.browse`：**PASS**（8/8，真实存档打开图鉴：`ScreenAssist: 播报 魔女手册，线索页。希罗的钢笔。二阶堂希罗原本持有的钢笔。`，零误触发 `MAPCHOICE`，`A11yFocus: ui=WitchBookUi items=7`，`Down` 移动焦点，`Esc` 正常关闭）。

### v0.1.1.0（交互层按 Framework 第 0 条纪律重整；有配音剧情默认零朗读）

**需求**（玩家）：把交互层改成符合 Framework 的形态——不新增导航模式/热键，方向键只导航控件，
左右键只调滑条；有配音的剧情不朗读任何内容（包括角色名与剧情文本），但必须进入重读缓冲。

**现象（旧交互，违反 Framework）**：
- `Alt+Shift+F1` / `Tab` 进入补丁自己的「界面导航模式」，自建 `UiNav` 焦点索引，
  每帧扫 `Resources.FindObjectsOfTypeAll<Selectable>()`；标题必须按组合键才能用方向键。
- 有配音行靠静态表判断，但 `@printDebate` 的 `src` 是 `print:Debate`，绕开 `StartsWith("debate")` 闸门；
  拿不到行 id 时 `CfgSpeakWhenUnknown` 默认 true，会把有配音行念出来。
- 重读缓冲在 `ShouldRead`/去重/说话人开关之前，缓冲可能丢名字或漏行。

**怎么修**：
1. 新增 `A11yFocus.cs`：只对当前可见的 `CustomUI` 补 `FocusObject`、显式 `Navigation` 与初始选中；
   选中项始终是游戏自己的 `EventSystem.currentSelectedGameObject`。不新增模式、不新增热键、不画覆盖层。
   扫描由 `CustomUI.HandleVisibilityChanged` 事件和“选中项失效”触发，按 2/30 帧退避；不再 0.35s 轮询
   `Resources.FindObjectsOfTypeAll<CustomUI>`。设置页淡入时控件可能被 alpha 过滤成 0 项，此时清空
   `_ui` 并退避重扫，避免“有 UI 但 0 项”后再也不扫描。
2. 左右键只改当前 `Slider.value`（`Slider.OnMove` 补丁），并在 2 帧内拒绝 `EventSystem.SetSelectedGameObject`
   把焦点移出滑条；非滑条控件由 `FocusNavPatch.cs` 在 `Selectable.OnMove` 的 Prefix 里吞掉左右
   （Toggle/Dropdown 自带的左右改值也不再生效）；上下键走游戏自己的 `Navigate`。
3. `Enter/Space` 用 `ExecuteEvents.Submit` 调游戏按钮自身提交；若游戏 `InputSystemUIInputModule.submit.action.triggered`
   已处理则跳过，防双触发。
4. `UiNav.Update()` 不再由 `Plugin.TickUiNav` 调用；旧 `CfgMenuNav` 仅保留兼容，不再驱动逻辑。
5. `Reader` 增加 `VoiceState`（Unknown/Unvoiced/Voiced），逐 `parts` id 命中配音表；
   有配音行先 `Remember(角色名：正文)`，然后完全静默（`CfgAnnounceOnVoiced` 默认 false）；
   `CfgSpeakWhenUnknown` 默认改 false；表解压失败或非旁白行查不到 id 时 fail-closed 为 Unknown；
   配 `CfgVoiceGateVersion` 自动迁移旧配置（v2 未知默认、v3 沉默键、v4 含角色名静默、v5 数字键关闭、v6 清理非法沉默键 `"0"`）。
6. `@printDebate` 的 `print:Debate` 也按议论闸门处理；重读仍直接 `Speech.Speak`，不经过闸门。
7. 生产路径删除 `InputInject.Click`：地图改调 `MapAreaFocusButton` 的 pointerClick/onClick，证物改
   `Button.onClick`；`ClickArea` 只在 pointerClick 未处理时补一次 `onClick`，不再双派发。
   地图选择态现在由 `ScreenAssist` 在 `Page_Maps` 已激活时进入（不再只看 `Tab_Maps.isOn`），
   方向键在去重后的地点间移动并播报，Enter 才调游戏点击入口；`A11yFocus` 在地图选择态跳过提交，
   避免回车误点页签。地点激活已完成：`WitchBookMapAreasPatch` 在 `MapPage.InitializeAreas` 后按游戏
   自己的 `_restrictionAreas` 重建 `_displayableAreas`，使 `OnChoiceMapAreaAsync` 的 `WhenAny` 有任务可等待。
8. `CfgChoiceHotkeys` 默认 false；选项播报改「用方向键选择，按回车确认」。`A11yFocus` 把
   `ChoiceHandlerPanel` 视为活动界面，`Choices.BlockChoiceRevert` 只放行玩家按 Up/Down 对应方向的移动，
   阻止游戏把焦点自动拉回第一项；数字键直选仍可手动打开，但不再是默认路径（Framework X7）。
9. 新增 `ToastPatch.cs`：挂游戏自己的 `ToastAppearance.SetText(string)`，把 `@toast` 横幅交给
   `Repeat.Say(text, false)`；不新建 UI、不改游戏状态。该入口是 void，规避 G15 的 UniTask 返回类型问题。
   **尚未实机触发**：本机没有可稳定直达 `@toast` 行的跳转脚本，只完成构建与静态接线验证。
10. 处刑长按：`A11yFocus.HandleExecution` 在当前焦点属于 `ExecutionButtonScreen` 时，Enter/Space
   按下调游戏自己的 `PressAsync()`、松开调 `ReleaseAsync()`；蓄满时按 `_checkIcon.alpha` 提示
   「蓄力完成，松开」。**尚未实机到达处刑场景**，只完成构建与静态接线；不能写成已验证。
11. 地图选择态：`MapPage._displayableAreas` 实机为 0（`InitializeAreas` 返回时仍没填表），
   `@choiceMapArea` 真正下发的 `_restrictionAreas` 是游戏允许名单；`MapChoice` 在
   `_restrictionAreas.Count>0` 时按选择态处理，不再误判为浏览态。方向键环形移动 + Enter 调
   `ClickArea`；同一次回车曾出现两次 `Activate`，现加 0.8 秒去重，只认第一次。
   新增 `WitchBookMapAreasPatch`：在 `MapPage.InitializeAreas` 的 Postfix 里按同一份
   `_restrictionAreas` 从子 `MapArea` 重建 `_displayableAreas`，不扩大范围、不合成鼠标；
   `OnChoiceMapAreaAsync` 的 `WhenAny` 因此有真实任务可等。

**实机验证**：
- 地图（2026-12-06，修复后真实第二天场景）：`Act01_Chapter02/Act01_Chapter02_Adv08` 打开
  `@choiceMapArea` 后 `MAPCHOICE 播报 5 个地点 => 淋浴房/招待所/往湖方向/娱乐室/牢房`；日志
  `WitchBookMapAreasPatch: _displayableAreas=6 [...]`；Down 后 `MAPCHOICE 焦点 -> 招待所 (2/5)`，
  Enter 后 `chosenAreaId=[String:FrontGuesthouse]`，随后 `Reader.Reset ... Adv10`，剧情推进成功。
  2026-12-05 的 `chosenAreaId=[-]` 失败记录保留在 `docs/交互形态判定.md` §8，作为根因证据。
- 标题：5 项播报、3 次 Down → 新游戏/鉴赏/系统设置、Enter 打开设置。
- 设置：文字页打开即种到“文字显示速度”滑条；Right×3 播报 8/10→9/10→10/10，Left 回 9/10；
  在“文本跳过模式”开关上单按 Right 只出现 `FocusNav: block UnityEngine.UI.Toggle dir=Right`，选中项 2 秒内不变，Down 才到 `_2`；非滑条左右现在已单独复测。
- 单元/套件：`unit.selftest` 69/69（`SELFTEST SUMMARY total=69 pass=69 fail=0`）；`menu.title` 5/5（`focus-title3`）、
  `story.adv` 4/4（`focus-story`）、`story.voice_gate` 3/3（`focus-voiced`），均为 2026-12-05 实跑；
  事件化 `A11yFocus` 后 `focus-final6` 复跑仍 4/4（35/46/75/183 秒）。
  2026-12-06 新增 `map.select`：真实 `Adv08` 地图、Down 到招待所、Enter 后 `chosenAreaId=FrontGuesthouse`
  并进入 `Adv10`；`unit.selftest`/`menu.title`/`story.voice_gate`/`map.select` 合跑 4/4
  （`final-map2-report.md`）。
  套件 Harness 已修 F: 游戏路径、子进程窗口查找（启动器 PID 没有窗口）、标题用例改断言 `A11yFocus`。
- 配音：`Reader.voiced[reveal] id=0101Adv02_Ema001 => 有配音，跳过正文 重读缓冲=樱羽艾玛：——不对！`，
  日志无 `[朗读]`；无配音旁白照读；紧接 `=` 得到 `重读: 樱羽艾玛：——不对！` + `[朗读] 樱羽艾玛：——不对！`。
- 选项：`run-choice-nav.ps1` 中 Down 后 `setsel2 -> ChoiceButton_Adv(Clone)`、
  `Choices: 阻止自动回拉 1 -> 0`、`[朗读] 选择了旁观，按钮`，随后进入 `Adv05` 并出现
  `Reader.voiced[...Leia003]`，确认方向键+Enter 选择了第二项。
- 单元自测：`unit.selftest` 69/69（`focus-selftest2`，环境变量被启动器清掉，改游戏根目录
  `a11y_selftest.txt` 文件触发；`Harness` 在 `Stop-Game` 清理）。

**未决**（详见 `docs/交互形态判定.md`）：地图方向键/播报/地点激活均已实机通过
（`chosenAreaId=[String:FrontGuesthouse]` → `Adv10`）；仍需注意 `WitchBookMapAreasPatch` 依赖
`MapPage.InitializeAreas` 被调用，未来游戏版本改入口时要复查。证物新点击路径尚未实机复测；
处刑长按已接 `PressAsync/ReleaseAsync` 但尚未实机到处刑场景；Toast 已接线但尚未实机触发，
HintDisplay 未接线；存档/魔女手册/对话记录/鉴赏未逐页实机；标题偶尔被隐藏
`SaveLoadUI` 抢焦点 1–3 帧；`tests/Suite.ps1` 的 `story.choice` 因 jump 停不到选项，暂标
`Skip`（手工证据已通过）。

**后续修复（2026-12-07，未升版）**：
- 标题焦点：`SeedSelection` 只在当前选中项为空/不可用时种焦点，不再每次扫描把玩家移到的位置拉回
  `Button_LoadGame`（`631c3a8`）。
- 方向键：部分界面 InputSystem 不把 Move 送给 `Selectable`，`A11yFocus.HandleVerticalNavigation`
  增加显式上下移动兜底；先延迟一帧判断游戏是否已自己移动，确认没移动才补一步，避免标题
  “按一次 Down 跳两格”。`Keyboard.current` 的边沿缺失时用 `KeyEdge` 兜底（`1736e2d`）。
  实机：标题 Down→NewGame、再 Down→Gallery、Up→NewGame，各一步；`menu.title` 5/5、
  `story.voice_gate` 3/3（tag `navfix2`）。
- 审判证物/处刑仍未完成：`docs/审判证物键盘路径.md` 记录“图鉴可打开、出示按钮无反应”的实机卡点；
  不能把本次方向键修复写成处刑已验证。


### v0.1.0.0（控制台窗口彻底不再出现；第一个「可以长期放着用」的版本）

**需求**（玩家）："最后更完整的隐藏控制台窗口完成——更准确的说是让开局控制台闪一下的效果也隐藏后确认没问题
就可以直接升级到v0.1.0.0了。"

**现象**：以前的做法是「插件加载后 `ShowWindow(SW_HIDE)` 把 BepInEx 控制台藏掉」。
但控制台是 BepInEx 在**我们插件之前**创建的，所以开局仍会闪一下黑窗口——对读屏玩家来说那是一声
突兀的窗口切换，也容易被误当成游戏崩了。

**怎么修（不猜，先看 BepInEx 自己怎么开关）**：反编译 `BepInEx.Core.dll` 的 `ConsoleManager`：
`ConsoleEnabled => EnableConsoleArgOverride ?? ConfigConsoleEnabled.Value`，也就是
「命令行参数优先，其次 `BepInEx\config\BepInEx.cfg` 里的 `[Logging.Console] Enabled`」。
命令行参数我们用不上（玩家从 Steam/双击启动），所以走配置：**包里带一份
`BepInEx\config\BepInEx.cfg`，只把 `[Logging.Console] Enabled` 设为 false**。
这样控制台**从一开始就不会被创建**，不是「建出来再藏」。

**实机验证**：关掉控制台后启动游戏，枚举该进程的全部顶层窗口，结果只有
`UnityWndClass`（可见）、`MSCTFIME UI`、`IME`（都不可见）——**没有任何 `ConsoleWindowClass`**，
也就是没有黑窗口可闪；同时 `BepInEx\LogOutput.log` 照旧写入（本次 58,929 B），
`patchedMethods=15`、`loaded v0.1.0.0` 都在，排障能力没有损失。

**给已有 BepInEx 的玩家**：**不要覆盖**这个文件。在自己 `BepInEx.cfg` 里把
`[Logging.Console]` 的 `Enabled` 改成 `false` 即可，其它设置保持原样（安装说明与常见问题里都写了）。

**发布红线相应调整**：以前「包里绝不允许出现 `.cfg`」是一条硬规则（防玩家配置外泄）。
现在包内**只允许一个** cfg：`BepInEx\config\BepInEx.cfg`。`mod\release.ps1` 的检查从
「禁止 `.cfg`」改成「白名单只有这一个路径」，其它任何 cfg（包括我们自己的
`manosaba.a11y.reader.cfg`）进包仍直接失败。

**为什么这次可以叫 0.1.0.0**：到这一版，读屏主链路（对白/旁白/说话人/文本清洗/配音闸门/重读/
选项/地图选择/出示证据/整页界面/审判倒计时与血量）、可配置项、自动化测试与安装包都实机验证过；
剩下的已知缺口（魔女手册部分卡片标题、存读档槽位名、部分自定义 UI 的逐项导航）都写在
「未验证缺口」里，不影响「装上去就能听剧情、能选、能推进」。

**文案对齐（同日补做，不动版本号）**：把 `README.md`、`NOTICE.md` 与发布包内两份玩家文档的
声明与措辞，与同作者的另一部作品仓库（《千恋＊万花》，`SenrenBanka-For-Accessibility`）**逐字对齐** ——
同一套「关于本作」「⚠️ 郑重警告」「内容边界」「合规说明」「许可」写法，同一套「不保证可用／无维护承诺／
请务必支持正版／版权方联系即配合移除」的句子。

- `README.md` 整篇重写：新增「🎮 关于本作」（开发 Acacia / Re,AER、发行 Re,AER、AppID 3101040、
  2025-07-18 发售、引擎 Unity 6000.0.48f1 IL2CPP 64 位）、「⚠️ 郑重警告」、`### 关于 BepInEx 控制台窗口`、
  「还原」、「### 构建是可复现的」、「### 分析笔记与中间产物（**故意不入库**）」、「内容边界」
  （入库 / 不入库 / 做了什么没做什么 / 第三方组件表）、「合规说明」；原「说明/安装/快捷键/当前进度/
  已知问题/构建/测试/踩坑」保留并改写，顺手修掉过期数字（「45 条断言」「11 个用例」→ 69 条 / 14 个用例、默认批次 12 个）。
- 「构建是可复现的」不是空话：两次干净构建（各自先删 `obj`/`bin`）产出的 `ManosabaA11y.dll` 逐字节相同，
  SHA-256 均为 `1471BB8A…3C3DEE1D2`（1,014,784 字节）；限定条件是同一检出路径（DLL 内嵌 CodeView 的 PDB 绝对路径）。
- `NOTICE.md` §1 的署名条款从「**请求**（而非强制）」改成与同作者其它仓库一致的**强制**措辞
  （「凡复制、修改、分发本软件…均须以显著方式标注 (a) 原始出处 (b) 「已修改」」），
  并把出处从 `Framework.git` 改成本仓库地址。这是许可附加条款的**实质变化**，单独记在这里。
- **纯文案改动，不改变任何运行时行为，所以版本号保持 `0.1.0.0`**（按「升版克制」：纯文档不动版本号）。

### v0.0.0.17（查清「CG/立绘/过场卡顿」：画面降级不是解，模组侧到此为止）

**需求**（玩家）："强力的效果还是有点弱——一旦有CG、角色例会或者过场动画出现，那么就会卡顿，
看看能不能进一步优化，如果不行就停下来，不要猜测或过度付出。"

**先量，再决定改不改**。给 `PerfProbe` 加了长帧统计（`maxMs` / `slow>100` / `slow>200` / GC 次数），
新写两个探针：`probe\run128-stutter.ps1`（推进同一段剧情）与 `probe\run129-animcost.ps1`
（跳到固定行后静止观察，排除剧情位置差异）。

| 实验 | 平均帧率 | 长帧 >100ms | 长帧 >200ms | 最坏单帧 | GC0 |
| --- | --- | --- | --- | --- | --- |
| 关闭档（基线，推进 42 次） | 13.5 | 458 | 55 | 2426ms | 82 |
| 强力档（0.0.16，推进 42 次） | 12.1 | 527 | 98 | 4054ms | 79 |
| 强力 + 停动画（推进 42 次） | 15.5 | 347 | 82 | 2774ms | 76 |
| 强力（同一设置再跑一轮） | 8.1 | 190 | 145 | 2671ms | 84 |
| 固定静止场景 · 不停动画 | 12.3~19.2 | — | — | ≤220ms | — |
| 固定静止场景 · 停动画 | 2.8~4.7（**该轮跳行没生效，场景不同，作废**） | — | — | — | — |

**能站得住的结论**：
1. **画面降级（URP 渲染缩放、阴影、纹理、窗口比例）对 CG/立绘/过场这类卡顿几乎没用**——
   强力档 12.1 帧 vs 基线 13.5 帧，差额在噪声内。这类场景是**主线程**瓶颈，不是显卡。
2. **停界面动画有可能有用，但没拿到可靠证据**：一轮 +28%、同设置再跑一轮反而 8.1 帧；
   固定场景对照的第二轮因跳行未生效作废。剧情位置不同会让帧率在 8~15 之间乱跳。
3. **GC 不是瓶颈**：三轮 GC0 都在 76~84 次/200 秒，与长帧数没有相关性。

**这一版只交付一个「可选实验开关」**（不默认生效、不改默认行为）：
- 新配置「性能 / 停止界面动画（强力档起）」，**默认关闭**。打开后从强力档起停掉所有 `Animator`
  （界面动画、立绘抖动、过场动画），换场后每 3 秒补扫新出现的；切回低档或关闭时成对还原。
- 风险写在配置说明里：极少数过场靠 `AnimationEvent` 回调推进，停动画会让它卡住，遇到就关掉。

**顺手修掉一个真 bug（写测试时抓到的）**：切档时 `Restore()` 会先把窗口还原，但
`Screen.SetResolution` 是异步的，下一档读到的 `Screen.width` 还是**缩小后**的值，于是
「原生基准」被一再改写（实测 1280x720 → 1088x612 → 762x428），越切窗口越小、极限档永远算不到
0.50×。改成**原生尺寸只记一次**、还原时一律回到原生尺寸；单元/集成断言里也加了对应检查。

**试过但没做成（按玩家要求「不行就停」，不猜也不留半成品）**：
- 原本还想做「自动跳过影片式过场」（本作 `@playMovie` 只有 3 处：`Act01_Chapter01_Adv04`、
  `Act02_Chapter01_Adv04`、`Debug_Movie`）。思路是轮询 `Naninovel.IMoviePlayer.Playing`，
  真在播就 `Stop()`。实测：`Engine.GetService<IMoviePlayer>()` 拿不到播放器（静默返回空），
  跳到 `Adv04` 播完 100 次点击也没有任何影片被触发的痕迹，**无法验证**，
  于是把这段代码整段删掉，不留「拨了也没用的开关」。
- 想过「CG 出现时降纹理/换 LOD」，实测纹理限制已经压在 1/4 且无收益，不重复做。

**按玩家要求「不行就停」——剩下的卡顿改不了**：长帧仍有几十到上百个（>200ms），
剩余大头是游戏自己的主线程工作：逐字显示的 `TextMeshPro` 每帧重建网格、UGUI 逐帧 Canvas 重建、
Naninovel 的脚本推进与演出调度。这些都在游戏代码里，外部模组只能「不画」，不能「算得更快」；
再往下压就要改文本显示逻辑，会破坏「把文本读出来」这个核心功能，所以到此为止。

**未实机复测**：`停止界面动画` 打开后逐章节的收益（样本不足）；它对靠 AnimationEvent 推进的过场的影响
（只在一段剧情里连读 27 句确认没卡死）；固定场景对照的停动画那一轮（跳行失效，作废）。

### v0.0.0.16（降分辨率进档位；「极限」档真的极限）

**玩家要求**："降分辨率是允许的，并且『极限』挡位真的需要极限，我们也说了——激进就要真的激进，
有代价本来就是正常的。"

**一、窗口分辨率进档位**（原来是单独一个默认关的开关，现在跟着档位走）：

| 档位 | 窗口分辨率 |
| --- | --- |
| 关闭 / 轻度 | 原生（不动窗口） |
| 均衡 | 0.85×（1920×1080 → 1632×918） |
| 强力 | 0.70×（→ 1344×756） |
| 极限 | 0.50×（→ 960×540） |

一律以**原生分辨率**为基准计算，所以反复切档不会越缩越小；关闭档会还原成原生。
配置项改名为「性能 / 允许改变窗口分辨率」，**默认开**（关掉则档位里其它手段照旧生效）。

**二、「极限」档再往下压**（`LowPerf.ApplyExtremeExtras`）：
- 强制最低 LOD（`QualitySettings.maximumLODLevel = 1`）+ 单骨骼蒙皮（`skinWeights = OneBone`）；
- 关掉所有 URP `Volume`（后处理/调色/泛光整条链）；
- 每台相机的 `UniversalAdditionalCameraData`：后处理、阴影、抗锯齿、抖动全关；
- 停掉所有 `Animator`（状态机每帧求值也是 CPU 成本，黑屏下动画本来就看不见）；
- `vSyncCount = 0` + `targetFrameRate = 30`。

**实机验证（`probe\run127extreme.ps1`，日志 `probe\logs\run127f-summary.txt`）**：
- `LOWPERF 极限加强: Volume=0 Animator=16 相机后处理=29 LOD=1 单骨骼 目标帧率=30`
- `LOWPERF 分辨率: 原生 1280x720 × 0.50 -> 640x360 mode=Windowed`
- 黑屏 + 动画停掉的情况下点 26 次，`Reader.say` 从 1 涨到 **13（+12 句）** → **停 Animator 没有卡死演出**
- 关闭后 `LOWPERF 极限加强: 还原 Volume=0 Animator=16`、`LOWPERF 分辨率: 还原 1280x720`、
  `还原 2493 个 UI 图元颜色 / 184 个 Renderer / 31 个相机`，再点 10 次又涨 6 句

**代价（玩家已确认接受）**：画面全黑、窗口变小、所有动画停止、后处理消失。

**测试**：单元断言 61 → **67 条**（`ResolutionScaleFor` 的 6 条映射断言：关闭/轻度=1.00、
均衡=0.85、强力=0.70、极限=0.50、单调下降）；`perf.lowmode` 15 → **20 条断言**
（新增三档分辨率与「极限加强」、还原分辨率）。`unit.selftest` PASS 34s（67/67）、
`perf.lowmode` PASS 155s（20 条）。

**尚未实机复测**：极限档在 ADV/审判场景的帧率收益（本轮只证明「黑屏+动画停掉后仍可玩、能还原」）；
以及「允许改变窗口分辨率」关闭时切档是否真的不动窗口（代码里走的是跳过分支，未单独取证）。

### v0.0.0.15（低性能模式扩到五档并改名；新增「极限」档＝只剩黑窗口）

**需求**（玩家）："优化的确明显了，但我还是想要增加更多挡位，调整当前挡位名称，
我们的『极限』挡位会丢弃所有画面，只剩下一个黑窗口。"

**改名**（旧名仍认，cfg 会自动迁移）：

| 旧名（≤0.0.0.14） | 新名（0.0.0.15） |
| --- | --- |
| 保守 | **轻度** |
| 普通 | **均衡** |
| 激进 | **强力** |
| — | **极限**（新增） |

按 `Alt`+`Shift`+`F2` 现在是五档循环：关闭 → 轻度 → 均衡 → 强力 → 极限 → 关闭。
解析器同时认中文/英文/数字/旧名（`TryParseMode`），旧 cfg 里写「激进」也能正确读成「强力」，
并在启动时打一条 `[a11y] cfg 迁移：低性能模式档位 激进 -> 强力` 写回新名字。

**极限档做什么**（`LowPerf.CullAllRendering`）：把画面整个丢掉，屏幕上只剩黑窗口——
- 31 个相机：`cullingMask = 0`、清屏色改纯黑（保留实例，ScreenSpaceCamera 的 UI 还要 worldCamera）；
- 184~305 个 Renderer（立绘/背景/特效）：`enabled = false`；
- 2565~2575 个 UI 图元（对话框/按钮/标题/TMP 文字）：**颜色刷黑**；
- 配合前面几档的 URP/质量降级与关柔边阴影。

**为什么用「刷颜色」而不是关 Canvas / CanvasRenderer.cull**：UGUI 的 `GraphicRaycaster`
只对「已注册到 GraphicRegistry 且未被 cull」的图元做射线检测。一旦关 Canvas 或设
`CanvasRenderer.cull`，**鼠标点击也会一起失效**，游戏就彻底推不动（软锁）。
颜色不参与射线判定，所以这是唯一能「全黑但还能玩」的做法。

**实机验证（`probe\run127extreme.ps1`，日志 `probe\logs\run127a-summary.txt`）**：
- `LOWPERF 极限: 相机=31 renderer=184 灯光=0 UI图元刷黑=2565（点击仍然可用）`
- 黑屏期间持续点击 26 次：`Reader.say` 从 1 涨到 13（**+12 句**）→ 证明剧情照样能推进；
- 关闭后：`还原 2565 个 UI 图元颜色 / 还原 184 个 Renderer / 还原 31 个相机`，
  再点 10 次 `say` 又涨 5 句 → 还原后一切正常。
- 同一轮日志里还意外留下了**真实按键**的证据：`LOWPERF 档位: 关闭 -> 轻度（玩家按键）` …
  `强力 -> 极限（玩家按键）` 连续两次完整循环（玩家自己在机器上按 `Alt`+`Shift`+`F2`），
  说明真实组合键与五档循环是通的（此前 0.0.0.13/0.0.14 只能用测试钩子验证）。

**新增配置**：「性能 / 允许极限档（画面全黑）」，默认开。关掉后循环到「极限」时只播报档位名、
不改画面（供怕误触的玩家用）。

**单元断言**：59 → **61 条**（五档解析 + 旧档名仍认 + 默认关闭），另有 `perf.lowmode`
用例改成五档阶梯（25s 轻度 → 55s 均衡 → 85s 强力 → 115s 极限 → 145s 关闭，14 条断言含极限档与还原）。

**尚未实机复测**：极限档在 ADV/审判场景的具体帧率（本轮只证明了「黑屏后仍可玩」与「能还原」），
以及「允许极限档」关闭时循环到极限档的表现。

### v0.0.0.14（低性能模式改成「关闭 / 保守 / 普通 / 激进」四档循环）

**现象**：0.0.13 的低性能模式只有一档，玩家反馈「优化似乎很有限，能不能更激进」。
复查还发现上一版文档里的结论站不住：0.0.13 写「画面降级没有测出帧率提升」，
但那是在 ADV 场景测的，而 ADV 场景的渲染成本本来就不高；标题与演出场景完全不是一回事。

**怎么修**：把低性能模式做成四级阶梯，按开关键（默认 `Alt+Shift+F2`）在四档之间循环。

| 档位 | 做了什么 | 实测（标题画面，每档 30 秒） |
| --- | --- | --- |
| 关闭 | — | ≈10.5 FPS |
| 保守 | URP 降级（详见下）+ 关柔边阴影 | ≈14.4 FPS（+37%） |
| 普通 | 再降渲染缩放 0.65、质量等级最低、纹理半分辨率、抗锯齿/阴影关、LOD 0.7 | ≈17.3 FPS（+65%） |
| 激进 | 再降到 0.5 渲染缩放、纹理 1/4、关各向异性与实时反射、关 VSync 锁 30 帧、停粒子 | ≈20.5 FPS（+95%） |

- 保守档的 URP 细节：`renderScale=0.8`、`msaaSampleCount=1`、关主光阴影与软阴影、
  `shadowDistance=0`、`shadowCascadeCount=1`、`maxAdditionalLightsCount=0`。
- **换档先全量还原再应用**：这样「激进 → 关闭」也不会漏还某项设置（代价是换档瞬间有一小段卡顿）。
- **「降低窗口分辨率」不放进档位**：它会改变窗口大小，读屏用户依赖固定窗口位置，
  所以仍是单独一个默认关闭的开关，只有玩家自己打开才跟着生效。
- 关掉（或插件卸载）时逐项还原：URP 七项、质量设置十二项、被关掉的柔边阴影实例、被停掉的粒子、分辨率。
- 低帧率仍**只提醒不自动切档**，提醒文案改成「可以切换低性能模式的档位」。

**上一版结论的更正**：0.0.13 的「画面降级无收益」只在 ADV 场景成立。
本轮在标题画面实测**四档差别非常明显（10.5 → 20.5 FPS）**，所以这个功能值得留着；
文档里已改成「收益取决于场景」，不再用一次实验概括全游戏。

**验证**：`tests` 用例 `perf.lowmode` 改成四档阶梯（40s 保守 → 70s 普通 → 100s 激进 → 130s 关闭，
12 条断言含三条「已还原」）；单元断言 54 → **59 条全绿**（新增 5 条档位解析/默认关闭断言）。

**尚未实机复测**：ADV/审判场景下四档各自的帧率（本机自动化只能停在标题画面跑完阶梯），
以及真实按键 `Alt+Shift+F2` 的循环（自动化键盘注入被系统挡掉，靠单元断言 `TryParseMode` +
四档切换日志间接覆盖）。

### v0.0.0.13（低性能模式：插件侧降开销 + 可选画面降级）

**现象**：用户提出「这台机器上游戏很卡，希望有一个低性能模式让游戏更流畅」，并
接受先探查再决定的流程（`m03246`）。

**先量了三件事**（`PerfProbe`，`MANOSABA_A11Y_PERFDIAG=1`，测试机 兆芯 KX-U6780A + ZX C-960）：
1. 帧率 1.8~14 FPS、帧时间 71~570ms，`focused=True`；
2. 场景里 803 个柔边阴影（TrueShadow）、77 个 Canvas；URP `renderScale=1.0 msaa=4 shadowDist=150 addLights=8`；
3. **插件自己每帧 10~13ms**（`ev≈5.7ms` + `screen≈3~10ms` + `uinav≈0.7ms`）——
   这部分是纯浪费，和画面无关。

**分阶段实验（`MANOSABA_A11Y_PERFTEST=1`）**：第 70 秒把 URP 压到最省（renderScale 0.8、
关 MSAA/主光/软阴影、shadowDist 0、addLights 0），第 140 秒再关掉 581 个 TrueShadow →
**前后帧率都在 ≈8 FPS 的噪声区间**。结论：这台机器是**主线程瓶颈，不是显卡瓶颈**，
画面降级在这里没有收益。所以低性能模式不能只做画面，必须先把插件自己的开销压下去。

**怎么修**：
- 插件侧限频（`0.0.0.12` 已先落地，无视觉代价）：`Evidence` 的门控判断改成每 0.4 秒算一次、
  `ScreenAssist` 空闲时 1.5 秒扫一次 → `ev` 5.7ms→1.1~1.9ms、`screen` 3~10ms→1.1~3.2ms。
- 新增 `LowPerf.cs`（默认关闭，配置「性能」组）：
  - `Alt`+`Shift`+`F2` 或配置「低性能模式」开关；开启/关闭都念一句。
  - 四档，可单独关：**降低 URP 画质**（renderScale 0.8 / MSAA 关 / 主光与软阴影关 /
    shadowDist 0 / cascade 1 / addLights 0）、**关柔边阴影 TrueShadow**、
    **降低渲染分辨率**（默认关闭：会改窗口大小）、**插件侧降开销**（恒开，无视觉代价）。
  - 关闭模式或插件卸载时**还原所有改过的设置**（保存原始值 + 逐个还原被关掉的组件）。
  - 低帧率只**提醒**不自动切：连续 30 秒平均低于 15 帧时念
    「当前帧率较低，约 N 帧。按 Alt+Shift+F2 可以开启低性能模式。」（10 分钟内最多一次）。
- 为什么默认关闭、且不自动切：改画面属于替玩家做决策，读屏用户尤其依赖固定的
  窗口大小/对比度；所以只提供入口 + 提醒。

**实机验证**（`probe\run126-lowperf.ps1 -Tag lowperf-live2`，`TEST_LOWPERF=1` 40s 开、75s 关）：
```
[a11y] TEST LOWPERF: 开启 (t=40.1)
LOWPERF URP: renderScale=0.80 msaa=1 mainShadow=False shadowDist=0
LOWPERF TrueShadow: 关闭 579 个柔边阴影组件
LOWPERF 已开启（自动化测试）：urp=True noShadow=True lowRes=False
[a11y] TEST LOWPERF: 关闭 (t=75.0)
LOWPERF URP: 已还原画质设置
LOWPERF TrueShadow: 还原 579 个柔边阴影组件
LOWPERF 已关闭（自动化测试）：设置已还原
```
同轮还抓到提醒链路：`LOWPERF 低帧率提醒: fps=10.1 未开启低性能模式` →
`[朗读] 当前帧率较低，约 10 帧。按 Alt+Shift+F2 可以开启低性能模式。`
开启前后帧率：开启段 14.4/14.3/14.3 FPS、关闭后 12.4/10.9 FPS——**本机噪声太大，
不能声称画面降级带来提升**；诚实的说法是「收益主要来自插件侧限频」。

**单元断言**：52 → **54** 条（`lowperf.默认关闭`、`lowperf.开关键可解析`），
`SELFTEST SUMMARY total=54 pass=54 fail=0`。

**尚未实机复测**：组合键 `Alt+Shift+F2` 的真实按键链路（本机自动化键盘注入被系统挡掉，
只由 `Hotkey.Parse` 单元断言覆盖）；降低渲染分辨率档（默认关闭，本轮未开）；
不同显卡机器上画面降级的收益。


### v0.0.0.12（开发者选项改成「跳转到指定剧情」）

**背景**：v0.0.0.6 查清发行版里游戏自带的开发者面板根本打不开
（`DebugOptionsBase.s_debugManager == null`，`DebugPanel` 只是从未实例化的预制体）。
玩家提出：既然跳转剧本已经研究明白，那开发者选项就用「跳到指定剧情」。
v0.0.0.9 已经验证过 `ScriptPlayerExtensions.LoadAndPlayAtLine`（当时靠环境变量
`MANOSABA_A11Y_JUMP_LINE` 直达 `Trial04` 第 327 行），现在把它做成玩家可操作的菜单。

**怎么做**：
- 新增 `mod\src\ManosabaA11y\ScriptJump.cs`：配置「其它 / 允许剧情跳转（开发者）」
  （默认**关**）打开后，`Ctrl+Alt+Shift+F3` 开关菜单；上下键换剧本、翻页键跳十个、
  Home/End 到首尾、数字键输入起始行、回车跳转、Esc 退出。
- 菜单数据源是生成的 `mod\src\ManosabaA11y\ScriptIndex.cs`（440 条**剧本路径**，
  由 `tools\gen_script_index.py` 从 `textassets` 索引生成，**不含任何台词原文**）。
- 跳转本身走 `Naninovel.UniTaskExtensions.Forget(ScriptPlayerExtensions.LoadAndPlayAtLine(sp, path, line, 0))`。
- 菜单打开时 `FocusGate.CanReadChoiceKeys()` 返回 false，0-9 只用于输入起始行，
  不会被选项 / 地图 / 证物层同时读走。
- 删除 `DevPanel.cs` 以及 csproj 里随之无用的 `GigaCreation.Tools.Debugging.*` / `UniRx` 引用
  （那段代码在发行版里永远打不开面板，留着只会误导）。
- 无障碍纪律：**不做任何自动跳转**，没有定时器、没有「卡住就帮你跳」；菜单提示走
  `Repeat.Say` 而不是剧情重读缓冲（避免跳转提示被 `=` 当成剧情念出来）。

**顺手修**：`TextProc` 的 `<br>` 处理在 0.0.0.10 之后仍会把「的<br>全」念成「的，全」的
个别情况（`BrEvaluator` 左邻黑名单已含常见助词，本轮审计复测 440 个剧本 0 命中）。
本版另修：`Plugin.cs` 里 `TestScriptJump` 必须在测试钩子总闸之后才可能被置位，
否则玩家 shell 里残留环境变量就会被动跳剧情。

**验证**：
- 单元：`SELFTEST SUMMARY total=52 pass=52 fail=0`（新增 5 条 `scriptindex.*` 断言：
  数量 ≥400、含已知剧本、含系统脚本、无重复、查不到返回 -1）。
- 实机（`probe\run125-scriptjump.ps1`，`MANOSABA_A11Y_TEST_SCRIPTJUMP=1` 由插件内部驱动
  同一套菜单代码）：详见本版提交前的探针日志 `probe\logs\jump-live-summary.txt`。
- **尚未实机复测**：真实按键（本机自动化环境的键盘注入被系统挡掉，`Ctrl+Alt+Shift+F3`
  与方向键只能由玩家亲手确认）、跳到「非 Act 开头」的剧本（如 `System/System_Title`）后的表现。

### v0.0.0.11（审判台词不自动朗读 + 重读键改为 `=`）

**现象 1**：玩家实测“魔女审判”期间，论战台词的语音与 TTS 同时响，互相盖住。
**后果**：反而听不清台词；而且论战台词本来就带配音，读两遍是噪音。
**怎么修**：`Reader.SpeakNow` 里对 `src.StartsWith("debate")` 的来源不再发声，
但**仍写入重读缓冲**（`Remember(line)` 在门控之前就已经调用）；
新增开关「朗读 / 朗读审判议论」（默认关），想当普通对话听的人可以打开。
为什么不能用现有配音闸门代替：议论路径（`debate:add` / `debate:set`）拿不到行 id，
`VoiceLineIds` 永远命中不了。

**现象 2**：重读键默认 `Backspace`，与游戏自带的“返回上一句”冲突（玩家实测）。
**后果**：一按就同时触发游戏回退与我们的重读，两个动作打架。
**怎么修**：默认改为 `=`（`KeyCode.Equals`）。`Hotkey.Parse` 原本不认 `=` 这个符号
（`Enum.TryParse("\=")` 失败 → 玩家会得到一个永远不触发的键），现已显式映射
`=` / `＝` / `Equals` → `KeyCode.Equals`；`InputSysKeys` 跟着补了映射。
**cfg 迁移**：只有当旧值**完全等于** `Backspace` 时才改成 `=`，不碰玩家自己改过的键。

**实机验证**：`SELFTEST PASS hotkey.等号` / `SELFTEST PASS hotkey.Equals别名`；
重读键登录行变为 `[a11y] 重读按键== -> KeyCode.Equals`。
**本版未实机复测**：议论台词「不朗读但可重读」只做到代码与单元层验证，
实机需要打到审判论战段（可用 `MANOSABA_A11Y_JUMP_LINE="Act01_Chapter01/Act01_Chapter01_Trial04|327"`
附近的议论行）。


### v0.0.0.10（8 份审计报告回填：文本边界/说话人/交互与合规）

**起因**：上一版交付后派了 8 个只读子代理分头审计（文本清洗 / Harmony 补丁 / 界面导航 / 交互竞态 / L2 契约 / 配置 / 测试套件 / 合规）。
本版只收回“修完能定量验证”的那些，没修的列在末尾。

**怎么修的（逐条）**
1. 文本：`<br>` 左侧是「的/是/了/在/地/得…」时不再补逗号（语料里 1,353 处）；`<br>　` 造成的孤立空格删掉（
   3,342 处）；ruby 的拉丁旁注（Balloon / SALAMANDER…）只读正文；破折号后不再叠逗号；句末句号不再被剥。
2. 说话人：行 id 反推作者（`0101Trial01_Sherry001 → Sherry`），但**必须能查成中文名**才用——否则
   `…_Narrative001` 会被反推成作者 `Narrative`，旁白就被念成英文名。`TextProc.Speaker` 对未映射的纯西文 id 现在返回空串。
3. 补丁：删掉结构性无效的 `UITextPrinterPanel.AddMessage`（两个具体面板都 override）；`Type.GetType`
   静默降级改成 `AccessTools.TypeByName` + 失败打 LogError；新增倒计时 / HP / 提交事件三类 void 补丁。
4. 交互：地图选择**只派发一次**点击（先真实输入注入、失败才回退合成）——run117/118 的“选食堂走了医务室”就是两次点击造成的；
   注入前加坐标越界检查；证物层改成“先点后诵”（点击失败不再谎报“已选中”）；三层共用一个
   焦点门（`FocusGate`）：游戏窗口不在前台时不响应 1-9，避免玩家在别的程序里输数字就把选项点了。
5. 配置：`退出前二次确认` 默认对象名改成实机取证的 `Button_Exit`（原来默认留空→永不生效）；
   `沉默按键` 默认改空（`0` 不是合法键名，每次启动都报警）；删掉 4 个零读取开关；
   `MANOSABA_A11Y_TEST`/`DIAG` 不再把 `界面诊断日志` 永久写进玩家 cfg（改成纯内存）；加两条 cfg 迁移。
6. 安全：测试钩子总闸（没有 TEST/DIAG 环境变量时所有 `*_TEST_*` 一律不生效）。
7. 测试：`Skip` 过滤修复（原来被 `if ($Only.Count -gt 0)` 包着——Skip 永远不生效）；用例厂时看门狗；
   `Clear-A11yEnv` 补齐 9 个环境变量；单元断言 26 → **45** 条（新增文本边界 8 条 + L2 接线 6 条 + 配置默认值 2 条）。
8. 合规：把 `evidence/raw/`、`re/raw/`、`re/lead/` 从 git 索引移除（561 个文件）并加回忽略；
   `tools\check-staged.ps1` 的禁用路径/扩展名补上 `evidence/raw/`、`*.bin`、`*.nson`。

**实机验证**（`tests\Suite.ps1 -Only unit.selftest`）：`SELFTEST SUMMARY total=45 pass=45 fail=0`。

**本版未修（已已存在的审计清单，下一版继续）**：快进停止补念、手机消息/表情朗读（需先有数据源）、
警告级的界面导航细节（下拉框读 Item1、滑条值念两遍、组总览只列 6 组）、测试套件的 JUMP 生效校验与部署新鲜度校验。


### v0.0.0.9（审判「出示证据 / 选证物」：纯图标的证物卡也能听懂）

**现象**
审判到了要出示证据时，游戏会打开魔女手册并限制成只剩「证物」页，底部胶片条是一排
**纯图标**的证物卡（`WitchBookItemButton` 的 `_label` 是空串、子树里也没有 TMP 文本），
读屏用户既听不到有哪些证物，也没有任何可聚焦的文字。

**三层根因**
1. **`IsPresentEvidenceMode` 在真正的选证物界面里也是 `false`**（实机 ev1 日志：手册确实被
   限制成只剩证物页、`PresentEvidenceButton` 已亮，但 `mode=False`）。所以「盯着这个标志」
   永远不会触发。
2. 证物卡没有文字，名字只出现在「选中之后页面右侧的标题」里，必须点一下才知道叫什么。
3. 「出示证据」按钮挂在 **WorldSpace Canvas** 上，`canvas.worldCamera` 为 null，用
   `WorldToScreenPoint(null, …)` 算出来是负坐标（实机 `screen=-7,-2`），点击落到屏幕外，
   表现就是「念了『已出示证据』但游戏毫无反应」。

**怎么修**
1. 门控改成读游戏自己的限制：`WitchBookScreen.RestrictionCategories` 里**必须含 `Clue`**，
   且 `RestrictionAreas` 为空（地图选择时 areas 非空，交给 `MapChoice`，两边不抢）。
2. 名字枚举：一张一张真实点击证物卡 → 读页面标题 → 缓存到 `Dictionary<int,string>`
   （不缓存会每 0.5 秒重扫、反复枚举，实机 ev2 撞到过）。枚举结束回点第一张，恢复选中态。
3. 注入点击前先算屏幕坐标并做**边界检查**：越界只记日志、不点击（避免点到别的按钮）。
   WorldSpace 画布回退 `Camera.main` 取事件相机。
4. 交互按「不替玩家做决策」设计：**数字键 = 选中并播报名字**，
   **回车/空格 = 出示**（随后进游戏自己的确认框）；确认框照读文案与按钮，数字键选「返回/是」。
   我们**永不**自动回答「是」。

**实机证据（0.0.0.9，`probe\run124-evdialog.ps1`）**
- `EVIDENCE 名字枚举完成: 1=二阶堂希罗原本持有的钢笔`
- `EVIDENCE 播报: 请出示证据。可选的证物共 1 件：1、二阶堂希罗原本持有的钢笔。按数字键选择。`
- `EVIDENCE 数字键 1 -> 二阶堂希罗原本持有的钢笔` → `EVIDENCE 注入点击 name=Button screen=309,250 canvas=WorldSpace`
- `EVIDENCE 对话框: 确定要提交此项证据吗？。1、返回。2、是。按数字键选择。`
- `EVIDENCE 对话框数字键 2` → `EVIDENCE dump … idx=191` → **`idx=197`**（剧本真的过了
  `@choiceEvidence` 那一行，证据提交成功）。

**尚未实机复测**
- 多件证物的列表播报（本次这一处只有 1 件）。
- 确认框选「返回」之后的返回路径。
- 全部 61 个含 `@choiceEvidence` 的审判脚本只抽了 `Act01_Chapter01_Trial04` 第 327 行验证。
- 自动化用例目前仍默认跳过（见 `tests\README.md`）：要跨「3 选 1 → 剧情连开线索页」才到
  这一步，6 FPS 下点击不稳；靠 `MANOSABA_A11Y_JUMP_LINE` 跳行复现。

### v0.0.0.8（地图页选择地点：读游戏自己的允许名单 + 数字键 + 真实输入注入）

**现象**（用户反馈 + 截图）
- 审判/剧情里出现「要去哪里」的地图时，读屏用户既听不到哪些地点可去，也点不到。
- 旧版（0.0.0.7）只能按「当前楼层 + 名牌是否可见」猜：run97 实机把**命令没允许**的「图书室」
  也念了出来，选它游戏会自动落回默认项（玄关大厅）——等于给了一个假选项。

**根因（三层）**
1. 权威名单不在我们手里：`@choiceMapArea MapAreaNames:…` 的参数在运行时落到
   `WitchTrials.Views.MapPage._restrictionAreas`（`IReadOnlyCollection<MapAreaKind>`，
   interop 的接口没有 `Count`，要 `TryCast<List<MapAreaKind>>()` 才取得出条目）。
2. 跨楼层地点是**可点**的：run112 直接点 2F 的娱乐室，剧情正常进 `Adv32`；
   之前「只列当前楼层」是因为切楼层会出下文第 3 条的事故。
3. **合成点击游戏不认**：`onClick.Invoke()` 甚至 `ExecuteEvents.pointerClickHandler` 都派发了
   （诊断 `点击派发 ok=True`），`OnChoiceMapAreaAsync` 依然不返回、地图页一直不关（run117/118）。
   本作只启用新 Input System，必须往 `InputSystem` 事件队列里塞真实的鼠标按下/抬起。

**怎么修**
- `MapChoice.cs` 新增 `_allowedKinds`：从 `MapPage._restrictionAreas` 读名单，`live` 判据改成
  「在名单里 + 有按钮 + 可点 + 有名字」，读不到名单才退回旧判据（当前楼层 + 名牌可见）。
- 播报跨楼层分组，一次念全（用户 2026-10-31 选定「立刻念全」）：
  `地图上可前往 8 个地点：在1F：1、会客厅。… 在2F：7、娱乐室。在地下1F：8、牢房。按数字键选择。`
- 数字键 → `ClickByInput()`：`RectTransformUtility.WorldToScreenPoint` 换算屏幕坐标，
  再 `InputInject.Click(x,y)` 走 InputSystem 队列；合成派发保留作兜底。
- 名单超过 9 项时 `PageUp`/`PageDown` 在**名单内**翻页（用户 2026-10-31 选定），
  不在名单内时才是浏览态的楼层切换；选择等待期间禁用楼层切换（见事故 2）。
- `ScreenAssist.SimulateEscape()` 补上「正在选地点就不许关手册」的保护（和真实 Esc 一致）。

**实机证据**（`probe\logs
un11x-summary.txt`、`tests
eports\map*.md`）
- `MAPCHOICE 扫描 areas=33 page=ok dispLen=29 restr=名单(8) choiceMode=True`，
  8 条与剧本 `@choiceMapArea MapAreaNames:BasementHallway,Lake,Lounge,EntranceHall,Infirmary,MessHall,RecreationRoom,Showers` 完全一致。
- 数字键 3 → `chosenAreaId=String:MessHall` → `Adv31「艾玛她们为了调查，来到了食堂」`
- 数字键 7（2F）→ `chosenAreaId=String:RecreationRoom` → `Adv32「艾玛她们来到了娱乐室，看见正靠在沙发上的可可」`
- 数字键 8（地下1F）→ `chosenAreaId=String:BasementHallway` → `Adv26「决定前往最有可能找到证据的尸体目击现场」`

**事故（修之前踩到的）**
- 选择等待期间点手册底部楼层条 → `OnChoiceMapAreaAsync` 的 await 被挂断，加载界面永久卡死
  （run105/106，`HOOK loadingUi visible=True` 后再也不变 False）。→ 选择态禁用楼层切换。
- 自动化脚本在地图选择期间还每 3 秒点屏幕中央 → 真的点中地图地点、以它完成选择，
  于是「数字键选娱乐室」看起来走错分支（run115）。→ 检测到选择态立即停止点击。

**尚未实机复测**
- 名单超过 9 项时的翻页：当前剧本里最大 8 项，代码路径只有编译验证。
- 浏览态（非选择）用 `PageUp/PageDown` 翻楼层。

### v0.0.0.7（魔女手册/记录整页界面：自动播报 + Esc 关闭）

**现象**（用户 2026-10-31 反馈 + 三张截图）：进魔女手册「记录」页后**出不来**；「地图」页
按导航走不到地点，只会念「未命名开关」。日志实测：
`[画面外或点不到] …/WitchBookUI/Wrapper/CloseButton`、
`[画面外或点不到] …/Page_Maps/ItemButtonPool/WitchBookItemButton(Clone)`、
`[画面外或点不到] …/ItemList/Pagination/MovingArrows/ButtonNext`。

**后果**：读屏玩家一旦打开手册就可能被关在里面（只能 Alt+F4），地图页等于不可用。

**根因**：平台层的可达性判定（`UiNav.VisiblyClickable`：CanvasRect 相交 + 从控件中心打
UI 射线，只认打到自己/子物体）被**书本打开动画的全屏 CanvasGroup** 骗了——射线先打到那层
遮罩，于是真实的关闭按钮/地点按钮全被判成「点不到」。地图地点本身还不是 Selectable
（`WitchTrials.Views.MapAreaLabel` 只是 TMP 标签），平台层根本不扫。

**怎么修**（新增逐作层 `ScreenAssist.cs`，不动平台层）：
1. **自动播报**：`WitchBookUI` / `LogUI` 可见时，每 0.5s 扫一次，念「界面名，页签。内容：…」；
   内容只取**当前页**（`Page_<页签>` 子树），避免把别的页也念出来。
2. **地图页专用**：取当前楼层容器（`F1_1`/`F2_1`/`F2_2`/`B1_1`）下的 `MapAreaLabel._label`
   文字，念成「1F：会客厅、玄关大厅、…」。这些标签的 CanvasGroup 平时 alpha=0，
   所以这一条**故意不看可见性**（文字齐全，只是没显示）。
3. **Esc 关闭**：每帧查 Esc（本作 6 FPS，0.5s 节流会漏掉快速按键），找到
   `WitchBookUI/Wrapper/CloseButton` 直接 `onClick.Invoke()`，念「已关闭魔女手册。」。
4. 内容过滤：跳过 `Description` 这类本地化键名（`LooksLikeKey`）。

**实机证据（run86–run91，`probe\run86-book-assist.ps1`：读取→存档槽 1→手册→地图页）**：
- `ScreenAssist: 播报 魔女手册，线索页签。内容：二阶堂希罗原本持有的钢笔。`
- `ScreenAssist: 播报 魔女手册，地图页签。内容：1F：会客厅、玄关大厅、审判庭入口过道、食堂、厨房、审判庭、接客室、医务室、杂物处、女厕、日光房、淋浴房、中庭、监牢入口、招待所、火精之室、水精之室、地精之室、仓库、围墙、往湖方向、往花田方向。`
- `ScreenAssist: Esc 关闭 魔女手册（path=Naninovel<Runtime>/UI/WitchBookUI/Wrapper/CloseButton）`

**尚未实机复测**：真实键盘 Esc（本机自动化环境的键盘注入被系统挡掉，`SendInput` 返回 0；
关闭逻辑用 `MANOSABA_A11Y_TEST_ESC=1` 钩子验证）、`LogUI`（对话记录）页的实际念法。

**测试**：`tests\Suite.ps1` 新增 `book.assist` 用例（读取存档槽 1 → 点书本 → 断言播报 →
`TEST_ESC` 钩子断言关闭），并把整套用例的点击改成「相对坐标 + ClientToScreen」；全量
`full5` 跑出 **11/11 通过**（此前因坐标/键盘注入问题会集体红）。

### v0.0.0.6（开发者面板：查清发行版里没有，开关默认关）

**现象**：玩家希望用游戏内置开发者面板（Ctrl+Alt+Shift+F3）减少测试负担。

**实机查证（run76–run82，`MANOSABA_A11Y_DEBUGUI=1` 一次性侦察）**：
- `DebugOptionsBase.s_isInitialized=true`，但 `s_debugManager=null` —— 发行版里游戏自己**没有创建**调试管理器。
- `DebugPanel` 只有 **1 个 prefab 资产**（`scene=<prefab/无场景>`、`parent=Wrapper`、`activeInHierarchy=False`），
  从未被实例化；`EnableDebugModeButton` 与 `DebugCommandButtons` 同样只有 prefab / 未激活。
- 因此 Ctrl+Alt+Shift+F3 在**发行版**里没有面板可开；这是开发构建（Editor / Dev Build）的功能。

**做了什么**：
- 新增配置「其它 / 允许激活开发者选项」（**默认关闭**，按玩家要求）：打开后补建 `DebugManager(true)`、
  翻转 `IsDebugMode`，并把 `DebugPanel` prefab 实例化后挂到场景 Canvas 上（尽力而为）。
- 组合键读取改走 `Plugin.SpecDown`（Win32 `GetAsyncKeyState` 全局兜底 ∪ 新 Input System）：
  run77 起日志稳定出现 `DevPanel: IsDebugMode -> true/false`，说明**组合键本身可用**，
  只是发行版没有面板可显示（面板对象 activeInHierarchy 仍为 False / 画面上看不到）。

**结论**：开关保留给开发构建；发行版里按了也不会出现面板，默认关闭，避免玩家误以为游戏坏了。

### v0.0.0.5（功能键读取接上「新 Input System」+ 全局键预热）

**已实机验证（2026-10-29 18:11，run71：`say=56 voiced=34 重读=3`）**

- 修：**退格 / 沉默 / 导航组合键在某些启动方式下读不到**。
  - 现象：同样的部署，`重读` 有时能出、有时整轮一条都没有；KEYDIAG 里
    `reading=True available=True` 但 `back=False`。
  - 根因（两层）：
    1. `Hotkey.Down` 的全局兜底依赖 `Hotkey.GlobalHeld` 委托，而它只在
       `GlobalKeys.Reading` 被**第一次访问**时才接线；启动早期如果没有别的代码碰过
       `Reading`，前几帧（甚至整轮，如果 `TickUiNav` 没跑）功能键就是静默失效。
    2. 本作只启用新 Input System，平台层的 Win32 `GetAsyncKeyState` 是一路兜底，
       但自动化环境里 `keybd_event` 注入的键不一定进 async key state
       （同进程自测 `sawKey=False`），于是测试脚本永远验证不到这两个键。
  - 怎么修：
    - `Plugin.Load()` 里主动访问一次 `GlobalKeys.Reading`（触发平台层懒同步）并把
      `reading/available/backspaceHeld` 写进日志；
    - 新增 `InputSysKeys`（`mod\src\ManosabaA11y\InputSysKeys.cs`）：用游戏自己的
      `UnityEngine.InputSystem.Keyboard.current` 读「这一帧刚按下」，覆盖字母/数字/
      功能键/方向键/退格等配置里可能写的键；
    - `Plugin.SpecDown(spec)` = `Hotkey.Down(spec)` **或** `InputSysKeys` 同语义判断
      （修饰键也按配置严格匹配，没写的修饰键要求没按住，避免抢游戏按键）；
      退格/沉默/导航组合键都改走它。
  - 验证：run71 `重读: 樱羽艾玛：牢、牢房……！？为什么！？`（有配音行也能用 TTS 重读）、
    `重读: 艾玛早早地洗了澡，换了睡衣，早早地钻进了被窝里`；手工注入 Backspace 同样命中。
  - 备注：这一版**没有改平台层**，逐作层只做「多一路读取」，平台层的 `Hotkey`/`KeyEdge`
    依旧是主路径（真实玩家两条路都能读到，并集无副作用）。
### v0.0.0.4（魔女手册命名 + 审判实机验证 + 配音报名字改默认关）

**已实机验证（2026-10-29，Unity 6000.0.48f1 / IL2CPP / BepInEx 6.0.0-be.788）**

- 修：**魔女手册里一串「未命名开关/未命名按钮」**（玩家实机反馈「有很多未命名控件」）。
  - 取证：玩家日志里 44 条 `[UiNav] 未命名控件`，按路径分组 = 页签 `Tab_Maps`(17)、`Tab_Notes`(10)、
    `Tab_Rules`(3)、打开手册的 `WitchBookButtonUI/Wrapper/Button`(9)、`PresentEvidenceButton`(5)。
  - 根因：这些页签只有 `CanvasGroup`+`RebuildableLabel`，**TMP 文字挂在未激活的子物体上**，
    平台层的 `OwnTextOf` 只认激活文字 → 一个字都取不到；按钮本身对象名又太泛（`Button`/`Wrapper`）。
  - 改法（都在逐作层 `UiNav.Game.cs`，平台层未动）：
    1) `NameAlias` 补页签（线索/人物/地图/规定/记录）、出示证据、魔女手册、分页箭头（上一页/下一页）、
       `LoupeButton`（放大查看）；
    2) `PathAlias` 补**地图全部 29 个地点**（医务室/审判庭/图书室/…，中文名取自游戏自己的
       `CustomUI.txt` 的 `WitchBook.Map.*`，不是我们编的）与楼层容器（F1_1/F2_1/F2_2/B1_1）；
    3) `GameLabelOf` 增加「NameAlias 祖先」与 `InactiveTextOf`（读子树里**未激活**的 TMP 文字，
       长度 ≤24、过噪声过滤；滑条/下拉框跳过，否则会把「100%」当名字）；
    4) `GameGroupName` 改成**先看组根自己**：魔女手册的 5 个页签各自成组，之前一路往上找到
       `WitchBookUI` 会让 10 个组全念「魔女手册」。
  - 实测（run60/run61 UIPROBE `resolved=` 栏）：`Tab_Clues→线索`、`Tab_Profiles→人物`、
    `Focus(…/Page_Maps/F1_1/Infirmary)→医务室`、`Focus(…/B1_1/Incinerator)→焚烧炉`、
    `ButtonNext→下一页`、`WitchBookButtonUI/Wrapper/Button→魔女手册`、`DebateUI/…/SkipButton→跳过辩论`。
  - 实测（run61 导航播报原文）：`导航模式。第 1 / 10 组：记录页签，1 项。全部 10 组：【记录页签 1 项】；
    规定页签 1 项；地图页签 1 项；人物页签 1 项；魔女手册 14 项；线索页签 1 项。…记录，开关，关。1 / 1`。
- 改：**「有配音时也报说话人」改为默认关闭**（按要求）。现在有配音的行**完全安静**：
  不念正文、也不念名字；玩家要文本时按 `Backspace` 用 TTS 重读（这一条 v0.0.0.3 已实机验证）。
  旧配置文件不会自动迁移，装好后请确认 `BepInEx\config\manosaba.a11y.reader.cfg` 里
  `有配音时也报说话人 = false`。
- 验证：**魔女审判（审判/辩论）实机跑通**（run59，JUMP 到 `Act01_Chapter01/Act01_Chapter01_Trial01`，
  300 秒真实点击推进）：`say=16 voiced=3 debate=34`。
  - 辩论台词（`@printDebate`）逐句朗读，实测原文
    `Reader.say[debate:add] raw=我找到的证据……<br>那就是<br>死亡讯息！ => 我找到的证据……那就是，死亡讯息！`；
    带 `<link>`（异议触发词）的行只读文字、不读 id：`在这些地方都有用血画下的蝴蝶绘画！`。
  - 审判画面的 HUD：跳过按钮 ` DebateUI/Wrapper/SkipButton/Button → 跳过辩论`；
    倒计时与 HP 条**不是可交互控件**（是 Image/文字），导航读不到 —— 见「未验证/未实现」。
- 诊断留档：`MANOSABA_A11Y_PROBE_UI=1` 的 UIPROBE 转储改成「12 秒后开始、最多 12 次、每次 40 秒」，
  这样魔女手册、审判这些要走真实操作才能到达的画面也能被截到（run59 一次转储 1069 行）。
- 未验证 / 未实现（诚实记录）：
  - 「方向键逐项移动」在魔女手册里**没有在自动化下复测成功**：扩展键（方向键/PageDown）由脚本
    `keybd_event` 合成时命中率不稳定（标题菜单那次成功过，书里这次没有），**建议玩家自己按方向键确认**；
    代码路径与标题菜单完全相同（`KeyEdge.Pressed` → 全局 `GetAsyncKeyState`）。
  - 审判倒计时、HP 数值、关键选项提示（`CriticalChoiceHint`）**不会主动播报**：前者是 Image+文字、
    没有可交互控件可挂；后两者需要额外的主动播报机制，目前没做。
  - 证据出示（`ChoiceEvidence`）只加了剧透闸门约束、**未实机走到该分支**。

### v0.0.0.3（退格重读 + 配音闸门 + 隐藏控制台）

**已实机验证（2026-10-29，Unity 6000.0.48f1 / IL2CPP / BepInEx 6.0.0-be.788）**

- 新增：**退格重读上一句**（配置「朗读 / 重读按键」，默认 `Backspace`）。
  - 语义：只重读**剧情文字与选项播报**，不重读界面导航的「系统设置，按钮。2 / 5」
    ——所以逐作层自己维护了一条「剧情专用」最后一句（`Reader.Remember/LastLine`），
    没有直接用平台层的 `Repeat.Again()`（后者会把导航播报一起退回来）。
  - 有配音的行**也会**记进这条缓冲：语音错过了，退格把文本念一遍正是读屏用户要的。
  - 实测（run57/run58）：`重读: 唯有这句话不管怎样都说不出口`、
    `重读: 樱羽艾玛：牢、牢房……！？为什么！？`（后者是有配音的行，证明可被 TTS 重读）。
  - 首版失效原因（记录，避免重犯）：`Hotkey.Down` 对「认不出来的键名」静默返回 false，
    日志里什么都没有 → 现在启动时把三个功能键解析结果各写一行日志。
- 新增：**有配音的行不自动朗读**（配置「朗读 / 朗读无配音剧情」，默认开；
  「有配音时也报说话人」默认开）。判定依据是**行 id 的静态配音表**。
  - 行 id 来源：`PrintedMessage.Text.parts[i].id`。为此新增
    `Naninovel.UITextPrinter.AddMessage(PrintedMessage)` 与 `SetMessages(IReadOnlyList<PrintedMessage>)`
    两条补丁 —— 本作 ADV 路径**从不调用面板级** `UITextPrinterPanel.AddMessage`
    （之前挂的补丁一条日志都没有），拿不到 `PrintedMessage` 就没有行 id，
    配音闸门只能全放行（run56：`voiced=0`）。
  - 为什么这两条可以挂、而 `TextPrinterManager.Print` 不行：它们的返回类型是 `void`
    （ilspycmd 实查），Harmony 原生 detour 不需要搬非 blittable 返回值，
    不会重演「async 状态机 `MethodAccessException`、剧情永久卡死」的事故。
  - 配音表：`tools\gen_voicelist.py` 从 `textassets\voice-index.tsv`（26,083 条 clip）
    生成 `VoiceLineIds.cs`（gzip + base64 内嵌），启动解压成 `HashSet<string>`；
    解压失败退化为「全部朗读」并写诊断日志。
  - 实测（run58）：`Reader.voiced[reveal] id=0101Adv02_Ema001 => 有配音，跳过正文（只报名字）`
    共 22 条，同时 `[朗读] 樱羽艾玛` 只报名字；同一句按退格仍能念出文本。
- 新增：**隐藏 BepInEx 控制台窗口**（配置「其它 / 隐藏控制台窗口」，默认开）。
  - 只隐藏窗口，**不改 `BepInEx.cfg`**（不动别人的配置、玩家可能已装 BepInEx）。
  - **事故与修复**：第一版直接 `ShowWindow(GetConsoleWindow(), SW_HIDE)`，
    结果实测日志里「控制台 hwnd」与脚本抓到的**游戏主窗口 hwnd 相同**（16717180）
    —— 等于把游戏窗口隐藏了，10 次点击全部点空、`say=0`。
    现在先校验 `GetClassName == "ConsoleWindowClass"` + `GetWindowText` + 进程 id，
    非控制台类就跳过并记日志；run56/run57/run58 均为
    `控制台候选 … class=[ConsoleWindowClass] title=[BepInEx 6.0.0-be.788… - manosaba]` → `隐藏控制台窗口 … ok=True`。
- 新增：**沉默键**（配置「朗读 / 沉默按键」，默认 `0`）接线到 `Speech.Stop()`
  （之前只 Bind、没人读，等于摆设）。
- 补丁数从 10 条变 12 条（新增 printer 级 `AddMessage` / `SetMessages`）。

### v0.0.0.2（导航键改为组合键 + 语音后端切换热键）

**已实机验证（2026-10-29，Unity 6000.0.48f1 / IL2CPP / BepInEx 6.0.0-be.788）**

- 修：**标题画面出现后 Tab 失效**（用户实机反馈：「主界面还没加载出来时按 Tab 有反应，
  主界面加载后按 Tab 就没反应了」）。原因是游戏自己的标题菜单把 Tab 当菜单键吃掉了
  （Boot 阶段没人抢，所以表现为「有时能用」）。
  - 改法：导航开关键改成**组合键**（配置「界面导航 / 导航开关键」，默认 `Alt+Shift+F1`），
    Tab 保留为备用键（配置「同时允许 Tab」默认开）。实现走逐作层自己的钩子
    `A11yHost.NavTogglePressed`，**平台层一行没改**（平台层是不可改的复用层）。
  - 实测（run48，v0.0.0.2）：`导航开关键按下: Alt+Shift+F1` → `[朗读] 导航模式，标题画面，共 5 项。
    退出游戏，按钮。1 / 5` → 再按一次 → `[朗读] 已退出导航模式。`
  - 方向键逐项移动另测（run50）：`下拉 1.2s` → `[朗读] 系统设置，按钮。2 / 5`、
    `[朗读] 鉴赏模式，按钮。3 / 5`，`Home` → 回到 `[朗读] 退出游戏，按钮。1 / 5`。
- 新增：**运行中切换语音后端（默认 F7）**。动机是用户实机「听不到声音」：机器上同时装了
  NVDA 与争渡，`语音后端 = 自动` 按平台顺序挑中了 NVDA，而玩家平时用争渡 → 一句都听不到。
  - 行为：按一下循环 `自动 → Tolk → NVDA → 争渡 → SAPI`，并念出「语音后端：X」。
  - 实测（run48）：`语音后端: 争渡读屏（ZDSR）…状态=空闲（可用）`，
    按 F7 → `[朗读] 语音后端：SAPI` + `[a11y] 语音后端切换 -> SAPI`。
  - 启动播报同时改成带后端名：`魔法少女ノ魔女裁判 无障碍补丁已加载。语音后端 争渡读屏`
    —— 「没声音」时第一句日志/播报就能定位是不是后端挑错了。
- 新增：`MANOSABA_A11Y_KEYDIAG=1` 诊断开关（每 0.5 秒打印平台层键盘读取状态）。
  起因：自动化发方向键时导航没反应，需要区分「游戏没收到」还是「平台层读不到」。
  实测该开关直接指出 `reading=True available=True` 但 `down=False` —— 问题在测试脚本
  （Win32 `keybd_event` 对方向键这类扩展键必须带 `KEYEVENTF_EXTENDEDKEY`），不在补丁。
- 文档：`安装说明.md` 快捷键表更新（主键 `Alt`+`Shift`+`F1`、`F7` 换后端），
  并新增「为什么导航不是 Tab 了」「听不到声音？先按 F7」两节。

### v0.0.0.1（首个可安装版本；版本号按项目要求从 0.0.0.1 起算）

**已实机验证（2026-10-29，Unity 6000.0.48f1 / IL2CPP / BepInEx 6.0.0-be.788 / NVDA）**

- 新增：BepInEx 6 插件骨架，`BasePlugin` + `PluginBehaviour`（BepInEx 6 的插件基类
  不是 MonoBehaviour，没有 `Update`，每帧逻辑必须挂在自建 MonoBehaviour 上）。
- 新增：**对话朗读**。挂点 `Naninovel.UI.RevealableText.set_Text`（Postfix）。
  实测日志：`Reader.say[reveal] raw=——这里是囚牢。 => ——这里是囚牢`，
  单轮连续 82 句文本链稳定、无 `MethodAccessException`。
- 新增：**说话人朗读**。`WitchTrialsTextPrinterPanel.SetMessageAuthor(MessageAuthor)`
  与 `RevealableTextPrinterPanel.SetAuthorNameText(string)` 两个 Postfix 互补：
  前者实测 `id/label` 恒为空（本作不走 Naninovel 的 actor 元数据），
  后者给出的名字框显示串才是有效值。实测输出 `樱羽艾玛：——不对！`；旁白不带说话人。
- 新增：文本清洗 `TextProc`。基于 440 个 zh-Hans 剧本文件的实际标签统计：
  `<br>` 25693 次、`<link>` 1192 次、`<color>` 130 次、`<b>` 72 次、`<ruby>` 50 次。
  规则：剥 `|#行号|` → 剥 `作者:` 前缀 → `<br>` 转停顿 → ruby「正文（旁注）」→
  link 只留文字 → 其余标签删除 → 方块字符读「方块」→ 空白/标点归一。
- 新增：**选项朗读 + 数字键选择**（实机跑到第 1 章第 5 幕的选项）。
  实测日志：`选项容器 Content childCount=2` → `CHOICE 播报 2 项: 挡在蕾雅的身前|选择了旁观`
  → `CHOICE 数字键 1 -> 挡在蕾雅的身前` → 脚本按所选分支继续。
  整组读成「共 2 个选项。选项 1：……。选项 2：……。按数字键选择。」
- 新增：**审判辩论朗读**（实机 JUMP 到 `Act01_Chapter01/Act01_Chapter01_Trial01` 验证）。
  辩论走 `DebateTextPrinterPanel.AddText(string)`（`debate:add` 来源），实测 8 句连续、
  `<link>` 只读文字、`<br>` 转停顿：`看尸体的下面，还有旁边……在这些地方都有用血画下的蝴蝶绘画！`
  辩论**没有**逐字回调，所以整句到达即朗读；也**没有**可用的说话人（为防张冠李戴，辩论不报名字）。
- 新增：**加载播报**（照《不存在》的 `LoadingWatch` 做法）。本作点「新游戏」后有
  黑屏 + 右下角进度条的一段，读屏玩家此时完全没有线索。挂
  `GigaCreation.NaninovelExtender.Ui.LoadingUiExtended.HandleVisibilityChanged(bool)`
  的 Postfix（事件驱动；轮询查 `Naninovel.UI.LoadingPanel` 与按对象名找 `LoadingUI`
  都不可靠），可见时念「正在加载。」并**打断**当前朗读（时效性就是它的全部价值）。
  实测日志：`patched LoadingUiExtended.HandleVisibilityChanged` → `加载播报（LoadingUiExtended）`。
- 新增：**菜单/设置界面的中文名与当前值**。用一次性取证探针
  （`MANOSABA_A11Y_PROBE_UI=1`，实机转储 79 个 `Selectable` 的对象名与路径）建立
  `NameAlias`（`Button_Save` 保存 / `Button_Load` 读取存档 / `Button_Log` 对话记录 /
  `Button_Options` 系统设置 / `Button_Title` 返回标题 / `CloseButton` 关闭 /
  `OpenButton` 打开菜单 / `AutoToggle` 自动播放 / `PlayVoiceButton` 重播语音 / 页签 …）
  与 `PathAlias`（`MasterVolume` 主音量、`BgmVolume` 音乐音量、`MessageSpeed` 文字显示速度、
  `Language` 语言、`ResolutionDropDown` 分辨率 …）；滑块读百分比、下拉框读当前选项文字。
- 修：**旧输入 API 在本作整体不可用**。实机探针抓到原文异常：
  `You are trying to read Input using the UnityEngine.Input class, but you have switched
  active Input handling to Input System package in Player Settings.`
  → 平台层热键/导航若走裸 `Input` 会全部静默失效。改开 `A11yHost.UseGlobalKeys = true`
  （窗口无焦点时用 Win32 `GetAsyncKeyState` 兜底），选项数字键改走平台层 `KeyEdge`。
- 修：**标题菜单整排按钮念「Ver. 1.1.2」**。`TitleUI/Wrapper/Buttons/*` 这 5 个按钮
  子树里没有标签文字，平台层的「同行文字」退路取到了旁边的版本号
  （`TitleUI/Wrapper/VersionNumberLabel` = `Ver. 1.1.2`），于是整排都念版本号。
  修法用逐作钩子：`GameTextIsNoise` 把 `Ver.` 开头的文本判成噪声，
  `NameAlias` 补 `Button_NewGame` 新游戏 / `Button_LoadGame` 读取存档 /
  `Button_Gallery` 鉴赏模式 / `Button_Exit` 退出游戏，`GameGroupName` 把组名
  从兜底的「面板」改成「标题画面」。实测读出
  `导航模式，标题画面，共 5 项。退出游戏，按钮。1 / 5`。

- 新增：**文本语言（简体中文 / 日文）切换**。本作默认日文
  （`StreamingAssets\config.json` 的 `available_text_lang` = `ja` / `zh-Hans`），
  补丁用 `ILocalizationManager.SelectLocale(locale).Forget()` 切换，**已实机双向验证**：
  默认 `zh-Hans` 读中文（`——这里是囚牢。`），改成 `ja` 后读到日文
  （`Reader.say[reveal] raw=――ここは獄だ。`），证明真的换了 locale 而不是缓存。
- 修：**选项重复播报**。面板淡入淡出时 `UiVis.Visible` 会抖一帧 false，旧代码在
  `!live` 分支把去重键清零 → 同一组选项要念两遍（run32）。改法：`!live` 只清按钮列表、
  不清 `_announcedKey`，并加 1.5 秒宽限；`Reset()` 才彻底清空。
  实测 run34 起「一次选项只播报一次」。

**修掉的两个事故（都是实机打出来的，不是编译期能发现的）**

1. **`TextPrinterManager.Print` 补丁杀死 Naninovel 异步协程**。
   - 现象：装插件后剧情停在第一句，`playing=True / waiting=False`，任何输入都推不动。
   - 根因：`Naninovel.TextPrinterManager.Print(...)` 的返回类型是 `UniTask`（非 blittable
     结构体）。Harmony 的原生 detour 搬不动它的返回值，调用方的 async 状态机在
     `await` 处抛 `System.MethodAccessException: Attempt to access method
     'Naninovel.Async.IAwaiter.get_IsCompleted' on type 'Naninovel.UniTask' failed.`
     —— 命令永不结束，脚本就永远卡在那一行。
   - 怎么修：**删掉这个补丁**，文本改由 `RevealableText.set_Text`（返回 void）取。
   - 铁律：**不要 patch 返回 UniTask / Task / 其它非 blittable 结构体的 Naninovel 方法**。
     二分方法：`MANOSABA_A11Y_NOPATCH=print` 只关这一组补丁即可复现/排除。
2. **`<br>` 无条件换成逗号**（第二轮又补了一条：右侧是「的/了/着/过」等粘着语素时也不补逗号，
   否则辩论里会念出「用血画下的，蝴蝶绘画」）。
   - 现象：`原来是做梦。她才刚安下心来——<br>眼前的光景就逐渐清晰了起来。`
     被念成「……安下心来——，眼前……」。
   - 怎么修：换成命名方法 `BrEvaluator`，前一字符是句读/破折号/引号收尾时换行直接省略，
     否则补「，」。命名方法而非 lambda：net6.0 + Il2Cppmscorlib 下 lambda 会触发
     `CS0656 缺少 System.Runtime.CompilerServices.NullableAttribute..ctor`。

**未验证 / 已知缺口（想帮忙的话优先测这些）**

- 审判辩论的**说话人**：辩论界面没有名字框（`SetAuthorNameText` 不走辩论链），
  所以辩论句只念文本、不报名字 —— 这是有意的保守选择，避免把 A 的话安到 B 头上。
  另外 `DebateTextPrinterPanel.SetText(string)` **挂不上**（Harmony `IL Compile Error`），
  实机主路是 `AddText(string)`。
- 魔女手册（WitchBook）：页面用 `Present/Dismiss` 而非 `SetActive`，页签是
  `WitchTrialsTabToggle : SlideToggle`；朗读与导航**尚未实机复测**。
- 有配音时是否跳过朗读：本作语音 26083 条、对白覆盖率 98.2%，但
  **暂未做「有配音就只放语音」**（读屏玩家需要中文文本，日配中文不同步；
  且 `Naninovel.AudioManager` 没有「当前配音 clip」的公开入口，拿不到「这句有没有配音」）。
  配置项保留但行为是全部朗读。
- 焦点/全屏下的自动测试路径不可靠：本作只有约 6 FPS，Win32 点击常被吞，
  自动化只能当辅助；最终验收一律以「真人点击 + 日志」为准（见 `docs\framework-notes.md` §9）。
