// ============================================================================
// A11yFocus —— 把「游戏自己的 UI 焦点」补成可用的键盘焦点（Framework 第 0 条纪律）
//
// 设计约束（详见 docs/交互形态判定.md）：
//   · 不新增模式、不抢热键、不画焦点框、不维护第二个焦点索引；
//   · 只服务当前**可见**的 Naninovel CustomUI；控件就是游戏自己的 Selectable；
//   · 导航图只补 Navigation，选中项仍由 EventSystem / 游戏自己的 InputSystemUIInputModule 维护；
//   · 初始选中只在「没有有效选中」时种一次，之后不每帧拉回，避免和游戏导航互相打架；
//   · Enter/Space 用 ExecuteEvents 调按钮自身的 ISubmitHandler；若游戏的 Submit 本帧已触发则跳过，
//     防止一次按键触发两次。
//
// 这个文件是逐作层（L3）对 Naninovel UI 的 B 路线实现：游戏有完整焦点层，但出厂 UI 的
// focusObject/selectables 没接线，所以只补「接线」，不替换输入系统。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using Naninovel.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using WitchTrials.Views;

namespace ManosabaA11y
{
    internal static class A11yFocus
    {
        // 界面事件触发扫描；选中项失效时用帧数退避兜底，不用真实时间做门控。
        // 这样即使 Options 打开时 HandleVisibilityChanged 没来，也能在一两帧内发现选中项不属于当前 UI。
        private static int _nextScanFrame;
        private static bool _forceScan;
        internal static GameObject LockedSlider;
        internal static int LockUntilFrame;

        /// <summary>UI 显示/隐藏事件把下一次扫描提前；避免只靠定时轮询猜界面。</summary>
        internal static void RequestScan()
        {
            _forceScan = true;
            _nextScanFrame = 0;
        }

        internal static bool IsFocusLocked(GameObject selected)
        {
            if (LockedSlider == null) return false;
            if (Time.frameCount > LockUntilFrame)
            {
                LockedSlider = null;
                return false;
            }
            return selected != null && selected != LockedSlider;
        }
        private static CustomUI _ui;
        private static readonly List<Selectable> _items = new List<Selectable>(32);
        private static string _signature = "";
        private static int _lastSeedFrame = -1;
        private static CustomUI _seededUi;        // 每个 UI 第一次出现时从第一项开始，之后尊重游戏选中项
        private static GameObject _lastSel;       // 最近一次有效的游戏选中项（用于被清空时兜底）
        private static GameObject _announcedSel;  // 最近一次播报过的选中项
        private static int _reannounceFrame = -1;
        private static WitchTrials.Views.ExecutionButtonScreen _exec;
        private static bool _execPressed;
        private static bool _execFullAnnounced;
        // 方向键先记一帧，下一帧再判断游戏有没有自己移动；避免和游戏各移动一次。
        private static int _navAt = -1;
        private static int _navDir;
        private static GameObject _navStart;

        internal static void Tick()
        {
            // 地图选点 / 证物出示有自己的键盘交互，此时 A11yFocus 不干预。
            if (MapChoice.IsChoosing || Evidence.IsChoosing) return;

            // 本作的 InputSystem UI 模块在部分界面只处理指针，键盘 Move 不会送到
            // Selectable；如果这一帧方向键按下后选中项仍是上一帧的同一个，就由
            // 我们显式移动，避免标题/菜单“按上下没反应”。游戏自己已经移动时
            // （cur != _lastSel）不重复移动。
            HandleVerticalNavigation();
            TrackSelection();
            if (_items.Count > 0)
            {
                // 处刑按钮是“按住蓄力”，不能走普通 submit；先交给游戏自己的
                // PressAsync/ReleaseAsync，再决定要不要补 Submit。
                if (!HandleExecution(_items)) HandleActivation(_items);
            }
            else
            {
                ReleaseExecution();
            }

            // 开关/下拉被提交后，游戏可能只改值不改选中项；隔两帧重播一次，
            // 让读屏听到「开/关」或新的下拉值，而不是只听到旧状态。
            if (_reannounceFrame >= 0 && Time.frameCount >= _reannounceFrame)
            {
                _reannounceFrame = -1;
                _announcedSel = null;
            }

            GameObject cur = EventSystem.current == null ? null : EventSystem.current.currentSelectedGameObject;
            bool invalid = _items.Count > 0 && !Contains(_items, cur);
            bool needScan = _forceScan || _ui == null || invalid;

            if (needScan && Time.frameCount >= _nextScanFrame)
            {
                _forceScan = false;
                _nextScanFrame = Time.frameCount + 2;
                try
                {
                    ScanAndSeed();
                }
                catch (Exception e)
                {
                    A11yHost.Diag("A11yFocus: " + e.GetType().Name + ": " + e.Message);
                }
                cur = EventSystem.current == null ? null : EventSystem.current.currentSelectedGameObject;
                // 扫描后仍不属于当前 UI：说明该界面没有可导航控件或 FindActiveUi 没找到，
                // 退避 30 帧，避免每帧全场景扫描拖慢游戏。
                if (invalid && _items.Count > 0 && !Contains(_items, cur))
                    _nextScanFrame = Time.frameCount + 30;
            }

            // 选中项变化只播报一次；选中项不属于当前 UI 时不播报（避免念到隐藏界面）。
            if (Contains(_items, cur) && !ReferenceEquals(cur, _announcedSel))
            {
                _announcedSel = cur;
                A11yHost.Diag("A11yFocus: sel -> " + PathOf(cur));
                Announce(cur);
                RememberSlider(cur);
            }
            else if (ReferenceEquals(cur, _announcedSel))
            {
                AnnounceSliderChange(cur);
            }
        }

        /// <summary>
        /// 键盘上下导航的兜底：游戏部分界面不把 Move 事件送给 Selectable。
        /// 仅在“这一帧方向键按下、但选中项仍是上一帧同一项”时移动，游戏自己
        /// 已经处理过的界面不会二次移动。选项面板与处刑按钮由各自逻辑接管。
        /// </summary>
        private static void HandleVerticalNavigation()
        {
            if (_ui == null || _items.Count < 2) return;
            string uiName = _ui.name ?? "";
            if (uiName.IndexOf("ChoiceHandler", StringComparison.OrdinalIgnoreCase) >= 0) return;
            if (uiName.IndexOf("Execution", StringComparison.OrdinalIgnoreCase) >= 0) return;

            EventSystem es = EventSystem.current;
            if (es == null) return;
            GameObject cur = es.currentSelectedGameObject;

            // 上一帧收到方向键：先看游戏有没有自己移动。
            // 已经移动就尊重游戏；没移动才由我们补一步。
            if (_navAt >= 0)
            {
                if (Time.frameCount <= _navAt) return;
                GameObject start = _navStart;
                int dir = _navDir;
                _navAt = -1;
                _navStart = null;
                if (cur == null || start == null || cur.GetInstanceID() != start.GetInstanceID()) return;
                if (!Contains(_items, cur)) return;
                Selectable sel = cur.GetComponent<Selectable>();
                int idx = sel == null ? -1 : _items.IndexOf(sel);
                if (idx < 0) return;
                int next = dir > 0 ? Math.Min(idx + 1, _items.Count - 1) : Math.Max(idx - 1, 0);
                if (next == idx) return;
                es.SetSelectedGameObject(_items[next].gameObject);
                A11yHost.Diag("A11yFocus: nav " + (dir > 0 ? "down" : "up") + " -> " + PathOf(_items[next].gameObject));
                return;
            }

            Keyboard kb = Keyboard.current;
            bool down = kb != null && kb.downArrowKey.wasPressedThisFrame;
            bool up = kb != null && kb.upArrowKey.wasPressedThisFrame;
            // 新版 Input System 在个别界面会先于插件清掉 wasPressedThisFrame；
            // 旧输入锁存器作为兜底，保证标题/菜单至少有一条路径能收到方向键。
            if (!down) down = KeyEdge.Pressed(KeyCode.DownArrow);
            if (!up) up = KeyEdge.Pressed(KeyCode.UpArrow);
            if (!down && !up) return;
            if (cur == null || !Contains(_items, cur)) return;
            // 这一帧游戏已经自己移动过了（cur 与上一帧不同），不要再补一步。
            if (_lastSel == null || cur.GetInstanceID() != _lastSel.GetInstanceID()) return;

            // 不立刻移动：记下起点，下一帧确认游戏没有处理，再补一步。
            _navAt = Time.frameCount;
            _navDir = down ? 1 : -1;
            _navStart = cur;
        }

        /// <summary>
        /// 只在界面显示/隐藏、当前选中失效、或首次启动时扫一次；
        /// 不再每 0.35s 扫 Resources.FindObjectsOfTypeAll。
        /// </summary>
        private static void ScanAndSeed()
        {
            CustomUI best = FindActiveUi();
            if (best == null)
            {
                if (_ui != null) A11yHost.Diag("A11yFocus: 无可见 CustomUI");
                _ui = null;
                _items.Clear();
                _signature = "";
                _announcedSel = null;
                return;
            }

            if (!ReferenceEquals(best, _ui))
            {
                _ui = best;
                _items.Clear();
                _signature = "";
            }

            Collect(best, _items);
            if (_items.Count == 0)
            {
                // 界面正在淡入/切页时 alpha 还不满足，控件会被过滤光。
                // 不能把 _ui 留在“有 UI 但 0 项”状态，否则 invalid=false 就再也不会重扫。
                _ui = null;
                _signature = "";
                _nextScanFrame = Time.frameCount + 30;
                return;
            }

            // 游戏在 SetFocus/FocusObject 时可能把 Navigation 还原成预制体里的 None；
            // 每次重新扫描后补一次，之后由 EventSystem 自己处理方向键。
            ApplyNavigation(_items);
            SeedSelection(best, _items);

            string sig = Signature(_items);
            if (!string.Equals(sig, _signature, StringComparison.Ordinal))
            {
                _signature = sig;
                A11yHost.Diag("A11yFocus: ui=" + best.GetType().Name + " items=" + _items.Count
                              + " [" + Describe(_items) + "]");
            }
        }

        /// <summary>只在没有有效选中项时种一次；不做每帧拉回。</summary>
        private static void SeedSelection(CustomUI ui, List<Selectable> items)
        {
            EventSystem es = EventSystem.current;
            if (es == null) return;

            GameObject cur = es.currentSelectedGameObject;
            Selectable curSel = cur == null ? null : cur.GetComponent<Selectable>();
            // 只要当前选中项仍是这个界面的可用项，就不要重新种焦点。
            // 标题界面的 CustomUI 实例可能每次扫描都换一个；旧逻辑用
            // ReferenceEquals(_seededUi, ui) 判 firstTime，会在玩家按 Down 后
            // 立刻把焦点种回第一项（LoadGame），导致方向键看起来失灵。
            bool valid = cur != null && Contains(items, cur) && IsUsable(curSel);
            if (valid) _seededUi = ui;
            if (!valid)
            {
                // 每帧只种一次，避免和游戏同帧的 SetSelectedGameObject 互相覆盖。
                if (_lastSeedFrame == Time.frameCount) return;
                _lastSeedFrame = Time.frameCount;

                // 游戏有时会把选中项清空；恢复「最近一次有效项」，而不是永远弹回第一项，
                // 否则玩家按一下方向键，下一帧就被游戏弹回 Load，Enter 永远开存档。
                Selectable fallback = null;
                if (_lastSel != null && Contains(items, _lastSel)) fallback = _lastSel.GetComponent<Selectable>();
                if (fallback == null || !IsUsable(fallback)) fallback = items[0];
                es.SetSelectedGameObject(fallback.gameObject);
                cur = fallback.gameObject;
                A11yHost.Diag("A11yFocus: seed -> " + PathOf(cur));
            }

            // FocusObject 只补空/失效值，不每帧覆盖游戏自己维护的焦点。
            GameObject focus = null;
            try { focus = ui.FocusObject; } catch { }
            if (focus == null || !Contains(items, focus))
            {
                try { ui.FocusObject = cur; } catch (Exception e) { A11yHost.Diag("A11yFocus.FocusObject: " + e.Message); }
            }
        }

        /// <summary>
        /// 处刑按钮（ExecutionButtonScreen）是“按住 → 蓄满 → 松开”的交互。
        /// 直接调用游戏自己的 PressAsync/ReleaseAsync，不合成鼠标事件；玩家仍用 Enter/Space，
        /// 与普通按钮的“按一下”不同，按住阶段会进重读缓冲并提示。
        /// 返回 true 表示当前焦点属于处刑按钮，已由这里处理，不要再走普通 Submit。
        /// </summary>
        private static bool HandleExecution(List<Selectable> items)
        {
            EventSystem es = EventSystem.current;
            GameObject cur = es == null ? null : es.currentSelectedGameObject;
            Selectable sel = cur == null ? null : cur.GetComponent<Selectable>();
            WitchTrials.Views.ExecutionButtonScreen screen =
                sel == null ? null : sel.GetComponentInParent<WitchTrials.Views.ExecutionButtonScreen>();

            if (screen == null)
            {
                ReleaseExecution();
                return false;
            }

            Keyboard kb = Keyboard.current;
            if (kb == null) return true;

            bool down = kb.enterKey.wasPressedThisFrame
                        || kb.numpadEnterKey.wasPressedThisFrame
                        || kb.spaceKey.wasPressedThisFrame;
            bool up = kb.enterKey.wasReleasedThisFrame
                      || kb.numpadEnterKey.wasReleasedThisFrame
                      || kb.spaceKey.wasReleasedThisFrame;

            if (down && !_execPressed && sel != null && sel.IsInteractable())
            {
                _execPressed = true;
                _execFullAnnounced = false;
                _exec = screen;
                try
                {
                    _ = screen.PressAsync();
                    A11yHost.Diag("A11yFocus: execution press -> " + PathOf(cur));
                    Repeat.Say("按住蓄力，蓄满后松开。", false);
                }
                catch (Exception e)
                {
                    _execPressed = false;
                    _exec = null;
                    A11yHost.Diag("A11yFocus.execution press: " + e.Message);
                }
            }

            if (up) ReleaseExecution();

            // 蓄满时游戏会把 _checkIcon 的 alpha 拉起来；只提示一次，不重复朗读。
            if (_execPressed && _exec != null && !_execFullAnnounced
                && _exec._checkIcon != null && _exec._checkIcon.alpha > 0.5f)
            {
                _execFullAnnounced = true;
                A11yHost.Diag("A11yFocus: execution full");
                Repeat.Say("蓄力完成，松开。", false);
            }

            return true;
        }

        private static void ReleaseExecution()
        {
            if (!_execPressed) return;
            _execPressed = false;
            _execFullAnnounced = false;
            WitchTrials.Views.ExecutionButtonScreen screen = _exec;
            _exec = null;
            if (screen == null) return;
            try
            {
                _ = screen.ReleaseAsync();
                A11yHost.Diag("A11yFocus: execution release");
            }
            catch (Exception e)
            {
                A11yHost.Diag("A11yFocus.execution release: " + e.Message);
            }
        }

        /// <summary>Enter/Space 显式提交；游戏自己的 Submit 已触发时让给游戏。</summary>
        private static void HandleActivation(List<Selectable> items)
        {
            Keyboard kb = Keyboard.current;
            if (kb == null) return;

            // 左右键由 SliderOnMovePatch 接管：只改滑条值并吞掉事件，不再移动焦点。
            bool pressed = kb.enterKey.wasPressedThisFrame
                           || kb.numpadEnterKey.wasPressedThisFrame
                           || kb.spaceKey.wasPressedThisFrame;
            if (!pressed) return;

            if (SubmitAlreadyTriggered())
            {
                NotifyWitchBookInteraction();
                return;
            }

            EventSystem es = EventSystem.current;
            GameObject cur = es == null ? null : es.currentSelectedGameObject;
            if (cur == null || !Contains(items, cur)) return;

            Selectable sel = cur.GetComponent<Selectable>();
            if (sel == null || !sel.IsInteractable()) return;

            try
            {
                ExecuteEvents.Execute(cur, null, ExecuteEvents.submitHandler);
                A11yHost.Diag("A11yFocus: submit -> " + PathOf(cur));
                _reannounceFrame = Time.frameCount + 2;
                NotifyWitchBookInteraction();
            }
            catch (Exception e)
            {
                A11yHost.Diag("A11yFocus.submit: " + e.Message);
            }
        }

        /// <summary>魔女手册内提交（选条目/切页签/翻页）后，立刻重扫控件并触发当前页内容播报。</summary>
        private static void NotifyWitchBookInteraction()
        {
            try
            {
                if (_ui != null && _ui.TryCast<WitchBookUi>() != null)
                {
                    RequestScan();
                    ScreenAssist.ForceReannounce();
                }
            }
            catch { }
        }

        private static void TrackSelection()
        {
            if (_items.Count == 0) return;
            EventSystem es = EventSystem.current;
            if (es == null) return;
            GameObject cur = es.currentSelectedGameObject;
            if (cur != null && Contains(_items, cur)) _lastSel = cur;
        }

        private static Slider _lastSlider;
        private static float _lastSliderValue;

        private static void RememberSlider(GameObject go)
        {
            try
            {
                _lastSlider = go == null ? null : go.GetComponent<Slider>();
                _lastSliderValue = _lastSlider == null ? 0f : _lastSlider.value;
            }
            catch { _lastSlider = null; }
        }

        private static void AnnounceSliderChange(GameObject go)
        {
            if (_lastSlider == null || go == null) return;
            Slider s = go.GetComponent<Slider>();
            if (s == null || s != _lastSlider) return;
            if (Mathf.Approximately(s.value, _lastSliderValue)) return;
            _lastSliderValue = s.value;
            Announce(go);
        }

        /// <summary>
        /// 滑条标签常把行尾数值一起抓进来（「文字显示速度，80%」），
        /// Describe 又会补「滑条，8 / 10」，念两遍。只清「，滑条」之前那个重复值。
        /// </summary>
        private static string CleanSliderDuplicate(string desc, Selectable sel)
        {
            if (string.IsNullOrEmpty(desc) || sel == null || sel.GetComponent<Slider>() == null) return desc;
            int idx = desc.IndexOf("，滑条", StringComparison.Ordinal);
            if (idx <= 0) return desc;
            string head = desc.Substring(0, idx);
            head = Regex.Replace(head, @"，\d+%$", "");
            head = Regex.Replace(head, @"，\d+ / \d+$", "");
            return head + desc.Substring(idx);
        }

        private static void Announce(GameObject go)
        {
            if (go == null) return;
            Selectable sel = go.GetComponent<Selectable>();
            if (sel == null) return;

            if (!Contains(_items, go)) return;

            string desc = UiNav.DescribeForFocus(sel);
            // 标签必须来自游戏文本；「未命名按钮，第 N 项」是补丁推断，不进朗读。
            if (string.IsNullOrEmpty(desc) || desc.IndexOf("未命名", StringComparison.Ordinal) >= 0)
            {
                A11yHost.Diag("A11yFocus: 未命名控件，只进日志 -> " + PathOf(go));
                return;
            }
            desc = CleanSliderDuplicate(desc, sel);
            try { Repeat.Say(desc, true); } catch (Exception e) { A11yHost.Diag("A11yFocus.say: " + e.Message); }
        }

        private static bool SubmitAlreadyTriggered()
        {
            try
            {
                EventSystem es = EventSystem.current;
                if (es == null) return false;
                InputSystemUIInputModule module = es.currentInputModule == null
                    ? null
                    : es.currentInputModule.TryCast<InputSystemUIInputModule>();
                if (module == null || module.submit == null || module.submit.action == null) return false;
                return module.submit.action.triggered;
            }
            catch { return false; }
        }

        private static CustomUI FindActiveUi()
        {
            // 优先从当前选中项反查它所属的 CustomUI：这是游戏已经给出的“当前界面”，
            // 不需要扫描全场景。只有选中项为空/失效时才回退到候选扫描。
            try
            {
                EventSystem es = EventSystem.current;
                GameObject cur = es == null ? null : es.currentSelectedGameObject;
                if (cur != null)
                {
                    CustomUI curUi = cur.GetComponentInParent<CustomUI>();
                    if (curUi != null && curUi.isActiveAndEnabled && VisibleByAlpha(curUi))
                    {
                        bool modal = curUi.modalUI || curUi.blockInputWhenVisible;
                        if (modal || IsChoicePanel(curUi)) return curUi;
                    }
                }
            }
            catch { }

            CustomUI[] all = Resources.FindObjectsOfTypeAll<CustomUI>();
            if (all == null) return null;

            CustomUI best = null;
            int bestScore = int.MinValue;
            for (int i = 0; i < all.Length; i++)
            {
                CustomUI ui = all[i];
                if (ui == null || !ui.isActiveAndEnabled) continue;
                if (!VisibleByAlpha(ui)) continue;
                // 只服务会挡住游戏的模态界面（标题/设置/存读档/菜单/画廊）。
                // 剧情 HUD 的 AutoToggle、ControlPanel 的 OpenButton 不是模态，
                // 给它们建焦点会让 Space/Enter 变成开关自动播放，打断剧情推进。
                bool modal = false;
                try { modal = ui.modalUI || ui.blockInputWhenVisible; } catch { }
                // 选项面板不是 modal，但出现时必须让方向键能在选项间移动、Enter 提交；
                // 否则默认关闭数字键后，玩家只能选中游戏种下的第一项（实机 run-choice-nav 取证）。
                if (!modal && !IsChoicePanel(ui)) continue;
                // 对话中 ControlPanel 的 Menu 仍 active（RayBlocker/OpenButton 也在），
                // 但 _isOpened=false；这时不能给它建焦点，否则会抢走剧情推进的焦点并乱播报。
                WitchTrials.Views.ControlPanel cp = ui.GetComponentInParent<WitchTrials.Views.ControlPanel>();
                if (cp != null && !cp._isOpened) continue;

                int score = UiScore(ui);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = ui;
                }
            }
            return best;
        }

        private static bool IsChoicePanel(CustomUI ui)
        {
            try { return ui.TryCast<ChoiceHandlerPanel>() != null; } catch { return false; }
        }

        private static bool VisibleByAlpha(CustomUI ui)
        {
            try
            {
                if (!ui.Visible) return false;
            }
            catch { }

            // CustomUI.Visible 在 alpha=0 时仍可能为 true（标题实测），必须叠加 CanvasGroup。
            CanvasGroup cg = ui.GetComponent<CanvasGroup>();
            if (cg == null) cg = ui.GetComponentInParent<CanvasGroup>();
            if (cg != null && cg.alpha < 0.5f) return false;

            Canvas canvas = ui.GetComponentInParent<Canvas>();
            if (canvas != null && !canvas.enabled) return false;
            return true;
        }

        private static int UiScore(CustomUI ui)
        {
            int score = 0;
            Canvas canvas = ui.GetComponentInParent<Canvas>();
            if (canvas != null) score += canvas.sortingOrder * 100;
            // 同一 sortingOrder 时，层级更靠后的 UI 通常是后打开的面板。
            Transform t = ui.transform;
            score += t.GetSiblingIndex();
            return score;
        }

        private static void Collect(CustomUI ui, List<Selectable> dst)
        {
            dst.Clear();
            // 游戏给的 selectables 与子树里的 Selectable 取并集：
            // 标题的 selectables 是 5 个按钮，画廊的 selectables 只有 3 个翻页键，
            // 真正的画格在子树里；只取一边都会漏控件。
            var seen = new HashSet<int>();
            try
            {
                var list = ui.selectables;
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var sd = list[i];
                        if (sd == null) continue;
                        Selectable s = sd.Selectable;
                        if (IsUsable(s) && seen.Add(s.GetInstanceID())) dst.Add(s);
                    }
                }
            }
            catch (Exception e)
            {
                A11yHost.Diag("A11yFocus.selectables: " + e.Message);
            }

            // 游戏 selectables 的顺序本身就是设计好的阅读顺序（标题：读档→新游戏→鉴赏→设置→退出），
            // 不要再按坐标重排；只把「子树里有、selectables 没列」的控件按视觉顺序补在后面。
            var extra = new List<Selectable>(16);
            Selectable[] children = ui.GetComponentsInChildren<Selectable>(true);
            for (int i = 0; i < children.Length; i++)
            {
                Selectable s = children[i];
                if (IsUsable(s) && seen.Add(s.GetInstanceID())) extra.Add(s);
            }

            KeepActiveOptionsPage(ui, dst);
            KeepActiveOptionsPage(ui, extra);
            for (int i = extra.Count - 1; i >= 0; i--)
            {
                if (dst.Contains(extra[i])) extra.RemoveAt(i);
            }
            extra.Sort(CompareVisual);
            dst.AddRange(extra);
            OrderOptionsTabs(ui, dst);
            FilterAndOrderWitchBook(ui, dst);
            OrderTrailingControls(dst);
        }

        /// <summary>
        /// 魔女手册（WitchBookUi）专用过滤与排序：
        ///   1. 去掉地图浏览态的 MapAreaFocusButton（选点态由 MapChoice 接管）；
        ///   2. 去掉非当前激活页里的隐藏控件（按 WitchBookPageBase._canvas.enabled 判定）；
        ///   3. 顺序固定为：底部条目卡（左→右）→ 翻页按钮 → 当前页动作按钮 → 可见页签 → 关闭按钮（末尾由 OrderTrailingControls 排）。
        /// </summary>
        private static void FilterAndOrderWitchBook(CustomUI ui, List<Selectable> items)
        {
            WitchBookUi book = null;
            try { book = ui.TryCast<WitchBookUi>(); } catch { }
            if (book == null || book._witchBookScreen == null) return;

            WitchBookScreen scr = book._witchBookScreen;
            WitchBookHelper.TryGetActivePage(scr, out WitchTrials.Models.WitchBookCategory _, out WitchBookPageBase activePage);
            Transform activePageT = activePage != null ? activePage.transform : null;

            var cards = new List<Selectable>(16);
            var paging = new List<Selectable>(4);
            var pageActions = new List<Selectable>(8);
            var tabs = new List<Selectable>(6);
            var trailing = new List<Selectable>(2);

            for (int i = 0; i < items.Count; i++)
            {
                Selectable s = items[i];
                if (s == null) continue;

                if (IsTrailingControl(s))
                {
                    trailing.Add(s);
                    continue;
                }

                // 地图地点按钮在浏览态不放进焦点环（选点态由 MapChoice 接管）
                if (s.TryCast<MapAreaFocusButton>() != null || s.GetComponent<MapAreaFocusButton>() != null)
                    continue;

                // 页签（WitchTrialsTabToggle）：只保留 _canvas.enabled 的可见页签
                WitchTrialsTabToggle tab = s.GetComponentInParent<WitchTrialsTabToggle>();
                if (tab != null)
                {
                    if (tab._canvas != null && !tab._canvas.enabled) continue;
                    tabs.Add(s);
                    continue;
                }

                // 底部条目卡片（WitchBookItemButton）
                WitchBookItemButton card = s.GetComponentInParent<WitchBookItemButton>();
                if (card != null)
                {
                    if (card._canvasGroup != null && card._canvasGroup.alpha < 0.05f) continue;
                    cards.Add(s);
                    continue;
                }

                // 分页箭头
                string n = s.gameObject.name ?? "";
                if (n == "ButtonPrev" || n == "ButtonNext")
                {
                    paging.Add(s);
                    continue;
                }

                // 页面内控件：只留当前激活页（activePageT）的控件
                WitchBookPageBase ownerPage = s.GetComponentInParent<WitchBookPageBase>();
                if (ownerPage != null)
                {
                    if (activePageT == null || !s.transform.IsChildOf(activePageT)) continue;
                    pageActions.Add(s);
                    continue;
                }

                pageActions.Add(s);
            }

            cards.Sort(CompareVisual);
            paging.Sort(CompareVisual);
            pageActions.Sort(CompareVisual);

            items.Clear();
            items.AddRange(cards);
            items.AddRange(paging);
            items.AddRange(pageActions);
            items.AddRange(tabs);
            items.AddRange(trailing);
        }

        /// <summary>关闭/退出/返回类按钮统一放到末尾，避免画廊/存档页一打开就落在「关闭」上。</summary>
        private static void OrderTrailingControls(List<Selectable> items)
        {
            var trailing = new List<Selectable>(4);
            for (int i = items.Count - 1; i >= 0; i--)
            {
                if (IsTrailingControl(items[i]))
                {
                    trailing.Insert(0, items[i]);
                    items.RemoveAt(i);
                }
            }
            items.AddRange(trailing);
        }

        private static bool IsTrailingControl(Selectable s)
        {
            string n = s == null ? "" : s.gameObject.name;
            return n.IndexOf("Close", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("Exit", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("Back", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("返回", StringComparison.Ordinal) >= 0
                || n.IndexOf("退出", StringComparison.Ordinal) >= 0
                || n.IndexOf("关闭", StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// 设置页三页（文字/图形/声音）的控件同时在场景里，alpha 也不是 0；
        /// 只保留「当前页 Canvas」里的控件，加上三个页签本身，避免把隐藏页念给玩家。
        /// </summary>
        private static void KeepActiveOptionsPage(CustomUI ui, List<Selectable> items)
        {
            OptionsUi opt = null;
            try { opt = ui.TryCast<OptionsUi>(); } catch { }
            if (opt == null) return;

            var pages = opt._pages;
            if (pages == null || pages.Length == 0) return;

            Canvas active = null;
            var tabs = new List<Selectable>(pages.Length);
            for (int i = 0; i < pages.Length; i++)
            {
                OptionsUi.PageCanvas page = pages[i];
                if (page == null) continue;
                Toggle tab = page._toggle;
                if (tab != null && IsUsable(tab)) tabs.Add(tab);
                if (active == null && tab != null && tab.isOn && page._canvas != null) active = page._canvas;
            }
            if (active == null)
            {
                for (int i = 0; i < pages.Length; i++)
                {
                    OptionsUi.PageCanvas page = pages[i];
                    if (page != null && page._canvas != null && page._canvas.enabled) { active = page._canvas; break; }
                }
            }
            if (active == null) return;

            Transform activeT = active.transform;
            for (int i = items.Count - 1; i >= 0; i--)
            {
                Selectable s = items[i];
                if (s == null) { items.RemoveAt(i); continue; }
                // Frame 是窗口拖拽边框，不是可操作设置项。
                if (s.gameObject.name == "Frame") { items.RemoveAt(i); continue; }
                if (tabs.Contains(s)) continue;
                // 关闭/返回在 Page_Message 之外，不能跟隐藏页一起被过滤掉。
                if (IsTrailingControl(s)) continue;
                if (!s.transform.IsChildOf(activeT)) items.RemoveAt(i);
            }
        }

        /// <summary>页签统一放到设置项之后，避免从最后一项继续下移时先跳页签。</summary>
        private static void OrderOptionsTabs(CustomUI ui, List<Selectable> items)
        {
            OptionsUi opt = null;
            try { opt = ui.TryCast<OptionsUi>(); } catch { }
            if (opt == null || opt._pages == null) return;

            var tabs = new List<Selectable>(opt._pages.Length);
            for (int i = 0; i < opt._pages.Length; i++)
            {
                OptionsUi.PageCanvas page = opt._pages[i];
                if (page != null && page._toggle != null && items.Contains(page._toggle)) tabs.Add(page._toggle);
            }
            if (tabs.Count == 0) return;

            for (int i = 0; i < tabs.Count; i++) items.Remove(tabs[i]);
            items.AddRange(tabs);
        }

        private static bool IsUsable(Selectable s)
        {
            if (s == null || !s.isActiveAndEnabled || !s.gameObject.activeInHierarchy) return false;
            string name = s.gameObject.name;
            // 对话推进/菜单遮罩不是可操作项。
            if (name == "RayBlocker" || name == "OpenButton") return false;
            try { if (!s.IsInteractable()) return false; } catch { }
            if (!AlphaVisible(s.transform)) return false;
            return true;
        }

        private static bool AlphaVisible(Transform t)
        {
            for (Transform cur = t; cur != null; cur = cur.parent)
            {
                CanvasGroup cg = cur.GetComponent<CanvasGroup>();
                if (cg != null && cg.alpha < 0.05f) return false;

                // 设置页的三页各自挂一个 Canvas；非当前页的 Canvas.enabled=false，
                // 但子树里的控件 activeInHierarchy 仍为 true。只查 CanvasGroup 会把
                // 隐藏页的 15 个控件一起收进来（实测 22 项），这里必须连 Canvas 一起看。
                Canvas c = cur.GetComponent<Canvas>();
                if (c != null && !c.enabled) return false;
            }
            return true;
        }

        private static int CompareVisual(Selectable a, Selectable b)
        {
            Vector2 pa = ScreenPos(a), pb = ScreenPos(b);
            // 同一行按从左到右；不同行按从上到下（UI 的 y 轴向上）。
            if (Mathf.Abs(pa.y - pb.y) > 8f) return pb.y.CompareTo(pa.y);
            return pa.x.CompareTo(pb.x);
        }

        private static Vector2 ScreenPos(Selectable s)
        {
            RectTransform rt = s.transform.TryCast<RectTransform>();
            if (rt == null) return Vector2.zero;
            // 本作 UI 是 ScreenSpaceCamera，不是 Overlay；传 null 会得到世界坐标而非屏幕像素，
            // 之前选项页顺序错乱就是这里把 2,2 当成了屏幕坐标。
            Camera cam = null;
            Canvas canvas = s.GetComponentInParent<Canvas>();
            if (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay) cam = canvas.worldCamera;
            return RectTransformUtility.WorldToScreenPoint(cam, rt.position);
        }

        private static void ApplyNavigation(List<Selectable> items)
        {
            int n = items.Count;
            for (int i = 0; i < n; i++)
            {
                Selectable s = items[i];
                Navigation nav = s.navigation;
                nav.mode = Navigation.Mode.Explicit;
                nav.selectOnUp = n > 1 ? items[(i - 1 + n) % n] : null;
                nav.selectOnDown = n > 1 ? items[(i + 1) % n] : null;
                // 左右只给 Slider 自己用；普通控件的左右不移动，避免和「左右调滑条」冲突。
                nav.selectOnLeft = null;
                nav.selectOnRight = null;
                s.navigation = nav;
            }
        }

        internal static void AnnounceSlider(Slider s)
        {
            if (s == null) return;
            string desc = "";
            try { desc = UiNav.DescribeForFocus(s); } catch { }
            if (string.IsNullOrEmpty(desc)) desc = s.gameObject.name;
            desc = CleanSliderDuplicate(desc, s);
            _lastSlider = s;
            _lastSliderValue = s.value;
            try { Repeat.Say(desc, true); } catch (Exception e) { A11yHost.Diag("A11yFocus.slider.say: " + e.Message); }
        }

        private static bool Contains(List<Selectable> items, GameObject go)        {
            if (go == null) return false;
            for (int i = 0; i < items.Count; i++)
                if (items[i] != null && items[i].gameObject == go) return true;
            return false;
        }

        private static string Signature(List<Selectable> items)
        {
            StringBuilder sb = new StringBuilder(items.Count * 32);
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] == null) continue;
                sb.Append(items[i].GetInstanceID()).Append(':').Append(i).Append(';');
            }
            return sb.ToString();
        }

        private static string Describe(List<Selectable> items)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < items.Count && i < 12; i++)
            {
                if (i > 0) sb.Append(", ");
                Vector2 p = ScreenPos(items[i]);
                sb.Append(i).Append('=').Append(Label(items[i]))
                  .Append('@').Append((int)p.x).Append(',').Append((int)p.y);
            }
            return sb.ToString();
        }

        private static string Label(Selectable s)
        {
            if (s == null) return "<null>";
            string name = s.gameObject.name;
            string text = "";
            try
            {
                Text t = s.GetComponentInChildren<Text>(true);
                if (t != null && !string.IsNullOrEmpty(t.text)) text = t.text;
            }
            catch { }
            return string.IsNullOrEmpty(text) ? name : name + "(" + text + ")";
        }

        private static string PathOf(GameObject go)
        {
            if (go == null) return "<null>";
            var sb = new StringBuilder(go.name);
            Transform t = go.transform.parent;
            int depth = 0;
            while (t != null && depth++ < 6)
            {
                sb.Insert(0, t.name + "/");
                t = t.parent;
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// 左右键落在滑条上时，游戏原生的 Slider.OnMove 会既改值又把焦点移走。
    /// 这里只保留「改值」：吞掉 OnMove 的 base 逻辑，把左右键锁在滑条上。
    /// 这是对游戏自己输入处理函数的补丁（B 路线），不是合成输入、也不新增模式。
    /// </summary>
    [HarmonyPatch(typeof(Slider), nameof(Slider.OnMove))]
    internal static class SliderOnMovePatch
    {
        private static bool Prefix(Slider __instance, AxisEventData eventData)
        {
            if (__instance == null || eventData == null) return true;
            if (eventData.moveDir != MoveDirection.Left && eventData.moveDir != MoveDirection.Right)
                return true;

            // 游戏模块在 OnMove 之外还会直接 SetSelectedGameObject；锁两帧，
            // 让左右键只落在滑条上（上下键不受影响）。
            A11yFocus.LockedSlider = __instance.gameObject;
            A11yFocus.LockUntilFrame = Time.frameCount + 2;

            float step = __instance.stepSize;
            if (step <= 0f) step = (__instance.maxValue - __instance.minValue) / 20f;
            if (__instance.wholeNumbers) step = Mathf.Max(1f, Mathf.Round(step));

            float old = __instance.value;
            float next = old + (eventData.moveDir == MoveDirection.Right ? step : -step);
            __instance.value = Mathf.Clamp(next, __instance.minValue, __instance.maxValue);
            A11yFocus.AnnounceSlider(__instance);
            return false;
        }
    }

    /// <summary>左右键调整滑条期间，拒绝 EventSystem 把焦点移出该滑条。</summary>
    [HarmonyPatch(typeof(EventSystem), "SetSelectedGameObject", new Type[] { typeof(GameObject) })]
    internal static class EventSystemSelectOnePatch
    {
        private static bool Prefix(GameObject selected)
        {
            if (selected != null && EventSystem.current != null &&
                selected != EventSystem.current.currentSelectedGameObject)
                A11yHost.Diag("setsel f=" + Time.frameCount + " -> " + selected.name);
            if (Choices.BlockChoiceRevert(selected)) return false;
            return !A11yFocus.IsFocusLocked(selected);
        }
    }

    [HarmonyPatch(typeof(EventSystem), "SetSelectedGameObject", new Type[] { typeof(GameObject), typeof(BaseEventData) })]
    internal static class EventSystemSelectTwoPatch
    {
        private static bool Prefix(GameObject selected)
        {
            if (selected != null && EventSystem.current != null &&
                selected != EventSystem.current.currentSelectedGameObject)
                A11yHost.Diag("setsel2 f=" + Time.frameCount + " -> " + selected.name);
            if (Choices.BlockChoiceRevert(selected)) return false;
            return !A11yFocus.IsFocusLocked(selected);
        }
    }

    /// <summary>
    /// Naninovel 的 UI 显示/隐藏最终都会经过 CustomUI.HandleVisibilityChanged。
    /// 在这里把扫描提前到“界面真的切换”那一帧，而不是每帧轮询猜界面。
    /// </summary>
    [HarmonyPatch(typeof(CustomUI), "HandleVisibilityChanged")]
    internal static class UiVisibilityChangedPatch
    {
        private static void Postfix(bool visible)
        {
            if (visible) A11yFocus.RequestScan();
        }
    }
}

