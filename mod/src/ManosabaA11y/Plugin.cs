using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;

namespace ManosabaA11y
{
    /// <summary>
    /// 插件入口（IL2CPP 路线）。
    ///
    /// ★ IL2CPP 与 Mono 的入口基类不一样，别照抄 Mono 模板：
    ///   Mono  ：<c>BaseUnityPlugin</c>（本身就是 MonoBehaviour，有 Awake/Update）
    ///   IL2CPP：<c>BepInEx.Unity.IL2CPP.BasePlugin</c>（**普通类**，没有 Awake/Update；
    ///           只有 <c>Log</c>/<c>Config</c>/<c>Load()</c>/<c>Unload()</c>/<c>AddComponent&lt;T&gt;()</c>）
    /// 所以每帧逻辑必须放进一个 MonoBehaviour（见文件末尾的 PluginBehaviour），
    /// 在 Load() 里 AddComponent 挂上去。
    /// </summary>
    [BepInPlugin(Guid, DisplayName, Version)]
    public class Plugin : BasePlugin
    {
        /// <summary>与 mod\package\BepInEx\config 下生成的配置文件名绑定，发布后不可改。</summary>
        public const string Guid = "manosaba.a11y.reader";

        /// <summary>
        /// 纯数字，四段。**不要在版本号里加字母** —— BepInPlugin 的版本参数是
        /// System.Version，`0.1.0a` 这种会直接抛异常导致插件加载失败。
        /// 必须与 csproj 的 &lt;Version&gt; 一致（build.ps1 第三道守卫会查）。
        ///
        /// 版本策略（0.0.0.1 起）：**克制**。只有「玩家能感知到的功能」或
        /// 「实机事故修复」才 +1 最后一段；文档、打包、内部重构不动版本号。
        /// </summary>
        public const string Version = "0.1.1.0";

        public const string DisplayName = "魔法少女ノ魔女裁判 A11y Reader";

        internal static ManualLogSource L;

        // ==================== 朗读 ====================
        internal static ConfigEntry<bool> CfgReadUnvoiced;
        /// <summary>有配音的行是否还报一次说话人名（文本交给游戏语音念）。</summary>
        internal static ConfigEntry<bool> CfgAnnounceOnVoiced;
        internal static ConfigEntry<bool> CfgSpeakWhenUnknown;
        /// <summary>内部迁移标记：0 = 旧版“拿不到配音判定就念”的行为，2 = 新行为（默认不念）。</summary>
        internal static ConfigEntry<int> CfgVoiceGateVersion;
        internal static ConfigEntry<bool> CfgSpeakName;
        internal static ConfigEntry<bool> CfgReadChoices;
        internal static ConfigEntry<bool> CfgChoiceHotkeys;
        internal static ConfigEntry<string> CfgSilenceKey;
        internal static ConfigEntry<string> CfgRepeatKey;
        internal static ConfigEntry<bool> CfgReadDebate;
        internal static ConfigEntry<string> CfgSpeechBackend;
        internal static ConfigEntry<string> CfgTextLocale;
        internal static ConfigEntry<bool> CfgAnnounceLoading;

        // ==================== 界面导航 ====================
        internal static ConfigEntry<bool> CfgMenuNav;
        /// <summary>导航开关键（组合键写法）。默认 Alt+Shift+F1 —— 因为本作标题画面会吃掉 Tab。</summary>
        internal static ConfigEntry<string> CfgNavKey;
        /// <summary>除组合键外是否再接受 Tab 当导航开关（Boot/加载阶段有效，标题画面可能被吃掉）。</summary>
        internal static ConfigEntry<bool> CfgNavKeyAllowTab;
        /// <summary>运行中切换语音后端的按键（默认 F7）。</summary>
        internal static ConfigEntry<string> CfgCycleBackendKey;
        internal static ConfigEntry<bool> CfgSortByPosition;
        internal static ConfigEntry<bool> CfgVisibleOnly;
        internal static ConfigEntry<bool> CfgQuitConfirm;
        internal static ConfigEntry<string> CfgQuitNames;
        internal static ConfigEntry<string> CfgExcludeNames;

        // ==================== 其它 ====================
        internal static ConfigEntry<bool> CfgStartupHint;
        internal static ConfigEntry<bool> CfgDiagLog;
        /// <summary>隐藏 BepInEx 的控制台窗口（默认开）。</summary>
        internal static ConfigEntry<bool> CfgHideConsole;
        /// <summary>
        /// 允许激活游戏内置开发者面板（Ctrl+Alt+Shift+F3）。
        /// ★ 调试功能，会扩大可达范围：正式发布默认关闭，只有玩家自己打开才响应组合键。
        /// </summary>
        internal static ConfigEntry<bool> CfgAllowScriptJump;

        internal static bool TestLowPerf;
        internal static int _testLowPerfStage;
        internal static bool TestExtreme;         // MANOSABA_A11Y_TEST_EXTREME=1：极限档黑屏下的交互安全取证
        internal static int _testExtremeStage;   // 极限档取证进度（MANOSABA_A11Y_TEST_EXTREME=1）
        // 低性能模式（0.0.0.13）：默认关闭；开关组合键运行中可切；四档各自可以单独关。
        internal static ConfigEntry<string> CfgLowPerfMode;
        internal static ConfigEntry<string> CfgLowPerfToggleKey;
        internal static ConfigEntry<bool> CfgLowPerfQuality;
        internal static ConfigEntry<bool> CfgLowPerfAggressive;
        internal static ConfigEntry<bool> CfgLowPerfExtreme;
        internal static ConfigEntry<bool> CfgLowPerfStopAnim;
        internal static ConfigEntry<bool> CfgLowPerfDegradeUrp;
        internal static ConfigEntry<bool> CfgLowPerfNoShadow;
        internal static ConfigEntry<bool> CfgLowPerfLowerResolution;
        internal static ConfigEntry<bool> CfgLowPerfHint;

        /// <summary>性能取证日志（仅 MANOSABA_A11Y_PERFDIAG=1 或配置打开）：不做任何优化，只测量。</summary>
        internal static bool CfgPerfDiag;

        /// <summary>性能实验（仅 MANOSABA_A11Y_PERFTEST=1）：依次施加候选优化并看帧率变化。只用于取证。</summary>
        internal static bool CfgPerfTest;

        private Harmony _harmony;

        /// <summary>
        /// 实机测试模式：只有环境变量 MANOSABA_A11Y_TEST=1 时打开。
        /// 打开后强制诊断日志 + 启用 TestDriver（用引擎内部入口点开始游戏、开自动播放，
        /// 绕开鼠标/窗口焦点问题）。生产用户不会设置该变量，发布版行为不变。
        /// </summary>
        internal static bool TestMode;
        /// <summary>
        /// 导航验收模式：只有环境变量 MANOSABA_A11Y_TEST_NAV=1 时打开。
        /// 由插件自己合成「按了一次 Tab」，用来验证导航朗读链路 ——
        /// 自动化点击/按键在本作 6 FPS + 全屏下会被吞（见 docs\framework-notes.md §9），
        /// 但 Tab 这条钩子是逐作层自己的（A11yHost.NavTogglePressed），
        /// 合成它不会碰游戏逻辑，只影响本进程的测试。
        /// </summary>
        internal static bool TestNavMode;
        /// <summary>
        /// 选项验收模式：只有环境变量 MANOSABA_A11Y_TEST_CHOICE=1 时打开。
        /// 本机键盘注入被系统挡掉（SendInput 返回 0，见 docs\framework-notes.md §17），
        /// 所以改由插件在选项播报后自己走一次「选中第 1 项」的代码路径，
        /// 验证「编号 → 按钮 → onClick」这段。生产用户不会设置该变量。
        /// </summary>
        internal static bool TestChoiceOnce;
        /// <summary>
        /// 地图地点选择验收：只有 MANOSABA_A11Y_TEST_MAPCHOICE=1 时打开。
        /// 由 MapChoice 在地图页可见时把前 5 个地点「置为可点」（游戏自己的
        /// ChangeFocusButtonActivity），复现剧情要求选地点的状态，再自动选第 1 个。
        /// </summary>
        internal static bool TestMapChoiceOnce;
        /// <summary>取证转储（仅 MANOSABA_A11Y_EVDIAG=1）："出示证据/选证物"这一步的界面状态。</summary>
        internal static bool CfgEvDiag;
        /// <summary>取证用（仅 MANOSABA_A11Y_TEST_EVMODE=1）：对当前手册页调用游戏自己的
        /// <c>WitchBookPageBase.Show(asPresentEvidenceMode: true)</c>，把「出示证据」按钮点亮，
        /// 好让我们看清它在界面上叫什么、能不能点。**只在自动化取证里用**，正式游玩不开。</summary>
        internal static bool TestEvModeOnce;
        /// <summary>取证用（仅 MANOSABA_A11Y_TEST_EVCMD=1）：调游戏自己的
        /// <c>WitchBookUi.ChoiceEvidenceAsync(Clue)</c> 进入「选证物 / 出示证据」模式。</summary>
        internal static bool TestEvCmdOnce;
        /// <summary>取证用（MANOSABA_A11Y_TEST_EVFORCE=1）：手册打开时就当作「要出示证据」，
        /// 用来在没有真实剧情状态时验收交互层（念列表 / 数字键 / 点出示 / 对话框）。</summary>
        internal static bool TestEvForce;
    // 只在自动化验收里用：确认对话框自动按「是」。正式游玩绝不能打开。
    internal static bool TestEvYes;
        /// <summary>取证用（MANOSABA_A11Y_TEST_EVPICK=1）：播报后自动选第 1 件。</summary>
        internal static bool TestEvPick;
        /// <summary>MANOSABA_A11Y_TEST_EVCMD 的值：1=直接调 UI 的 ChoiceEvidenceAsync，2=执行 ChoiceEvidence 命令。</summary>
        internal static string TestEvCmdMode;

        /// <summary>自动化用（仅 MANOSABA_A11Y_TEST_SCRIPTJUMP=1）：从插件内部驱动剧情跳转菜单。</summary>
        internal static bool TestScriptJump;
        /// <summary>MANOSABA_A11Y_TEST_MAPFLOOR=1：播报后自动切一次楼层，验证切换后判据变准。</summary>
        internal static int TestMapFloorCount;
        /// <summary>MANOSABA_A11Y_TEST_MAPPICK_KIND：按 AreaKind 直接点某个地点（不受楼层过滤）。</summary>
        internal static string TestMapPickKind;
        /// <summary>TEST_MAPCHOICE 用：自动选第几个地点（1 起）。</summary>
        internal static int TestMapChoicePick = 1;
        /// <summary>地图页扫描诊断（MANOSABA_A11Y_MAPDIAG=1）：打印每个 MapArea 的可点状态。</summary>
        internal static bool CfgMapDiag;
        private static float _nextSyntheticNavAt;
        private static int _syntheticNavCount;

        /// <summary>TestNavMode 下的「Tab 是否按下」：每 25 秒合成一次。</summary>
        private static bool SyntheticNavPressed()
        {
            float now = Time.realtimeSinceStartup;
            if (now < _nextSyntheticNavAt) return false;
            _nextSyntheticNavAt = now + 25f;
            _syntheticNavCount++;
            A11yHost.Diag("TEST NAV: 合成 Tab 第 " + _syntheticNavCount + " 次 t=" + now.ToString("F1"));
            return true;
        }

        /// <summary>
        /// 「这一帧要不要切换导航模式」（平台层唯一的开关键入口）。
        ///
        /// 为什么默认不再只有 Tab（2026-10-29 用户实机反馈）：
        ///   「主界面还没加载出来时按 Tab 有反应，主界面加载后按 Tab 就没反应了。」
        /// 也就是标题画面出来后，游戏自己把 Tab 当成菜单键吃掉了。
        ///
        /// 处理：主键改成游戏不会用的组合键（默认 Alt+Shift+F1），
        /// Tab 保留为备用键（可由「同时允许 Tab」关掉）。
        /// 组合键解析走平台层 Hotkey（自带边沿闩锁与 try/catch）。
        /// </summary>
        private static bool NavKeyPressed()
        {
            string spec = CfgNavKey == null ? "" : (CfgNavKey.Value ?? "");
            bool chord = false;
            try { chord = Hotkey.Down(spec); } catch { chord = false; }
            if (!chord) chord = SpecDown(spec);
            if (chord)
            {
                A11yHost.Diag("导航开关键按下: " + spec);
                return true;
            }

            if (CfgNavKeyAllowTab != null && CfgNavKeyAllowTab.Value)
            {
                if (KeyEdge.Pressed(KeyCode.Tab) || InputSysKeys.Pressed(KeyCode.Tab))
                {
                    A11yHost.Diag("导航开关键按下: Tab");
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 配置里的按键是否在这一帧刚被按下：平台层 <see cref="Hotkey"/>（旧 Input + Win32 兜底）
        /// 或新 Input System（<see cref="InputSysKeys"/>）任一路命中即可。
        ///
        /// 0.0.0.5 实测：自动化用 keybd_event 注入的键**进不了** GetAsyncKeyState
        /// （同进程自测 sawKey=False），而真实玩家在新 Input System 里的按键一定能读到。
        /// 两路并集既不影响真实玩家，也让「退格重读」这类功能键在两种环境都能验证。
        /// </summary>
        internal static bool SpecDown(string spec)
        {
            // 配置里允许写玩家看得懂的「0」；平台层键名是 Alpha0。
            if (string.Equals(spec, "0", StringComparison.Ordinal)) spec = "Alpha0";
            if (Hotkey.Down(spec)) return true;

            try
            {
                Hotkey.Spec s;
                string why;
                if (!Hotkey.Parse(spec, out s, out why)) return false;
                return InputSysKeys.Down(s.Key, s.Alt, s.Ctrl, s.Shift);
            }
            catch
            {
                return false;
            }
        }

        public override void Load()
        {
            L = Log;
            A11yHost.Log = Log;

            BindConfig();
            HideConsoleWindow();

            // ---------- 填契约 ----------
            A11yHost.CfgSpeechBackend = CfgSpeechBackend;
            A11yHost.CfgDiagLog = CfgDiagLog;
            A11yHost.CfgVisibleOnly = CfgVisibleOnly;
            A11yHost.CfgSortByPosition = CfgSortByPosition;
            A11yHost.CfgExcludeNames = CfgExcludeNames;
            A11yHost.CfgQuitConfirm = CfgQuitConfirm;
            A11yHost.CfgQuitNames = CfgQuitNames;

            A11yHost.BlockGameAdvance = () => UiNav.BlockGameAdvance;
            A11yHost.ShouldMuteUnitySubmit = () => UiNav.ShouldMuteUnitySubmit;

            // 逐作标签钩子：本作大量控件子树里一个字都没有（run31 转储 label=''），
            // 靠对象名/路径名补中文（依据见 UiNav.Game.cs 顶部注释）。
            A11yHost.GameLabelOf = UiNav.GameLabelOf;
            A11yHost.GameGroupName = UiNav.GameGroupName;
            A11yHost.GameGroupPriority = UiNav.GameGroupPriority;
            A11yHost.GameTextIsNoise = UiNav.GameTextIsNoise;

            // 每帧一次：选项面板 + 游戏自己的焦点层。
            // 逐作逻辑一律 try/catch 隔离，一个子系统的异常不能让整帧瘫痪。
            // 旧 UiNav 模式已停用（Framework 第 0 条纪律：不新增模式/热键/并行焦点）；
            // CfgMenuNav 仅为旧配置兼容保留，不再驱动任何逻辑。
            A11yHost.TickUiNav = () =>
            {
                try { Choices.Update(); } catch (Exception e) { A11yHost.Diag("Choices: " + e.Message); }
                // 地图/证物不是“模式”，是游戏自己的界面事件；停用 UiNav 时不能把它们的 Tick 一起删掉。
                try { MapChoice.Tick(); } catch (Exception e) { A11yHost.Diag("MapChoice: " + e.Message); }
                try { Evidence.Tick(); } catch (Exception e) { A11yHost.Diag("Evidence: " + e.Message); }
                // 游戏自己的焦点层补线：无模式、无热键，只给当前可见 UI 补 Navigation/初始选中。
                try { A11yFocus.Tick(); } catch (Exception e) { A11yHost.Diag("A11yFocus: " + e.Message); }
            };

            // 键盘读取兜底 —— 本作**必须开**，理由（实机取证 probe\logs\run31-ui-probe.txt）：
            //   UIPROBE legacyInput=FAIL
            //   System.InvalidOperationException: You are trying to read Input using the
            //   UnityEngine.Input class, but you have switched active Input handling to
            //   Input System package in Player Settings.
            // Player Settings 只启用了新 Input System，旧 UnityEngine.Input 整体不可用；
            // 平台层的 Tab 导航 / 方向键 / 回车 / 数字键都经 KeyEdge，KeyEdge 在旧 API
            // 抛异常时退回 GlobalKeys（Win32 GetAsyncKeyState）—— 前提是这里打开开关。
            // 不开的表现：所有键盘热键静默失效（每次读取都被当作「没按」）。
            A11yHost.UseGlobalKeys = true;

            // 强制触发平台层的懒同步（GlobalKeys.SyncWithHostSwitch），否则
            // Hotkey.GlobalHeld 为 null → Hotkey.Down 的「全局读取」整段被跳过，
            // 功能键（Backspace / 0 / Alt+Shift+F1）在旧 Input API 不可用的本作里
            // 会静默失效。0.0.0.5 实测：不预热时 run64 全程 `重读=0`。
            try
            {
                bool globalReading = GlobalKeys.Reading;
                L.LogInfo("[a11y] 全局键: reading=" + globalReading
                          + " available=" + GlobalKeys.Available
                          + " backspaceHeld=" + GlobalKeys.Held(KeyCode.Backspace));
            }
            catch (Exception e)
            {
                L.LogWarning("[a11y] 全局键预热失败: " + e.Message);
            }
            // ★ 测试钩子总闸：没有 TEST/DIAG 环境变量时一律不生效。
            //   为什么：这些钩子会“替玩家点选项 / 走地点 / 按对话框按钮”，
            //   一旦玩家 shell 里残留了某个 TEST_* 变量，正常游戏就会被插手。
            bool hooksAllowed = TestMode || A11yHost.DiagOn;
            if (!hooksAllowed)
            {
                TestNavMode = false; TestChoiceOnce = false; TestMapChoicePick = 0;
                TestMapPickKind = null; TestMapFloorCount = 0; TestEvModeOnce = false;
                TestEvForce = false; TestEvYes = false; TestEvPick = false; TestEvCmdMode = "";
            TestScriptJump = false;
                // TEST_REPEAT / TEST_ESC 的开关在 PluginBehaviour 里（同一帧驱动），
                // 这里够不到；它们的触发还依赖 UI 场景，且只重复「重读/关闭」这类只读动作，风险可接受。
            }
            // 选项验收：播报后由插件自己选一次第 1 项（仅 MANOSABA_A11Y_TEST_CHOICE=1）
            if (Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_CHOICE") == "1")
            {
                TestChoiceOnce = true;
                L.LogInfo("[a11y] TEST CHOICE MODE: 选项播报后自动选择第 1 项");
            }
            // 地图地点选择验收（仅 MANOSABA_A11Y_TEST_MAPCHOICE=N，N=要选第几个地点）。
            // 本机键盘注入被系统挡掉（见 framework-notes 键盘一节），所以用代码路径验收
            // 「编号 → 按钮 → onClick → 游戏分支」整段；正式版没有这个环境变量。
            int mapPick;
            if (int.TryParse(Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_MAPCHOICE"), out mapPick) && mapPick > 0)
            {
                TestMapChoiceOnce = true;
                TestMapChoicePick = mapPick;
                L.LogInfo("[a11y] TEST MAPCHOICE MODE: 播报后自动选择第 " + mapPick + " 个地点");
            }
            TestMapPickKind = Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_MAPPICK_KIND");
            // 地图扫描诊断（仅 MANOSABA_A11Y_MAPDIAG=1）
            CfgMapDiag = Environment.GetEnvironmentVariable("MANOSABA_A11Y_MAPDIAG") == "1";
            // 楼层切换验收：播报后自动切一次楼层（仅 MANOSABA_A11Y_TEST_MAPFLOOR=1）
            int mapFloor;
            if (int.TryParse(Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_MAPFLOOR"), out mapFloor) && mapFloor > 0)
            {
                TestMapFloorCount = mapFloor;
                L.LogInfo("[a11y] TEST MAPFLOOR MODE: 播报后自动切换 " + mapFloor + " 次楼层");
            }

            // 「出示证据 / 选证物」取证（仅 MANOSABA_A11Y_EVDIAG=1）：转储这一步的界面状态
            if (Environment.GetEnvironmentVariable("MANOSABA_A11Y_EVDIAG") == "1")
            {
                CfgEvDiag = true;
                L.LogInfo("[a11y] EVDIAG=1（取证：出示证据这一步的界面状态）");
            }
            // 取证：对当前手册页调 Show(asPresentEvidenceMode: true)（仅 MANOSABA_A11Y_TEST_EVMODE=1）
            if (Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_EVMODE") == "1")
            {
                TestEvModeOnce = true;
                CfgEvDiag = true;
                L.LogInfo("[a11y] TEST EVMODE: 手册页出现后点亮「出示证据」按钮（取证用）");
            }
            // 取证：直接发起游戏自己的 ChoiceEvidenceAsync(Clue)（仅 MANOSABA_A11Y_TEST_EVCMD=1）
            TestEvForce = Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_EVFORCE") == "1";
        TestEvYes = Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_EVYES") == "1";
            TestEvPick = Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_EVPICK") == "1";
            if (TestEvForce || TestEvPick) { CfgEvDiag = true; L.LogInfo("[a11y] TEST EVFORCE=" + TestEvForce + " EVPICK=" + TestEvPick); }

            // 性能取证（仅 MANOSABA_A11Y_PERFDIAG=1）：量帧率、渲染设置、场景昂贵对象与自己的开销。
            // 只测量、不改任何设置 —— 「低性能模式」要不要做、做什么，先看这份数据。
            if (Environment.GetEnvironmentVariable("MANOSABA_A11Y_PERFDIAG") == "1")
            {
                CfgPerfDiag = true;
                A11yHost.Diag("PERFDIAG=1（只测量，不改任何设置）");
                if (Environment.GetEnvironmentVariable("MANOSABA_A11Y_PERFTEST") == "1")
                {
                    CfgPerfTest = true;
                    A11yHost.Diag("PERFTEST=1（会改动画面设置做对照实验，仅取证用）");
                }
            }

            // 自动化：从插件内部驱动「剧情跳转」菜单（仅 MANOSABA_A11Y_TEST_SCRIPTJUMP=1）
            if (Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_SCRIPTJUMP") == "1")
            {
                TestScriptJump = true;
                L.LogInfo("[a11y] TEST SCRIPTJUMP: 45s 后自动打开跳转菜单并跳转（自动化用）");
            }
            // 低性能模式取证（仅 MANOSABA_A11Y_TEST_LOWPERF=1）：25/55/85/115/145 秒逐档上升。
            TestLowPerf = Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_LOWPERF") == "1";
            if (TestLowPerf) L.LogInfo("[a11y] TEST LOWPERF MODE: 25/55/85/115/145 秒逐档上升（轻度→均衡→强力→极限→关闭）");
            Evidence.ScanCmd = Environment.GetEnvironmentVariable("MANOSABA_A11Y_SCAN_CMD") ?? "";
            if (Evidence.ScanCmd.Length > 0) L.LogInfo("[a11y] SCAN_CMD=" + Evidence.ScanCmd + "（扫描剧本命令行号）");
            LowPerf.TestStopAnimators = Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_STOPANIM") == "1";
            if (LowPerf.TestStopAnimators) L.LogInfo("[a11y] TEST STOPANIM: 只停动画（用于量界面动画对卡顿的贡献）");
            TestExtreme = Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_EXTREME") == "1";
            if (TestExtreme) L.LogInfo("[a11y] TEST EXTREME MODE: 70s 切极限档、150s 还原（验证黑屏后点击/朗读仍可用）");

            string evCmd = Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_EVCMD");
            if (evCmd == "1" || evCmd == "2")
            {
                TestEvCmdOnce = true;
                CfgEvDiag = true;
                TestEvCmdMode = evCmd;
                L.LogInfo("[a11y] TEST EVCMD=" + evCmd + ": 进入「选证物 / 出示证据」模式（取证用）");
            }
            // 导航验收：合成 Tab（仅 MANOSABA_A11Y_TEST_NAV=1）
            if (Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_NAV") == "1")
            {
                TestNavMode = true;
                _nextSyntheticNavAt = Time.realtimeSinceStartup + 45f;
                A11yHost.NavTogglePressed = SyntheticNavPressed;
                L.LogInfo("[a11y] TEST NAV MODE: 45s 后每 25s 合成一次 Tab");
            }
            else
            {
                // 默认：可配置组合键（Alt+Shift+F1）+ 可选 Tab 备用键。
                A11yHost.NavTogglePressed = NavKeyPressed;
            }

            A11yHost.Validate();

            // ---------- 每帧驱动 ----------
            // BasePlugin 不是 MonoBehaviour，没有 Update，必须挂一个组件。
            try
            {
                AddComponent<PluginBehaviour>();
                L.LogInfo("[a11y] behaviour added");
            }
            catch (Exception e)
            {
                L.LogError("[a11y] AddComponent failed: " + e);
            }

            // ---------- 补丁 ----------
            try
            {
                _harmony = new Harmony(Guid);
                // 逐个显式挂：Harmony 的 PatchAll(Type) 不保证会扫嵌套类，漏挂时不会报错
                // （实测：PatchAll(typeof(Patches)) 后 Print 钩子完全不触发，见 CHANGELOG）。
                //
                // MANOSABA_A11Y_NOPATCH=print,reveal,choice,probe 只为**定位问题**而存在：
                // 2026-10-29 实机发现「打了补丁 → 剧情停在第一句，纯净模式正常推进」，
                // 需要逐组关掉补丁做二分，找出是哪条补丁破坏了 Naninovel 的 async 状态机。
                // 正常玩家不该设置这个变量。
                string noPatch = Environment.GetEnvironmentVariable("MANOSABA_A11Y_NOPATCH") ?? "";
                bool skipPanel = noPatch.IndexOf("panel", StringComparison.OrdinalIgnoreCase) >= 0;
                bool skipReveal = noPatch.IndexOf("reveal", StringComparison.OrdinalIgnoreCase) >= 0;
                bool skipChoice = noPatch.IndexOf("choice", StringComparison.OrdinalIgnoreCase) >= 0;
                bool skipDebate = noPatch.IndexOf("debate", StringComparison.OrdinalIgnoreCase) >= 0;
                bool skipAuthor = noPatch.IndexOf("author", StringComparison.OrdinalIgnoreCase) >= 0;
                L.LogInfo("[a11y] NOPATCH=" + (noPatch.Length == 0 ? "<none>" : noPatch));

                // ★ 这里**没有** TextPrinterManager.Print 的补丁：它返回 UniTask（非 blittable 结构体），
                //   Harmony detour 会搬坏返回值，让 PrintText.Print 的 await 抛
                //   MethodAccessException 并把剧情永久卡死（2026-10-29 实机 + 二分证据）。
                //   文本主钩子是 RevealableText.set_Text，见 Patches.Patch_RevealText 注释。
                // printer 级 AddMessage / SetMessages：本作 ADV 真入口（面板级一条都不响，已删掉那条补丁），
                // 也是「行 id」的唯一来源 → 配音闸门依赖它。返回值 void，detour 安全。
                _harmony.PatchAll(typeof(Patches.Patch_PrinterAddMessage));
                _harmony.PatchAll(typeof(Patches.Patch_PrinterSetMessages));
                if (!skipChoice) _harmony.PatchAll(typeof(Patches.Patch_AddChoiceButton));
                if (!skipReveal) _harmony.PatchAll(typeof(Patches.Patch_RevealText));
                if (!skipAuthor) { Patches.ApplyAdvAuthor(_harmony); Patches.ApplyAdvAuthorName(_harmony); }
                // 辩论面板的 SetText/AddText 用 AccessTools 手工挂（逐个 try/catch，
                // 单条失败不让整个补丁链失效）。依据见 Patches.ApplyManual 注释。
                if (!skipDebate) Patches.ApplyManual(_harmony);
                // 加载界面可见性（Giga LoadingUiExtended）——事件驱动，补轮询查不到的短板。
                Patches.ApplyLoadingUi(_harmony);
                // 审判 HUD（倒计时 / HP）与提交静音：这三类信息导航扫不到，只能靠补丁。
                Patches.ApplyTrialHud(_harmony);
                // 左右键锁在滑条上：补游戏自己的 Slider.OnMove，而不是合成输入。
                _harmony.PatchAll(typeof(SliderOnMovePatch));
                // 非滑条控件的左右键一律吞掉（Toggle/Dropdown 自带的左右改值会破坏
                // 「上下只导航、左右只调滑条」这条交互约束）。
                _harmony.PatchAll(typeof(SelectableOnMovePatch));
                _harmony.PatchAll(typeof(EventSystemSelectOnePatch));
                _harmony.PatchAll(typeof(EventSystemSelectTwoPatch));
                _harmony.PatchAll(typeof(UiVisibilityChangedPatch));
                // Toast 横幅：挂游戏自己的 ToastAppearance.SetText，只读文本，不改显示。
                _harmony.PatchAll(typeof(ToastAppearanceSetTextPatch));
                // 地图选择：@choiceMapArea 打开前补 _displayableAreas，否则游戏等空任务集。
                _harmony.PatchAll(typeof(WitchBookMapAreasPatch));

                // 把已挂补丁数打进日志：漏挂是静默故障，必须能一眼看出来。
                int patched = 0;
                try { foreach (MethodBase _ in _harmony.GetPatchedMethods()) patched++; } catch { patched = -1; }
                L.LogInfo("[a11y] harmony patched, patchedMethods=" + patched);
            }
            catch (Exception e)
            {
                L.LogError("[a11y] harmony patch failed: " + e.Message);
            }

            L.LogInfo("[a11y] loaded v" + Version + " (IL2CPP, BepInEx 6)");
            // 开发者面板开关的配置值要打出来：BepInEx 的 cfg 里如果缺项/拼错，症状是
            // 「按了组合键完全没反应」，正是 0.0.0.5 功能键失效时的排查成本。
            try
            {
                L.LogInfo("[a11y] 剧情跳转（开发者）: allow=" + (CfgAllowScriptJump != null && CfgAllowScriptJump.Value)
                          + " isys=" + InputSysKeys.Available + " 剧本数=" + ScriptIndex.Count);
            }
            catch (Exception e) { L.LogWarning("[a11y] 剧情跳转配置读取失败: " + e.Message); }


            // 功能键配置在启动时**解析一次并写日志**：Hotkey.Down 对认不出的键名静默返回 false，
            // 症状是「按了没反应、日志什么都没有」——正是 0.0.0.3 第一次实机退格失效的排查成本。
            try
            {
                Hotkey.Spec sp; string why;
                if (Hotkey.Parse(CfgRepeatKey.Value, out sp, out why))
                    L.LogInfo("[a11y] 重读按键=" + CfgRepeatKey.Value + " -> KeyCode." + sp.Key);
                else
                    L.LogWarning("[a11y] 重读按键认不出来: " + why);

                // 导航开关键也要打解析结果：写错了就是“按键没反应”，而玩家不可能去看配置文件。
                if (Hotkey.Parse(CfgNavKey.Value, out sp, out why))
                    L.LogInfo("[a11y] 导航开关键=" + CfgNavKey.Value + " -> KeyCode." + sp.Key
                              + (sp.Alt ? " +Alt" : "") + (sp.Ctrl ? " +Ctrl" : "") + (sp.Shift ? " +Shift" : ""));
                else
                    L.LogWarning("[a11y] 导航开关键认不出来：" + CfgNavKey.Value + " —— " + why);
                if (string.IsNullOrEmpty(CfgSilenceKey.Value))
                    L.LogInfo("[a11y] 沉默按键=留空（停用）");
                else if (Hotkey.Parse(CfgSilenceKey.Value, out sp, out why))
                    L.LogInfo("[a11y] 沉默按键=" + CfgSilenceKey.Value + " -> KeyCode." + sp.Key);
                else
                    L.LogWarning("[a11y] 沉默按键认不出来: " + why);

                if (Hotkey.Parse(CfgCycleBackendKey.Value, out sp, out why))
                    L.LogInfo("[a11y] 切换语音后端按键=" + CfgCycleBackendKey.Value + " -> KeyCode." + sp.Key);
                else
                    L.LogWarning("[a11y] 切换语音后端按键认不出来: " + why);
            }
            catch (Exception e) { L.LogWarning("[a11y] 功能键解析: " + e.Message); }
        }

        public override bool Unload()
        {
            try { Speech.Shutdown(); } catch { }
            try { if (_harmony != null) _harmony.UnpatchSelf(); } catch { }
            try { A11yHost.Clear(); } catch { }
            return true;
        }

        // ====================================================================
        // 控制台窗口隐藏
        //
        // 本作是 Unity，BepInEx 会在玩家机器上开一个控制台黑窗口。
        // 那个窗口会抢焦点、在切场景时闪一下，读屏（NVDA/争渡）还会把它的内容
        // 当成活动窗口念 —— 对读屏用户是纯噪声，所以加载后直接隐藏。
        //
        // ★ 运行时隐藏而不是改 `BepInEx.cfg`：不该动别人的配置文件，
        //   而且玩家可能本来就装了 BepInEx（cfg 里有他自己的设置）。
        //   参考实现《不存在》Plugin.cs:348-378 是同一做法。
        // ====================================================================
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        private const int SwHide = 0;

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        private static void HideConsoleWindow()
        {
            try
            {
                if (CfgHideConsole == null || !CfgHideConsole.Value) return;
                IntPtr h = GetConsoleWindow();
                if (h == IntPtr.Zero)
                {
                    A11yHost.Diag("隐藏控制台: 没有控制台窗口（可能未分配/已关闭）");
                    return;
                }

                // ★ 安全闸门：只隐藏真正的控制台窗口（窗口类必须是 ConsoleWindowClass）。
                //   第一版直接 ShowWindow(SW_HIDE) 打到了游戏主窗口上（run55 实机：
                //   日志里的 hwnd 与游戏主窗口句柄相同 → 后面的点击全部点空），
                //   所以这里必须先验类名/进程号，宁可不隐藏也不能把游戏窗口藏了。
                var cls = new StringBuilder(64);
                GetClassName(h, cls, cls.Capacity);
                var title = new StringBuilder(128);
                GetWindowText(h, title, title.Capacity);
                uint pid;
                GetWindowThreadProcessId(h, out pid);

                string className = cls.ToString();
                bool sameProcess = pid == GetCurrentProcessId();
                L.LogInfo("[a11y] 控制台候选 hwnd=" + h + " class=[" + className + "] title=[" + title + "] pid=" + pid + " 本进程=" + sameProcess);

                if (!string.Equals(className, "ConsoleWindowClass", StringComparison.OrdinalIgnoreCase))
                {
                    L.LogInfo("[a11y] 跳过隐藏：窗口类不是 ConsoleWindowClass（不是控制台窗口）");
                    return;
                }

                bool ok = ShowWindow(h, SwHide);
                L.LogInfo("[a11y] 隐藏控制台窗口 hwnd=" + h + " ok=" + ok);
            }
            catch (Exception e)
            {
                A11yHost.Diag("隐藏控制台失败: " + e.Message);
            }
        }

        // ====================================================================
        // 配置：分组名固定三组「朗读」「界面导航」「其它」
        // （流水线 §P2；换名字会让老用户的 cfg 失效）
        // ====================================================================
        private void BindConfig()
        {
            CfgReadUnvoiced = Config.Bind("朗读", "朗读无配音剧情", true,
                "有语音的台词由游戏自己播，再念一遍会重叠；没配音的行必须念。");
            CfgAnnounceOnVoiced = Config.Bind("朗读", "有配音时也报说话人", false,
                "默认关闭：有配音的行完全安静，只留游戏语音（玩家要文本按 Backspace 重读）。\n" +
                "打开 = 有配音的行仍念一遍说话人名字。");
            CfgSpeakWhenUnknown = Config.Bind("朗读", "无法判定时也朗读", false,
                "拿不到「这行有没有配音」的判断时，默认不朗读——宁可漏念，也不要把有配音的剧情念出来。\n" +
                "只有明确查到「这行没有配音」的文本才会按「朗读无配音剧情」处理。");
            CfgVoiceGateVersion = Config.Bind("朗读", "语音闸门版本（内部）", 0,
                "内部迁移标记，请勿修改。旧配置升级时会把「无法判定时也朗读」重置为关闭一次。");
            CfgSpeakName = Config.Bind("朗读", "朗读时带上说话人", true,
                "念成「爱丽丝：……」。");
            CfgReadChoices = Config.Bind("朗读", "朗读选项", true,
                "选项面板出现时把每条选项念出来。");
            CfgChoiceHotkeys = Config.Bind("朗读", "数字键选择选项（旧）", false,
                "按 1-9 直接选对应选项。默认关闭：菜单应只用方向键+回车，数字键是违反 Framework X7 的旧路径。");
            CfgSilenceKey = Config.Bind("朗读", "沉默按键", "",
                "按一下立刻停止朗读（不改变游戏状态）；留空表示停用。");
            // 默认 `=`：Backspace 会和本作自带的“返回上一句”键冲突（玩家实测），
            //   `=` 在这作里没有原生用途，也就不会被游戏抢。
            CfgRepeatKey = Config.Bind("朗读", "重读按键", "=",
                "重读上一句剧情/选项。本作只启用新 Input System，键名照 Unity KeyCode 写；\n"
                + "`=` 直接写等号，也可以写 `Equals`。默认不是 Backspace 的原因：\n"
                + "它会和本作自带的“返回上一句”冲突（玩家实测）。");
            CfgReadDebate = Config.Bind("朗读", "朗读审判议论", false,
                "审判时的论战台词几乎全部带语音，默认不自动朗读（避免与语音叠在一起）；\n"
                + "无论这一项开还是关，**都会进重读缓冲**，按重读键可以再听。");
            CfgSpeechBackend = Config.Bind("朗读", "语音后端", "自动",
                "自动 / NVDA / SAPI / 争渡（具体取值见 Speech.CycleAvailable 支持的列表）。");
            CfgAnnounceLoading = Config.Bind("朗读", "播报加载中", true,
                "加载时念一句「正在加载。」——读屏玩家在加载期没有任何线索，容易以为卡死。\n" +
                "本作实测有明显的黑屏加载段（点新游戏后），所以默认开。");

            CfgMenuNav = Config.Bind("界面导航", "菜单键盘导航（旧模式，默认关闭）", false,
                "旧版的「Alt+Shift+F1 进入导航模式」已停用：它违反 Framework 第 0 条纪律（补丁专属模式/并行焦点）。\n" +
                "保留此开关只为兼容旧配置；新交互应直接使用游戏自己的焦点与方向键。");
            CfgNavKey = Config.Bind("界面导航", "导航开关键", "Alt+Shift+F1",
                "进入/退出界面导航的快捷键（组合键写法，例如 Ctrl+Alt+G）。\n" +
                "★ 默认不是 Tab：本作标题画面会把 Tab 吃掉（主界面出现前按 Tab 有反应、\n" +
                "  出现后没反应），所以主键改成组合键。改坏了也能用下面的「同时允许 Tab」救回来。");
            CfgNavKeyAllowTab = Config.Bind("界面导航", "同时允许 Tab", true,
                "除上面的组合键外，再接受 Tab 当导航开关（Boot/加载阶段有效，标题画面可能被游戏吃掉）。");
            CfgCycleBackendKey = Config.Bind("朗读", "切换语音后端按键", "F7",
                "按一下切到下一个可用的语音后端，并念出新的后端名。\n" +
                "★ 同时装了 NVDA 和争渡的机器，「语音后端 = 自动」会按平台顺序挑中 NVDA；\n" +
                "  如果你平时用争渡却听不到声音，在游戏里按这个键换到争渡即可。");
            CfgSortByPosition = Config.Bind("界面导航", "按屏幕位置排序控件", true,
                "按屏幕坐标（上→下、左→右）排，而不是 Hierarchy 顺序。");
            CfgVisibleOnly = Config.Bind("界面导航", "只导航看得见的控件", true,
                "隐藏/透明/在屏幕外的控件不念。");
            CfgQuitConfirm = Config.Bind("界面导航", "退出前二次确认", true,
                "「退出游戏」只按一下就关掉整个会话，读屏用户分不清它和旁边的按钮，所以补一道确认。");
            CfgQuitNames = Config.Bind("界面导航", "退出确认对象名", "",
                "逗号分隔的 GameObject 名；只有精确命中的按钮才要二次确认。\n" +
                "★ 本作标题菜单与游戏内菜单的「退出」按钮对象名尚未逐个取证（标题菜单是自定义 UI，\n" +
                "  不是 UnityEngine.UI.Button），所以默认留空 = 不启用二次确认。\n" +
                "  取证方法：开「界面诊断日志」进一次标题/菜单，从 [UiNav] 行里抄对象名。");
            CfgExcludeNames = Config.Bind("界面导航", "排除的对象名", "",
                "逗号分隔的 GameObject 名，命中就不纳入导航。\n" +
                "★ 本作存档槽（220 个 Button 全是 <cspace=0.12em>NO DATA）这类控件可以用它排除，\n" +
                "  名字从 [UiNav] 诊断日志实查。");

            CfgStartupHint = Config.Bind("其它", "启动时播报", true,
                "进游戏时念一句「无障碍补丁已加载」。");
            CfgHideConsole = Config.Bind("其它", "隐藏控制台窗口", true,
                "加载后自动隐藏 BepInEx 的控制台窗口（黑窗口会抢前台/闪屏，读屏也读不到它）。\n" +
                "★ 只隐藏窗口，不改 BepInEx.cfg；需要看日志时把它关掉重启即可。");
            CfgTextLocale = Config.Bind("其它", "文本语言", "跟随游戏",
                "跟随游戏 / 简体中文 / 日本語。\n" +
                "★ 游戏本体的语言下拉框在 Options → Message 页（「言語 / Language」），读屏用户摸不到，\n" +
                "  所以在这里直接指定要朗读哪种语言的文本。实机默认是「日本語」。");
            CfgDiagLog = Config.Bind("其它", "界面诊断日志", false,
                "把导航/文本提取的诊断信息写进 BepInEx 日志，只在排查时打开。");
            CfgAllowScriptJump = Config.Bind("其它", "允许剧情跳转（开发者）", false,
                "开启后按 Ctrl+Alt+Shift+F3 打开「剧情跳转」菜单：上下键换剧本、翻页键跳十个、\n" +
                "数字键输入起始行、回车跳到该剧本指定行、Esc 退出。\n" +
                "★ 这是**开发者/测试功能**：会直接跳到没读过的剧情、破坏存档进度、可能剧透。\n" +
                "  正式游玩请保持关闭（默认关闭）。\n" +
                "★ 为什么不是「打开游戏内置开发者面板」（v0.0.0.6 的旧承诺）：实测正式发行版里\n" +
                "  游戏自己没创建调试管理器（DebugOptionsBase.s_debugManager 为 null），\n" +
                "  DebugPanel 只是内存里从未实例化的预制体，那条路在发行版里走不通。\n" +
                "★ 跳转能力来自 Naninovel 的 ScriptPlayerExtensions.LoadAndPlayAtLine，\n" +
                "  0.0.0.9 起已在实机验证过（当时用环境变量 MANOSABA_A11Y_JUMP_LINE 直达 Trial04 第 327 行）。");

            CfgLowPerfMode = Config.Bind("性能", "低性能模式档位", "关闭",
                new ConfigDescription(
                    "默认「关闭」。可选：关闭 / 轻度 / 均衡 / 强力 / 极限。\n" +
                    "运行时按开关键可以在五档之间循环切换（关闭 → 轻度 → 均衡 → 强力 → 极限 → 关闭）。\n" +
                    "★ 实测（0.0.0.15 性能探针，测试机 兆芯 KX-U6780A + 核显，标题画面）：\n" +
                    "  关闭 ≈10.5 帧 → 轻度 ≈14.4 → 均衡 ≈17.3 → 强力 ≈20.4 → 极限（画面全黑）更高。\n" +
                    "  ADV 对白场景渲染成本本来就低，收益会比这个表小；插件自身的每帧开销\n" +
                    "  （原来 10~13ms，限频后 2.5~5ms）在五档里都恒开、无视觉代价。\n" +
                    "★ 轻度：URP 画质降级（渲染缩放 0.8）+ 关柔边阴影。\n" +
                    "  均衡：再降渲染缩放 0.65（窗口 0.85×）、质量等级最低、纹理半分辨率、关抗锯齿与阴影、LOD 0.7。\n" +
                    "  强力：再降渲染缩放 0.5（窗口 0.70×）、纹理四分之一、关各向异性与实时反射、关 VSync 锁 30 帧、停粒子。\n" +
                    "  极限：把画面整个丢掉——相机不画、Renderer 停用、UI 全部刷成黑色，只剩一个黑窗口；\n" +
                    "        另加强制最低 LOD + 单骨骼蒙皮、关所有 URP Volume、相机后处理/阴影/抗锯齿全关、\n" +
                    "        停掉所有 Animator、窗口 0.5×、锁 30 帧。代价（全黑、动画全停）就是这一档的本意。\n" +
                    "        ★ 极限档**不影响点击与朗读**（隐藏 UI 用的是刷颜色，不是关 Canvas），\n" +
                    "        所以读屏玩家照样能推进剧情；但屏幕真的什么都没有，误触会很吓人。\n" +
                    "        不想要这一档，把下面的「允许极限档」关掉即可（关掉后按到极限只播报、不动手）。",
                    new AcceptableValueList<string>("关闭", "轻度", "均衡", "强力", "极限")));
            CfgLowPerfToggleKey = Config.Bind("性能", "低性能模式开关键", "Alt+Shift+F2",
                "运行中开关「低性能模式」的组合键。改成空串 = 只能用配置项开启。\n" +
                "★ 和本作自带按键不冲突（游戏用的是回车/空格/左键/Esc/Ctrl）。");
            CfgLowPerfDegradeUrp = Config.Bind("性能", "降低 URP 画质", true,
                "低性能模式开启时生效：渲染缩放 0.8、关 MSAA、关主光与软阴影、关额外灯光。\n" +
                "★ 画面会变糊、立体感变弱，但能省显卡。关闭模式时会还原原始设置。");
            CfgLowPerfNoShadow = Config.Bind("性能", "关闭柔边阴影（TrueShadow）", true,
                "低性能模式开启时生效：把本作 800 多个柔边阴影组件全部临时关掉。\n" +
                "★ 文字与立绘的阴影会消失、对比度会变，看不清时请关掉这一项。");
            CfgLowPerfQuality = Config.Bind("性能", "允许质量/纹理降级（普通档起）", true,
                "低性能模式到「普通」档时生效：质量等级压到最低、纹理半分辨率、抗锯齿关、\n" +
                "阴影整体关、LOD 偏移 0.7。\n" +
                "★ 画面会明显变糊（立绘与背景都受影响），看不清时请关掉这一项。");
            CfgLowPerfAggressive = Config.Bind("性能", "允许激进档专属手段", true,
                "低性能模式到「激进」档时生效：纹理四分之一、关各向异性过滤、关实时反射探针、\n" +
                "关 VSync 并把帧率上限设到 30、停掉场景里所有粒子。\n" +
                "★ 这是最狠的一档：画面最糊，但帧时间更稳、输入更跟手。");

            CfgLowPerfStopAnim = Config.Bind("性能", "停止界面动画（强力档起）", false,
                "从「强力」档起停掉场景里所有 Animator（界面动画、立绘抖动、过场动画）。默认**关闭**。\n" +
                "★ 为什么默认关：我们量过，但**没有拿到可靠证据**证明它稳定有用——\n" +
                "  同一段剧情推进：停动画 15.5 帧（+28%），但换一轮同样的设置只有 8.1 帧；\n" +
                "  固定静止场景对照的第二轮又因为跳行没生效而作废。噪声很大，不敢默认开。\n" +
                "★ 风险：极少数过场靠 AnimationEvent 回调推进，停动画会让它卡住。\n" +
                "  想省一点主线程可以打开试试；遇到过场不动，立刻关掉本项。");
            CfgLowPerfExtreme = Config.Bind("性能", "允许极限档（画面全黑）", true,
                "「极限」档会把画面整个丢掉：相机不画、Renderer 停用、UI 刷成黑色，屏幕上只剩黑窗口。\n" +
                "★ 不会影响点击与朗读（隐藏 UI 用的是刷颜色，射线判定还在），剧情照样能推进。\n" +
                "★ 不想让这一档真的生效就关掉本项：循环到「极限」时只播报档位名、不改画面。");
            CfgLowPerfLowerResolution = Config.Bind("性能", "允许改变窗口分辨率", true,
                "0.0.16 起按你的要求把「降窗口分辨率」算进档位：\n" +
                "  均衡 0.85×、强力 0.70×、极限 0.50×（都以原生分辨率为基准，反复切档不会越缩越小）。\n" +
                "★ 默认开启；不想让窗口尺寸变就关掉本项（档位里其它手段照旧生效）。\n" +
                "★ 代价：画面更糊、窗口尺寸变化；读屏用户若依赖固定窗口位置可以关掉。");
            CfgLowPerfHint = Config.Bind("性能", "低帧率时提示开启", true,
                "长时间低于 15 帧时，念一句「按 Alt+Shift+F2 可以开启低性能模式」。\n" +
                "★ 只提醒、绝不自动切换：开不开由玩家决定（自动改画面属于替玩家做决策）。");

            // 旧 cfg 迁移（0.0.0.15）：档位改名，旧词仍然认（TryParseMode 里有别名），
            // 但写回新名字，避免玩家在 cfg 里看到过时的词。
            if (CfgLowPerfMode != null)
            {
                string oldMode = (CfgLowPerfMode.Value ?? "").Trim();
                string newMode = null;
                if (oldMode == "保守") newMode = "轻度";
                else if (oldMode == "普通") newMode = "均衡";
                else if (oldMode == "激进") newMode = "强力";
                if (newMode != null)
                {
                    CfgLowPerfMode.Value = newMode;
                    L.LogInfo("[a11y] cfg 迁移：低性能模式档位 " + oldMode + " -> " + newMode);
                }
            }

            // 旧 cfg 迁移：只做“一定知道用户意图”的事。
            try
            {
                // 重读键旧默认 Backspace 与游戏自带键冲突（0.0.0.11 改为 `=`）。
                // 只迁移“完全等于旧默认值”的情形，不碰玩家自己改过的键。
                if (CfgRepeatKey != null && string.Equals((CfgRepeatKey.Value ?? "").Trim(), "Backspace", StringComparison.OrdinalIgnoreCase))
                {
                    CfgRepeatKey.Value = "=";
                    L.LogInfo("[a11y] cfg 迁移：重读按键 Backspace -> = （避让游戏自带键）");
                }
                if (CfgQuitNames != null && (CfgQuitNames.Value ?? "").IndexOf("TODO", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    CfgQuitNames.Value = "Button_Exit";
                    L.LogInfo("[a11y] cfg 迁移：退出确认对象名 TODO -> Button_Exit（实机取证）");
                }
            }
            catch (Exception e) { A11yHost.Diag("cfg 迁移: " + e.Message); }

            // 配音闸门迁移（0.1.1.0）：旧版「无法判定时也朗读」默认 true，会把有配音但没拿到行 id
            // 的剧情念出来。升级到新默认时强制重置一次，并记录版本；之后尊重玩家手改。
            try
            {
                if (CfgVoiceGateVersion != null && CfgVoiceGateVersion.Value < 2)
                {
                    if (CfgSpeakWhenUnknown != null) CfgSpeakWhenUnknown.Value = false;
                    CfgVoiceGateVersion.Value = 2;
                    Config.Save();
                    L.LogInfo("[a11y] cfg 迁移：配音闸门 -> 无法判定时默认不朗读");
                }
                // 0.1.1.0 的沉默键默认从空改成 "0"；旧 cfg 里被写成空串的，补一次默认值。
                // 之后玩家若仍想清空，版本号已到 3，不会再覆盖。
                if (CfgVoiceGateVersion != null && CfgVoiceGateVersion.Value < 3)
                {
                    if (CfgSilenceKey != null && string.IsNullOrEmpty(CfgSilenceKey.Value))
                    {
                        CfgSilenceKey.Value = "0";
                        L.LogInfo("[a11y] cfg 迁移：沉默按键空值 -> 0");
                    }
                    CfgVoiceGateVersion.Value = 3;
                    Config.Save();
                }
                // v4：旧默认「有配音时也报说话人=true」会把角色名念出来；一次性关掉。
                if (CfgVoiceGateVersion != null && CfgVoiceGateVersion.Value < 4)
                {
                    if (CfgAnnounceOnVoiced != null) CfgAnnounceOnVoiced.Value = false;
                    CfgVoiceGateVersion.Value = 4;
                    Config.Save();
                    L.LogInfo("[a11y] cfg 迁移：有配音时也不报说话人（含角色名静默）");
                }
                // v5：数字键直选违反 Framework X7（让玩家背编号）；旧默认 true，一次性关掉。
                if (CfgVoiceGateVersion != null && CfgVoiceGateVersion.Value < 5)
                {
                    if (CfgChoiceHotkeys != null) CfgChoiceHotkeys.Value = false;
                    CfgVoiceGateVersion.Value = 5;
                    Config.Save();
                    L.LogInfo("[a11y] cfg 迁移：数字键直选默认关闭（改走方向键+回车）");
                }
                // v6：v3 曾把空沉默键写成 "0"，但 Hotkey 明确拒绝纯数字（KeyCode.None），
                // 结果是启动日志每次都警告。改回空串（停用），不再制造假默认值。
                if (CfgVoiceGateVersion != null && CfgVoiceGateVersion.Value < 6)
                {
                    if (CfgSilenceKey != null && CfgSilenceKey.Value == "0")
                    {
                        CfgSilenceKey.Value = "";
                        L.LogInfo("[a11y] cfg 迁移：非法沉默按键 \"0\" -> 留空（停用）");
                    }
                    CfgVoiceGateVersion.Value = 6;
                    Config.Save();
                }
            }
            catch (Exception e) { A11yHost.Diag("cfg 配音闸门迁移: " + e.Message); }

            // 无人值守实机测试开关：只有环境变量 MANOSABA_A11Y_TEST=1 时强制打开诊断日志，
            // 让自动化脚本能从 LogOutput.log 里核对「哪一句被念了 / 哪条补丁没接上」。
            try
            {
                if (Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST") == "1")
                {
                    TestMode = true;
                    A11yHost.DiagOn = true; // 纯内存：不能把玩家的 cfg 永久改成开启
                    L.LogInfo("[a11y] TEST MODE: diag on + TestDriver on");
                }
                // 只开诊断日志、不要 TestDriver 介入（实机点鼠标走玩家路径时用这个）
                else if (Environment.GetEnvironmentVariable("MANOSABA_A11Y_DIAG") == "1")
                {
                    A11yHost.DiagOn = true; // 同上
                    L.LogInfo("[a11y] DIAG MODE: diag on, TestDriver off");
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// 交互层的“现在能不能读玩家的选择键”。
    /// 为什么需要：本作只启用新 Input System，平台层热键靠 Win32 全局读键兜底
    /// （A11yHost.UseGlobalKeys）——全局读键不看焦点，玩家在别的程序里敲 1/2/3
    /// 会直接点掉选项、走掉地点、选中证物。所以选择类按键必须先问
    /// 一句“游戏窗口在前台吗”。热键（退格/休眠/F7）不在此列。
    /// </summary>
    internal static class FocusGate
    {
        private static bool _hasKey;
        private static bool _cached;
        private static float _at;

        internal static bool CanReadChoiceKeys()
        {
            try
            {
                float now = UnityEngine.Time.realtimeSinceStartup;
                if (_hasKey && now - _at < 0.25f) return _cached;
                bool ok;
                try { ok = UnityEngine.Application.isFocused; }
                catch { ok = true; }
                // 剧情跳转菜单（开发者功能）打开时，0-9 是「输入起始行」，
                // 不允许同时被选项/地图/证物层读走。
                if (ok && ScriptJump.Active) ok = false;
                _hasKey = true; _cached = ok; _at = now;
                return ok;
            }
            catch { return true; }
        }
    }

    /// <summary>
    /// 每帧驱动（IL2CPP 路线：BasePlugin 没有 Update，必须自己挂 MonoBehaviour）。
    ///
    /// ★ 不在这里直接调 Speech：唯一朗读出口是 Repeat（流水线硬约束）。
    /// ★ Speech.Init 放在第一帧而不是 Load()：初始化要加载 NVDA 客户端/COM，
    ///   放在 Load() 里失败会把整条插件加载链拖死（参考实现同样是首帧再 Init）。
    /// </summary>
    public class PluginBehaviour : MonoBehaviour
    {
        private bool _speechInited;
        private int _ticks;
        /// <summary>上一帧所在的剧本路径；变化即视为新场景/新读档，清空台词缓冲。</summary>
        private string _lastScriptPath = "";
        private bool _lowPerfApplied;

        public void Update()
        {
            _ticks++;

            // 地图页数字键选择要靠 InputSystem 事件队列注一次真实点击（run117/run118：
            // 合成指针事件游戏不认），所以 Tick 必须每帧都走，不能只在测试注入模式下开。
            try { InputInject.Tick(); } catch { }

            if (!_speechInited)
            {
                _speechInited = true;
                try
                {
                    Speech.Init(Plugin.L);
                    Plugin.L.LogInfo("[a11y] 语音后端: " + Speech.BackendName);
                }
                catch (Exception e)
                {
                    Plugin.L.LogError("[a11y] Speech.Init: " + e.Message);
                }

                if (Plugin.CfgStartupHint != null && Plugin.CfgStartupHint.Value)
                {
                    // 念出后端名：用户「听不到声音」时，第一句就能定位是不是后端挑错了
                    // （同时装 NVDA 与争渡的机器，自动档会挑 NVDA）。
                    try { Repeat.Say("魔法少女ノ魔女裁判 无障碍补丁已加载。语音后端 " + Speech.BackendName); } catch { }
                }

            // 低性能模式：配置里开启了就在开局应用一次（默认关闭）。
            // 画面类设置（URP/TrueShadow/分辨率）在这里落地；之后每 3 秒补扫新出现的柔边阴影。
            if (!_lowPerfApplied)
            {
                _lowPerfApplied = true;
                try { LowPerf.ApplyFromConfig(); } catch (Exception e) { A11yHost.Diag("LowPerf: " + e.Message); }
            }
            }

            // 自动化测试：纯逻辑单元自测（MANOSABA_A11Y_SELFTEST=1）。
            // 只在启动时跑一次，把 PASS/FAIL 写进日志，供 tests\Suite.ps1 断言。
            try { SelfTest.Tick(); } catch (Exception e) { A11yHost.Diag("SelfTest: " + e.Message); }

            // 键盘链路诊断（仅 MANOSABA_A11Y_KEYDIAG=1）：每 0.5 秒把「平台层到底能不能读到
            // 方向键/回车」打出来。为什么需要：本作只启用新 Input System，裸 Input 恒抛异常，
            // 所有键盘读取都靠 GlobalKeys（GetAsyncKeyState）兜底；一旦兜底失效，
            // 表现是「导航能进但方向键没反应」这种非常难猜的静默故障。
            try { KeyDiagTick(); } catch (Exception e) { A11yHost.Diag("KeyDiag: " + e.Message); }

            // 运行中切换语音后端（默认 F7）。实机反馈：机器上同时跑 NVDA 和争渡，
            // 自动档挑了 NVDA，玩家实际用争渡 → 一句都听不到。必须给一个游戏内逃生键，
            // 不能要求先去改 cfg 再重启。
            try
            {
                if (Plugin.CfgCycleBackendKey != null && Hotkey.Down(Plugin.CfgCycleBackendKey.Value))
                {
                    string msg = Speech.CycleAvailable();
                    if (!string.IsNullOrEmpty(msg)) Repeat.Say(msg, true);
                    Plugin.L.LogInfo("[a11y] 语音后端切换 -> " + Speech.BackendName);
                }
            }
            catch (Exception e) { A11yHost.Diag("CycleBackend: " + e.Message); }

            // 重读 / 沉默（默认 Backspace / 0）。
            // ★ 为什么必须自己读键：本作只启用新 Input System，裸 UnityEngine.Input 恒抛
            //   InvalidOperationException，所以走 SpecDown（Hotkey 的 Win32 兜底 + 新 Input System）。
            //   平台层只提供 Repeat 缓冲，不会自己去读这两个键。
            try { HotkeyTick(); }
            catch (Exception e) { A11yHost.Diag("Hotkey: " + e.Message); }

            // 测试专用：注入一次键盘（仅 MANOSABA_A11Y_TEST_KEYS=1）。
            // 目的：验证「新 Input System 读取功能键」这条链路（真实玩家按键一定在这里）。
            try { TestKeyInjectTick(); }
            catch (Exception e) { A11yHost.Diag("TestKeyInject: " + e.Message); }

            // 开发者功能：剧情跳转菜单（Ctrl+Alt+Shift+F3；配置「允许剧情跳转（开发者）」默认关闭）
            try { ScriptJump.Update(); }
            catch (Exception e) { A11yHost.Diag("ScriptJump: " + e.Message); }
            try { ScriptJump.TestTick(); }
            catch (Exception e) { A11yHost.Diag("ScriptJump.Test: " + e.Message); }

            PerfProbe.BeginCost("uinav");
            try { if (A11yHost.TickUiNav != null) A11yHost.TickUiNav(); }
            catch (Exception e) { A11yHost.Diag("Tick: " + e.Message); }
            PerfProbe.EndCost("uinav");

            // 场景/剧本切换时清空“上一句”缓冲，避免标题或读档后按重读键念到上一场戏。
            try
            {
                if (Naninovel.Engine.Initialized)
                {
                    Naninovel.IScriptPlayer sp = Naninovel.Engine.GetService<Naninovel.IScriptPlayer>();
                    string cur = (sp != null && sp.PlayedScript != null) ? (sp.PlayedScript.Path ?? "") : "";
                    if (!string.Equals(cur, _lastScriptPath, StringComparison.Ordinal))
                    {
                        _lastScriptPath = cur;
                        Reader.Reset();
                        A11yHost.Diag("Reader.Reset: 剧本切换 -> [" + cur + "]");
                    }
                }
            }
            catch (Exception e) { A11yHost.Diag("Reader.Reset.scene: " + e.Message); }

            // 剧情文本朗读队列（消息级钩子只登记，这里到点统一念，避免一句念两遍）
            PerfProbe.BeginCost("reader");
            try { Reader.Tick(); }
            catch (Exception e) { A11yHost.Diag("Reader.Tick: " + e.Message); }
            PerfProbe.EndCost("reader");

            // 加载播报（本作点「新游戏」后有明显的黑屏加载段）
            PerfProbe.BeginCost("ev");
            try { Evidence.Tick(); } catch (Exception e) { A11yHost.Diag("Evidence: " + e.Message); }
            PerfProbe.EndCost("ev");
            try { LoadingWatch.Update(); }
            catch (Exception e) { A11yHost.Diag("LoadingWatch: " + e.Message); }

            // 整页界面辅助（魔女手册 / 对话记录）：平台导航扫不到关闭按钮与地图地点，
            // 这里自动播报页面内容 + Esc 直接调 CloseButton（详见 ScreenAssist.cs 注释）。
            PerfProbe.BeginCost("screen");
            try { ScreenAssist.Update(); }
            catch (Exception e) { A11yHost.Diag("ScreenAssist: " + e.Message); }

            // 低性能模式（0.0.0.13，默认关闭）：组合键开关、补扫柔边阴影、低帧率只提醒。
            try { LowPerf.Update(); } catch (Exception e) { A11yHost.Diag("LowPerf: " + e.Message); }
            try { TestLowPerfTick(); } catch (Exception e) { A11yHost.Diag("LowPerf.Test: " + e.Message); }
            try { TestExtremeTick(); } catch (Exception e) { A11yHost.Diag("LowPerf.ExtremeTest: " + e.Message); }
            PerfProbe.EndCost("screen");

            // 性能取证探针（仅 MANOSABA_A11Y_PERFDIAG=1）：只测量不改设置
            try { PerfProbe.Tick(); }
            catch (Exception e) { A11yHost.Diag("PerfProbe: " + e.Message); }
            try { PerfProbe.TestTick(); }
            catch (Exception e) { A11yHost.Diag("PerfProbe.Test: " + e.Message); }

            // 界面取证探针（仅 MANOSABA_A11Y_PROBE_UI=1）：转储控件对象名，供别名表取证
            try { UiProbe.Update(); }
            catch (Exception e) { A11yHost.Diag("UiProbe: " + e.Message); }

            // 实机测试驱动器（仅 MANOSABA_A11Y_TEST=1）：点开始按钮 + 开自动播放
            if (Plugin.TestMode)
            {
                try { TestDriver.Update(); }
                catch (Exception e) { A11yHost.Diag("TestDriver: " + e.Message); }
            }

            // 剧本跳转（仅诊断用 MANOSABA_A11Y_JUMP=<脚本路径>）：直接加载指定剧本，
            // 用来快速验证「带说话人的对白 / 辩论 / 选项」这些前面几十句旁白覆盖不到的分支。
            // 正常玩家不会设置这个变量；它跳过游戏流程，所以**不能**当验收路径（只用来测朗读链）。
            try { JumpTick(); } catch (Exception e) { A11yHost.Diag("JumpTick: " + e.Message); }

            // 文本语言（配置里指定，读屏用户摸不到游戏内语言下拉框）
            try { Locale.Update(); } catch (Exception e) { A11yHost.Diag("Locale.Update: " + e.Message); }
        }

        // ==================== 重读 / 沉默 ====================
        //
        // 玩家要求（2026-10-29）：退格重读上一句，**只包含剧情文字和选项**。
        // 为什么不能直接用平台层的 Repeat.Again()：界面导航的播报（「系统设置，按钮。2 / 5」）
        // 也走 Repeat.Say，直接 Again 会重读那条导航文本，不是玩家要的「上一句剧情」。
        // 所以 Reader 自己维护一条「剧情专用」的最后一句（含选项播报），这里只重读它。
        private static void HotkeyTick()
        {
            string repeatSpec = Plugin.CfgRepeatKey == null ? "" : (Plugin.CfgRepeatKey.Value ?? "");
            if (repeatSpec.Length > 0 && SpecDownBeh(repeatSpec))
            {
                string last = Reader.LastLine;
                if (string.IsNullOrEmpty(last))
                {
                    Repeat.Say("还没有朗读过内容。", true);
                }
                else
                {
                    A11yHost.Diag("重读: " + last);
                    Repeat.Say(last, true);
                }
            }

            string silenceSpec = Plugin.CfgSilenceKey == null ? "" : (Plugin.CfgSilenceKey.Value ?? "");
            if (silenceSpec.Length > 0 && SpecDownBeh(silenceSpec))
            {
                try { Speech.Stop(); } catch (Exception e) { A11yHost.Diag("沉默: " + e.Message); }
            }
        }

        /// <summary>
        /// 功能键读取：平台层 <see cref="Hotkey"/> 与「新 Input System」两路并集。
        /// 具体实现见 <see cref="Plugin.SpecDown"/>（放在 Plugin 类里，导航开关键也要用）。
        /// </summary>
        private static bool SpecDownBeh(string spec)
        {
            return Plugin.SpecDown(spec);
        }

        // ==================== 测试专用：注入 Backspace ====================
        // 只在 MANOSABA_A11Y_TEST_KEYS=1 时启用；发布版不会走到。
        // 为什么要这个：自动化环境里 keybd_event 注入的键进不了 GetAsyncKeyState
        // （0.0.0.5 实测 sawKey=False），而「新 Input System」能读到游戏自己队列里的按键状态。
        // 这条路径可以端到端验证「读键 → Reader.LastLine → Repeat.Say」。
        private static bool _keyInjectRead;
        private static bool _keyInjectOn;
        private static float _nextKeyInjectAt = -1f;
        private static int _keyInjects;

        // 另一个测试钩子：MANOSABA_A11Y_TEST_REPEAT=1 → 40s 时按一次「重读」的代码路径
        // （不经过读键，只验证 Reader.LastLine → Repeat.Say 这一段）。
        // 为什么需要：自动化环境里 Win32/InputSystem 两条注入都进不来（实测），
        // 而读键链路已经由单元用例（Hotkey.Parse）与 KEYDIAG（reading=true）覆盖。
        private static bool _testRepeatRead;
        private static bool _testRepeatOn;
        private static float _nextTestRepeatAt = -1f;
        private static int _testRepeats;

        // 整页界面 Esc 关闭的测试钩子（MANOSABA_A11Y_TEST_ESC=1）
        private static bool _testEscRead;
        private static bool _testEscOn;
        private static float _nextTestEscAt = -1f;
        private static int _testEscs;
        private static bool _testMapSimulated;
        private static bool _testEvModeDone;

        private static float _nextEvProbeAt;

        /// <summary>
        /// 自动化取证：低性能模式五档阶梯（MANOSABA_A11Y_TEST_LOWPERF=1）。
        /// 时间表：25s 轻度 → 55s 均衡 → 85s 强力 → 115s 极限 → 145s 关闭。
        /// 为什么需要：本机自动化环境的键盘注入进不了游戏（keybd_event/SendInput 都被挡），
        /// 组合键的真实链路只能靠单元断言（Hotkey.Parse/TryParseMode）覆盖，
        /// 档位行为与还原用这个钩子取证（每档之间留 30 秒，性能探针才能算出平均帧率）。
        /// </summary>
        private static void TestLowPerfTick()
        {
            if (!Plugin.TestLowPerf) return;
            float now = Time.realtimeSinceStartup;
            int stage = Plugin._testLowPerfStage;

            if (stage == 0 && now >= 25f) { Step(LowPerf.Mode.Light, now); }
            else if (stage == 1 && now >= 55f) { Step(LowPerf.Mode.Balanced, now); }
            else if (stage == 2 && now >= 85f) { Step(LowPerf.Mode.Strong, now); }
            else if (stage == 3 && now >= 115f) { Step(LowPerf.Mode.Extreme, now); }
            else if (stage == 4 && now >= 145f) { Step(LowPerf.Mode.Off, now); }
        }

        /// <summary>
        /// 极限档安全性取证（MANOSABA_A11Y_TEST_EXTREME=1）：70 秒切到「极限」，150 秒还原。
        /// 为什么单独一个钩子：要证明「画面全黑以后点击与朗读还在」（即黑屏没有把 UGUI 射线弄废）。
        /// 探针会在 70–150 秒之间持续点击并统计 Reader.say 是否还在增长。
        /// </summary>
        private static void TestExtremeTick()
        {
            if (!Plugin.TestExtreme) return;
            float now = Time.realtimeSinceStartup;
            if (Plugin._testExtremeStage == 0 && now >= 70f)
            {
                Plugin._testExtremeStage = 1;
                Plugin.L.LogInfo("[a11y] TEST EXTREME: 切到极限档 (t=" + now.ToString("F1") + ")");
                LowPerf.SetMode(LowPerf.Mode.Extreme, "自动化-极限档取证");
            }
            else if (Plugin._testExtremeStage == 1 && now >= 150f)
            {
                Plugin._testExtremeStage = 2;
                Plugin.L.LogInfo("[a11y] TEST EXTREME: 还原到关闭档 (t=" + now.ToString("F1") + ")");
                LowPerf.SetMode(LowPerf.Mode.Off, "自动化-极限档取证结束");
            }
        }

        private static void Step(LowPerf.Mode mode, float now)
        {
            Plugin._testLowPerfStage++;
            Plugin.L.LogInfo("[a11y] TEST LOWPERF: 切到 " + LowPerf.Name(mode) + " 档 (t=" + now.ToString("F1") + ")");
            LowPerf.SetMode(mode, "自动化测试");
        }

        private static void TestKeyInjectTick()
        {
            if (!_testRepeatRead)
            {
                _testRepeatRead = true;
                _testRepeatOn = Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_REPEAT") == "1";
                if (_testRepeatOn)
                {
                    Plugin.L.LogInfo("[a11y] TEST REPEAT MODE: 40s 起每 25s 触发一次重读（验证 LastLine → Repeat.Say）");
                    _nextTestRepeatAt = Time.realtimeSinceStartup + 40f;
                }
            }
            if (_testRepeatOn && Time.realtimeSinceStartup >= _nextTestRepeatAt)
            {
                _nextTestRepeatAt = Time.realtimeSinceStartup + 25f;
                _testRepeats++;
                string last = Reader.LastLine;
                Plugin.L.LogInfo("[a11y] TEST REPEAT #" + _testRepeats + ": 触发重读 t=" + Time.realtimeSinceStartup.ToString("F1")
                               + " last=" + (string.IsNullOrEmpty(last) ? "<null>" : "len" + last.Length));
                if (string.IsNullOrEmpty(last)) Repeat.Say("还没有朗读过内容。", true);
                else { A11yHost.Diag("重读: " + last); Repeat.Say(last, true); }
            }

            if (!_keyInjectRead)
            {
                _keyInjectRead = true;
                _keyInjectOn = Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_KEYS") == "1";
                if (_keyInjectOn)
                {
                    Plugin.L.LogInfo("[a11y] TEST KEYS MODE: 每 20s 注入一次 Backspace（验证新 Input System 读键链路）");
                    _nextKeyInjectAt = Time.realtimeSinceStartup + 30f;
                }
            }

            // 整页界面的 Esc 关闭测试钩子（自动化环境键盘注入被系统挡掉，见 ScreenAssist.SimulateEscape 注释）
            if (!_testEscRead)
            {
                _testEscRead = true;
                _testEscOn = Environment.GetEnvironmentVariable("MANOSABA_A11Y_TEST_ESC") == "1";
                if (_testEscOn)
                {
                    Plugin.L.LogInfo("[a11y] TEST ESC MODE: 45s 起每 20s 尝试关闭整页界面（魔女手册/记录）");
                    _nextTestEscAt = Time.realtimeSinceStartup + 45f;
                }
            }
            if (_testEscOn && Time.realtimeSinceStartup >= _nextTestEscAt)
            {
                _nextTestEscAt = Time.realtimeSinceStartup + 20f;
                _testEscs++;
                bool handled = ScreenAssist.SimulateEscape();
                Plugin.L.LogInfo("[a11y] TEST ESC #" + _testEscs + ": 触发关闭 t=" + Time.realtimeSinceStartup.ToString("F1")
                               + " handled=" + handled);
            }

            // 地图地点选择验收：地图页一出现就把前 5 个地点置为可点（只做一次）
            if (Plugin.TestMapChoiceOnce && !_testMapSimulated)
            {
                if (ScreenAssist.MapVisible)
                {
                    _testMapSimulated = true;
                    // 不再用 SimulateChoice 强行 Show 标签：那会把「游戏没允许去的地点」
                    // 也弄成可见，污染判据。这里保持游戏原生状态，只看我们认不认得出来。
                    Plugin.L.LogInfo("[a11y] TEST MAPCHOICE: 地图页已出现（保持游戏原生状态）");
                }
            }

            // 出示证据取证（MANOSABA_A11Y_TEST_EVMODE=1 / TEST_EVCMD=1）：
            // 手册打开后，走一次游戏自己的「进入选证物模式」入口，看真实界面长什么样。
            // - EVCMD：调 WitchBookUi.ChoiceEvidenceAsync(Clue)，等价于 @choiceEvidence 打开界面那一步（首选）
            // - EVMODE：退而求其次，只点亮当前页的「出示证据」按钮（实测基类页会 NRE，仅备用）
            if ((Plugin.TestEvModeOnce || Plugin.TestEvCmdOnce) && !_testEvModeDone)
            {
                if (Time.realtimeSinceStartup >= _nextEvProbeAt)
                {
                    _nextEvProbeAt = Time.realtimeSinceStartup + 5f;
                    bool hb = false; string err = "";
                    try { hb = Evidence.HasBookUi; } catch (Exception e2) { err = e2.GetType().Name + ":" + e2.Message; }
                    A11yHost.Diag("EVIDENCE 钩子等待中: hasBook=" + hb + " mode=" + Plugin.TestEvCmdMode
                                  + " t=" + Time.realtimeSinceStartup.ToString("F1") + (err.Length > 0 ? " err=" + err : ""));
                }
                if (Plugin.TestEvCmdOnce && Plugin.TestEvCmdMode == "2")
                {
                    // 等手册真的打开再跑命令：命令本身会打开手册，但我们希望先有 UI 实例
                    if (Evidence.HasBookUi) _testEvModeDone = Evidence.TryRunChoiceEvidenceCommand("1-10");
                }
                else if (Plugin.TestEvCmdOnce) _testEvModeDone = Evidence.TryStartChoiceEvidence();
                else _testEvModeDone = Evidence.TryShowPresentMode();
            }

            if (!_keyInjectOn) return;

            InputInject.Tick(); // 到点抬起（不 Tick 的话键会一直处于按下状态）

            float now = Time.realtimeSinceStartup;
            if (now < _nextKeyInjectAt) return;
            _nextKeyInjectAt = now + 20f;
            _keyInjects++;
            Plugin.L.LogInfo("[a11y] TEST KEYS: 注入 Backspace #" + _keyInjects + " t=" + now.ToString("F1") + " last=" + (Reader.LastLine == null ? "<null>" : "len" + Reader.LastLine.Length));
            InputInject.PressKey(UnityEngine.InputSystem.Key.Backspace, 0.35f);
        }

        // ==================== 键盘链路诊断 ====================
        // 本作只启用新 Input System（旧 UnityEngine.Input 恒抛 InvalidOperationException），
        // 所以平台层的 Tab/方向键/回车全部要经 GlobalKeys（Win32 GetAsyncKeyState）兜底。
        // 一旦兜底失效，症状是「导航能进、方向键没反应」——静默且极难猜，所以留一个开关。
        private static bool _keyDiagRead;
        private static bool _keyDiagOn;
        private static float _keyDiagAt;

        private static void KeyDiagTick()
        {
            if (!_keyDiagRead)
            {
                _keyDiagRead = true;
                _keyDiagOn = Environment.GetEnvironmentVariable("MANOSABA_A11Y_KEYDIAG") == "1";
                if (_keyDiagOn) Plugin.L.LogInfo("[a11y] KEYDIAG MODE: 每 0.5s 打印键盘读取状态");
            }
            if (!_keyDiagOn) return;

            float now = Time.realtimeSinceStartup;
            if (now < _keyDiagAt) return;
            _keyDiagAt = now + 0.5f;

            try
            {
                Plugin.L.LogInfo("KEYDIAG reading=" + GlobalKeys.Reading
                    + " available=" + GlobalKeys.Available
                    + " up=" + GlobalKeys.Held(KeyCode.UpArrow)
                    + " down=" + GlobalKeys.Held(KeyCode.DownArrow)
                    + " enter=" + GlobalKeys.Held(KeyCode.Return)
                    + " tab=" + GlobalKeys.Held(KeyCode.Tab)
                    + " f1=" + GlobalKeys.Held(KeyCode.F1)
                    + " alt=" + GlobalKeys.Held(KeyCode.LeftAlt)
                    + " shift=" + GlobalKeys.Held(KeyCode.LeftShift)
                    + " back=" + GlobalKeys.Held(KeyCode.Backspace)
                    + " esc=" + GlobalKeys.Held(KeyCode.Escape)
                    + " escIsys=" + InputSysKeys.Held(KeyCode.Escape)
                    + " backspaceVk=" + (GlobalKeys.Reading ? "on" : "off")
                    + " repeat=" + (Plugin.CfgRepeatKey == null ? "<null>" : "[" + Plugin.CfgRepeatKey.Value + "]")
                    + " last=" + (Reader.LastLine == null ? "<null>" : "len" + Reader.LastLine.Length)
                    + " isys=" + InputSysKeys.Available
                    + " isysBack=" + InputSysKeys.Held(KeyCode.Backspace));
            }
            catch (Exception e) { Plugin.L.LogInfo("KEYDIAG 异常: " + e.Message); }
        }

        private static string _jumpPath;
        private static int _jumpLine = -1;
        private static bool _jumpPathRead;
        private static bool _jumped;
        private static float _jumpAt = -1f;
        private static bool _storySeen;

        private void JumpTick()
        {
            if (!_jumpPathRead)
            {
                _jumpPathRead = true;
                _jumpPath = Environment.GetEnvironmentVariable("MANOSABA_A11Y_JUMP");
                Plugin.L.LogInfo("[a11y] JUMP env 探针=" + (_jumpPath ?? "<null>"));
                // 本作由启动器转交 Steam 时不会继承自定义环境变量；开发机可用游戏根目录的
                // a11y_jump.txt 代替环境变量（内容为脚本路径，或 "脚本路径|行号"）。
                try
                {
                    string jumpFile = System.IO.Path.Combine(Paths.GameRootPath, "a11y_jump.txt");
                    if (string.IsNullOrEmpty(_jumpPath) && System.IO.File.Exists(jumpFile))
                        _jumpPath = System.IO.File.ReadAllText(jumpFile).Trim();
                }
                catch (Exception e) { Plugin.L.LogWarning("[a11y] 读取 a11y_jump.txt 失败: " + e.Message); }
                // 文件内容也允许 "脚本路径|行号"；必须把 "|行号" 从路径里剥掉，
                // 否则 LoadAndPlayAtLine 会拿 "Act...Trial05|590" 当脚本名，静默失败。
                if (!string.IsNullOrEmpty(_jumpPath))
                {
                    int fileBar = _jumpPath.LastIndexOf('|');
                    if (fileBar > 0)
                    {
                        int fileLine;
                        if (int.TryParse(_jumpPath.Substring(fileBar + 1), out fileLine))
                        {
                            _jumpLine = fileLine;
                            _jumpPath = _jumpPath.Substring(0, fileBar);
                        }
                    }
                }
                // MANOSABA_A11Y_JUMP_LINE="<scriptPath>|<lineIndex>"：跳到剧本的**指定行**。
                // 为什么需要它：`LoadAndPlay` 只把脚本装进播放列表，遇到 `@choiceEvidence`
                // 这种要等玩家操作的命令就走不到（试过调 UI 方法、单独执行 Command 都不行）。
                // `ScriptPlayerExtensions.LoadAndPlayAtLine(script, line, inline)` 是官方给的
                // 「从第 N 行开始播」，能精确落到那一行，见 0.0.0.9 取证记录。
                string jumpLineSpec = Environment.GetEnvironmentVariable("MANOSABA_A11Y_JUMP_LINE");
                if (!string.IsNullOrEmpty(jumpLineSpec))
                {
                    int bar = jumpLineSpec.LastIndexOf('|');
                    if (bar > 0)
                    {
                        _jumpPath = jumpLineSpec.Substring(0, bar);
                        int parsed;
                        if (int.TryParse(jumpLineSpec.Substring(bar + 1), out parsed)) _jumpLine = parsed;
                    }
                    Plugin.L.LogInfo("[a11y] JUMP_LINE=" + _jumpPath + " line=" + _jumpLine
                                     + "（诊断用：跳到剧本指定行）");
                }
                if (!string.IsNullOrEmpty(_jumpPath))
                    Plugin.L.LogInfo("[a11y] JUMP=" + _jumpPath + "（诊断用：跳过游戏流程直接加载剧本）");
            }
            if (string.IsNullOrEmpty(_jumpPath) || _jumped) return;
            if (!Naninovel.Engine.Initialized) return;

            // 只有**真的进了正片**之后再跳。理由（run16 实机）：在标题画面直接 LoadAndPlay
            // 只推进了脚本状态机，UI 还停在标题 —— 那种状态下什么补丁点都验证不到。
            if (!_storySeen)
            {
                try
                {
                    Naninovel.IScriptPlayer sp0 = Naninovel.Engine.GetService<Naninovel.IScriptPlayer>();
                    string p0 = "";
                    try { p0 = sp0 == null || sp0.PlayedScript == null ? "" : sp0.PlayedScript.Path; } catch { }
                    if (sp0 != null && sp0.Playing && p0 != null && p0.StartsWith("Act"))
                    {
                        _storySeen = true;
                        _jumpAt = Time.unscaledTime + 4f;
                        Plugin.L.LogInfo("[a11y] JUMP 已进正片（path=" + p0 + "），4 秒后跳转到 " + _jumpPath);
                    }
                }
                catch { }
                return;
            }

            if (_jumpAt < 0f) { _jumpAt = Time.unscaledTime + 4f; return; }
            if (Time.unscaledTime < _jumpAt) return;

            _jumped = true;
            try
            {
                Naninovel.IScriptPlayer sp = Naninovel.Engine.GetService<Naninovel.IScriptPlayer>();
                if (sp == null) { Plugin.L.LogWarning("[a11y] JUMP 失败：拿不到 IScriptPlayer"); return; }
                if (_jumpLine >= 0)
                {
                    Naninovel.UniTaskExtensions.Forget(
                        Naninovel.ScriptPlayerExtensions.LoadAndPlayAtLine(sp, _jumpPath, _jumpLine, 0));
                    Plugin.L.LogInfo("[a11y] JUMP LoadAndPlayAtLine 已发出: " + _jumpPath + " line=" + _jumpLine);
                }
                else
                {
                    Naninovel.UniTaskExtensions.Forget(Naninovel.ScriptPlayerExtensions.LoadAndPlay(sp, _jumpPath, 0));
                    Plugin.L.LogInfo("[a11y] JUMP LoadAndPlay 已发出: " + _jumpPath);
                }
            }
            catch (Exception e) { Plugin.L.LogWarning("[a11y] JUMP 异常: " + e.Message); }
        }

        public void OnDestroy()
        {
            // 卸载时把低性能模式改过的画面设置还原，别把玩家的画质留在降级状态。
            try { LowPerf.Shutdown(); } catch { }

            try { Speech.Shutdown(); } catch { }
            try { A11yHost.Clear(); } catch { }
        }
    }

    // Harmony 补丁集中在 Patches.cs（含 ADV 打印链、辩论面板、选项面板）。
}




