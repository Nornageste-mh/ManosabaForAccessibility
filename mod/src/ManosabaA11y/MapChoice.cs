using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ManosabaA11y
{
    /// <summary>
    /// 魔女手册「地图」页的**地点选择**（探索/移动时出现）与**浏览态楼层切换**。
    ///
    /// 选点态（@choiceMapArea）：
    ///   · 优先直接读取 <c>MapPage._displayableAreas</c>（保证点击的是 <c>OnChoiceMapAreaAsync</c> 正在 await 的同一个实例）；
    ///   · 用上下方向键在**全部**可前往地点间无缝移动（不再被 9 项分页截断），Home/End 跳首末，Enter/Space 确认；
    ///   · 兼容旧数字键 1–9（默认关闭）。
    ///
    /// 浏览态（普通打开魔女手册看地图）：
    ///   · 允许 PageUp / PageDown 切换楼层，并立即触发 ScreenAssist 播报新楼层地点。
    /// </summary>
    internal static class MapChoice
    {
        private const float ScanInterval = 0.4f;
        private const int PageSize = 9;

        private sealed class Entry
        {
            public WitchTrials.Views.MapArea Area;
            public string Name;
            public string Floor;
            public Button Button;
        }

        private static readonly List<Entry> _entries = new List<Entry>();
        private static float _nextScanAt;
        private static string _announcedKey = "";
        private static Transform _scope;
        private static Transform _root;
        private static WitchTrials.Views.MapPage _page;
        private static Transform _visibleFloor;
        private static bool _choiceMode;
        private static HashSet<string> _allowedKinds;

        /// <summary>当前焦点下标（0 基，覆盖全部 _entries，不再截断在 9 项页内）。</summary>
        private static int _focus;
        /// <summary>仅给旧数字键 1-9（默认关闭）使用的页号。</summary>
        private static int _hotkeyPage;
        private static int _lastKeyFrame = -1;

        // 测试钩子 / 诊断状态
        private static bool _testDone;
        private static int _floorSwitchCount;
        private static float _floorTestAt;
        private static float _choiceDiagAt;
        private static float _lastActivateAt = -10f;
        private static bool _kindTestDone;

        internal static bool ChoiceMode
        {
            get { try { return _choiceMode; } catch { return false; } }
        }

        /// <summary>地图选点正在接管方向键/回车；A11yFocus 此时不干预。</summary>
        internal static bool IsChoosing
        {
            get { try { return _choiceMode && _entries.Count > 0; } catch { return false; } }
        }

        /// <summary>地图页当前是否真的有可点地点（供 ScreenAssist 决定 Esc 能不能关手册）。</summary>
        internal static bool HasChoice
        {
            get { try { return _choiceMode && _entries.Count > 0; } catch { return false; } }
        }

        internal static int ChoiceCount
        {
            get { try { return _entries.Count; } catch { return 0; } }
        }

        internal static void TestPickKind(string kind)
        {
            if (_kindTestDone || _scope == null || string.IsNullOrEmpty(kind)) return;
            try
            {
                WitchTrials.Views.MapArea[] areas = _scope.GetComponentsInChildren<WitchTrials.Views.MapArea>(true);
                if (areas == null) return;
                for (int i = 0; i < areas.Length; i++)
                {
                    WitchTrials.Views.MapArea a = areas[i];
                    if (a == null || a._areaKind.ToString() != kind) continue;
                    _kindTestDone = true;
                    A11yHost.Diag("MAPCHOICE 测试：按 kind 点击 " + kind);
                    _choiceDiagAt = Time.unscaledTime + 2f;
                    Repeat.Say(SafeKind(a));
                    ClickArea(a);
                    return;
                }
            }
            catch (Exception e) { A11yHost.Diag("MapChoice.TestPickKind: " + e.Message); }
        }

        /// <summary>每帧调用：处理选点方向键/回车，以及地图浏览态的 PageUp/PageDown 切楼层。</summary>
        internal static void Tick()
        {
            try
            {
                if (_choiceDiagAt > 0f && Time.unscaledTime >= _choiceDiagAt)
                {
                    _choiceDiagAt = 0f;
                    DumpChosenVariables();
                }

                // 地图浏览态（非选点）：支持 PageUp / PageDown 切换楼层
                if (!_choiceMode)
                {
                    if (ScreenAssist.MapVisible && _root != null && FocusGate.CanReadChoiceKeys())
                    {
                        if (PressedPageDown()) { SwitchFloor(1); return; }
                        if (PressedPageUp())   { SwitchFloor(-1); return; }
                    }
                    return;
                }

                if (_entries.Count == 0) return;

                if (_focus >= _entries.Count) _focus = _entries.Count - 1;
                if (_focus < 0) _focus = 0;

                if (FocusGate.CanReadChoiceKeys() && _lastKeyFrame != Time.frameCount)
                {
                    if (PressedUp())
                    {
                        _lastKeyFrame = Time.frameCount;
                        _focus = (_focus - 1 + _entries.Count) % _entries.Count;
                        AnnounceFocus();
                        return;
                    }
                    if (PressedDown())
                    {
                        _lastKeyFrame = Time.frameCount;
                        _focus = (_focus + 1) % _entries.Count;
                        AnnounceFocus();
                        return;
                    }
                    if (PressedHome())
                    {
                        _lastKeyFrame = Time.frameCount;
                        _focus = 0;
                        AnnounceFocus();
                        return;
                    }
                    if (PressedEnd())
                    {
                        _lastKeyFrame = Time.frameCount;
                        _focus = _entries.Count - 1;
                        AnnounceFocus();
                        return;
                    }
                    if (PressedSubmit())
                    {
                        _lastKeyFrame = Time.frameCount;
                        Activate(_focus + 1);
                        return;
                    }
                }

                // 旧数字键兼容路径（默认关闭）
                if (HotkeysEnabled() && FocusGate.CanReadChoiceKeys())
                {
                    int firstOnPage = _hotkeyPage * PageSize;
                    for (int i = 1; i <= PageSize && firstOnPage + i <= _entries.Count; i++)
                    {
                        if (KeyEdge.Pressed(KeyCode.Alpha0 + i) || KeyEdge.Pressed(KeyCode.Keypad0 + i))
                        {
                            Activate(firstOnPage + i);
                            return;
                        }
                    }
                    if (_entries.Count > PageSize)
                    {
                        if (PressedPageDown()) { TurnHotkeyPage(1); return; }
                        if (PressedPageUp())   { TurnHotkeyPage(-1); return; }
                    }
                }

                // 测试钩子
                if (Plugin.TestMapFloorCount > 0 && _floorSwitchCount < Plugin.TestMapFloorCount)
                {
                    if (_floorTestAt <= 0f && _announcedKey.Length > 0) { _floorTestAt = Time.unscaledTime + 2f; return; }
                    if (Time.unscaledTime >= _floorTestAt)
                    {
                        _floorSwitchCount++;
                        SwitchFloor(1);
                        _floorTestAt = Time.unscaledTime + 4f;
                    }
                    return;
                }

                if (Plugin.TestMapChoiceOnce && !_testDone && _announcedKey.Length > 0)
                {
                    _testDone = true;
                    int pick = Plugin.TestMapChoicePick;
                    if (pick < 1 || pick > _entries.Count) pick = 1;
                    A11yHost.Diag("MAPCHOICE 测试钩子：自动选择第 " + pick + " 个地点");
                    Activate(pick);
                    return;
                }

                if (!string.IsNullOrEmpty(Plugin.TestMapPickKind) && !_kindTestDone)
                {
                    TestPickKind(Plugin.TestMapPickKind);
                    return;
                }
            }
            catch (Exception e) { A11yHost.Diag("MapChoice.Tick: " + e.Message); }
        }

        /// <summary>地图页可见时定期调用：重扫可点地点并播报。</summary>
        internal static void Observe(Transform scope, Transform root)
        {
            _scope = scope;
            _root = root;
            if (Time.unscaledTime < _nextScanAt) return;
            _nextScanAt = Time.unscaledTime + ScanInterval;
            try
            {
                Refresh(scope);
                if (_choiceMode) Announce();
            }
            catch (Exception e) { A11yHost.Diag("MapChoice.Observe: " + e.Message); }
        }

        /// <summary>离开地图页 / 手册关闭时调用。</summary>
        internal static void Clear()
        {
            _entries.Clear();
            _announcedKey = "";
            _focus = 0;
            _hotkeyPage = 0;
            _scope = null;
            _root = null;
            _page = null;
            _visibleFloor = null;
            _testDone = false;
            _floorSwitchCount = 0;
            _kindTestDone = false;
            _floorTestAt = 0f;
            _choiceMode = false;
            _allowedKinds = null;
            _nextScanAt = 0f;
        }

        // ------------------------------------------------------------------ 扫描
        private static void Refresh(Transform scope)
        {
            _entries.Clear();
            _choiceMode = false;
            _allowedKinds = null;
            _visibleFloor = null;
            if (scope == null) return;

            WitchTrials.Views.MapPage page = null;
            try
            {
                page = scope.GetComponent<WitchTrials.Views.MapPage>();
                if (page == null) page = scope.GetComponentInChildren<WitchTrials.Views.MapPage>(true);
            }
            catch (Exception e) { if (DiagOn()) A11yHost.Diag("MAPCHOICE 取 MapPage 失败: " + e.Message); }
            _page = page;

            // 当前可见楼层（严格看 MapFloor._canvas.enabled）
            WitchTrials.Views.MapFloor activeFloor = WitchBookHelper.GetActiveMapFloor(page);
            if (activeFloor != null) _visibleFloor = activeFloor.transform;

            // 判断是否处于选点模式：优先查 MapPage._restrictionAreas 与 WitchBookScreen.RestrictionAreas
            if (page != null)
            {
                _allowedKinds = WitchBookHelper.GetRestrictionAreaKinds(page._restrictionAreas);
            }
            if ((_allowedKinds == null || _allowedKinds.Count == 0) && _root != null)
            {
                try
                {
                    WitchTrials.Views.WitchBookUi ui = _root.GetComponent<WitchTrials.Views.WitchBookUi>();
                    if (ui == null) ui = _root.GetComponentInChildren<WitchTrials.Views.WitchBookUi>(true);
                    if (ui != null && ui._witchBookScreen != null)
                        _allowedKinds = WitchBookHelper.GetRestrictionAreaKinds(ui._witchBookScreen.RestrictionAreas);
                }
                catch { }
            }

            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<WitchTrials.Views.MapArea> dispArr = null;
            if (page != null)
            {
                try { dispArr = page._displayableAreas; } catch { }
            }

            bool hasAllowed = _allowedKinds != null && _allowedKinds.Count > 0;
            bool hasDisp = dispArr != null && dispArr.Length > 0;
            _choiceMode = hasAllowed || hasDisp;

            if (!_choiceMode) return;

            var seenKinds = new HashSet<string>(StringComparer.Ordinal);
            StringBuilder diag = DiagOn() ? new StringBuilder("MAPCHOICE 扫描 disp=" + (hasDisp ? dispArr.Length : 0)
                                                              + " allowed=" + (hasAllowed ? _allowedKinds.Count : 0)
                                                              + " 可见楼层=" + (_visibleFloor == null ? "?" : _visibleFloor.name)) : null;

            // 1) 最权威：直接遍历 MapPage._displayableAreas —— 保证点中的是游戏 OnChoiceMapAreaAsync 正在 await 的实例！
            if (hasDisp)
            {
                for (int i = 0; i < dispArr.Length; i++)
                {
                    TryAddArea(dispArr[i], hasAllowed, seenKinds, diag);
                }
            }

            // 2) 若 _displayableAreas 没覆盖完允许名单（或为空），从场景子树补齐
            if (!hasDisp || (hasAllowed && seenKinds.Count < _allowedKinds.Count))
            {
                WitchTrials.Views.MapArea[] areas = scope.GetComponentsInChildren<WitchTrials.Views.MapArea>(true);
                if (areas != null)
                {
                    // 先扫当前可见楼层，再扫其它非 Blueprint 楼层
                    for (int pass = 0; pass < 2; pass++)
                    {
                        for (int i = 0; i < areas.Length; i++)
                        {
                            WitchTrials.Views.MapArea a = areas[i];
                            if (a == null) continue;
                            bool onFloor = _visibleFloor != null && IsUnder(a.transform, _visibleFloor);
                            if (pass == 0 && !onFloor) continue;
                            if (pass == 1 && onFloor) continue;

                            if (!hasAllowed)
                            {
                                // 无允许名单时，只收当前楼层且名牌可见的地点
                                if (!onFloor) continue;
                                float la = LabelAlphaOf(a);
                                if (la <= 0.5f) continue;
                            }
                            TryAddArea(a, hasAllowed, seenKinds, diag);
                        }
                    }
                }
            }

            if (diag != null)
            {
                diag.Append("\n  => 可前往 ").Append(_entries.Count).Append(" 个地点");
                A11yHost.Diag(diag.ToString());
            }
        }

        private static void TryAddArea(
            WitchTrials.Views.MapArea a,
            bool hasAllowed,
            HashSet<string> seenKinds,
            StringBuilder diag)
        {
            if (a == null) return;
            string kind = SafeKind(a);
            if (hasAllowed && !_allowedKinds.Contains(kind)) return;

            WitchTrials.Views.MapAreaFocusButton fb = null;
            try { fb = a._focusButton; } catch { }
            if (fb == null) return;

            string name = NameOf(a);
            if (string.IsNullOrEmpty(name)) return;

            string floor = FloorLabelOf(a.transform);
            if (!seenKinds.Add(kind)) return;

            Entry e = new Entry
            {
                Area = a,
                Name = name,
                Floor = floor,
                Button = fb
            };
            _entries.Add(e);

            if (diag != null)
            {
                diag.Append("\n  [+] ").Append(kind)
                    .Append(" 名=").Append(name)
                    .Append(" 层=").Append(floor)
                    .Append(" 可点=").Append(fb.interactable);
            }
        }

        private static float LabelAlphaOf(WitchTrials.Views.MapArea a)
        {
            try
            {
                if (a._areaLabel != null && a._areaLabel._canvasGroup != null)
                    return a._areaLabel._canvasGroup.alpha;
            }
            catch { }
            return -1f;
        }

        private static string FloorLabelOf(Transform t)
        {
            int guard = 0;
            while (t != null && guard++ < 16)
            {
                WitchTrials.Views.MapFloor f = null;
                try { f = t.GetComponent<WitchTrials.Views.MapFloor>(); } catch { }
                if (f != null) return UiNav.FloorNameOf(f.name);
                t = t.parent;
            }
            return "";
        }

        private static bool IsUnder(Transform t, Transform root)
        {
            if (t == null || root == null) return false;
            int guard = 0;
            while (t != null && guard++ < 64)
            {
                if (t == root) return true;
                t = t.parent;
            }
            return false;
        }

        private static string NameOf(WitchTrials.Views.MapArea a)
        {
            try
            {
                WitchTrials.Views.MapAreaLabel label = a._areaLabel;
                if (label != null && label._label != null)
                {
                    string s = WitchBookHelper.CleanInline(label._label.text);
                    if (!string.IsNullOrEmpty(s) && s.Length >= 2) return s;
                }
            }
            catch { }
            try { return UiNav.AreaNameOf(a._areaKind.ToString()); } catch { return ""; }
        }

        // ------------------------------------------------------------------ 楼层切换（浏览态）
        private static List<WitchTrials.Views.WitchBookItemButton> FloorItems()
        {
            List<WitchTrials.Views.WitchBookItemButton> list = new List<WitchTrials.Views.WitchBookItemButton>();
            if (_root == null) return list;
            try
            {
                WitchTrials.Views.WitchBookItemButton[] all =
                    _root.GetComponentsInChildren<WitchTrials.Views.WitchBookItemButton>(true);
                if (all == null) return list;
                for (int i = 0; i < all.Length; i++)
                {
                    WitchTrials.Views.WitchBookItemButton it = all[i];
                    if (it == null || it._button == null) continue;
                    if (!it.gameObject.activeInHierarchy) continue;
                    if (!UiVis.Visible(it)) continue;
                    list.Add(it);
                }
                list.Sort((a, b) => a.transform.position.x.CompareTo(b.transform.position.x));
            }
            catch (Exception e) { A11yHost.Diag("MapChoice.FloorItems: " + e.Message); }
            return list;
        }

        private static string ItemLabel(WitchTrials.Views.WitchBookItemButton it)
        {
            try { return it._label == null ? "" : WitchBookHelper.CleanInline(it._label.text); }
            catch { return ""; }
        }

        private static void SwitchFloor(int dir)
        {
            try
            {
                List<WitchTrials.Views.WitchBookItemButton> items = FloorItems();
                if (items.Count < 2) { Repeat.Say("这里没有其它楼层。"); return; }

                WitchTrials.Views.MapFloor curFloor = WitchBookHelper.GetActiveMapFloor(_page);
                string cur = curFloor == null ? "" : UiNav.FloorNameOf(curFloor.name);

                int idx = -1;
                for (int i = 0; i < items.Count; i++)
                {
                    string l = ItemLabel(items[i]);
                    if (string.IsNullOrEmpty(l)) continue;
                    if (!string.IsNullOrEmpty(cur) && l.Replace(" ", "").Contains(cur)) { idx = i; break; }
                }
                int next = idx < 0 ? 0 : (idx + dir + items.Count) % items.Count;
                WitchTrials.Views.WitchBookItemButton target = items[next];
                string label = ItemLabel(target);
                if (string.IsNullOrEmpty(label)) { Repeat.Say("这里没有其它楼层。"); return; }

                A11yHost.Diag("MAPCHOICE 切换楼层 " + dir + " -> " + label + "（from " + (idx < 0 ? "?" : idx.ToString()) + "）");
                try { target._button.onClick.Invoke(); }
                catch (Exception e) { A11yHost.Diag("MapChoice.SwitchFloor: " + e.Message); Repeat.Say("切换楼层失败。"); return; }

                _announcedKey = "";
                ScreenAssist.ForceReannounce();
                Repeat.Say("切换到 " + label + "。", true);
            }
            catch (Exception e) { A11yHost.Diag("MapChoice.SwitchFloor: " + e.Message); }
        }

        private static void TurnHotkeyPage(int dir)
        {
            int pages = (_entries.Count + PageSize - 1) / PageSize;
            if (pages <= 1) return;
            _hotkeyPage = (_hotkeyPage + dir + pages) % pages;
            _focus = _hotkeyPage * PageSize;
            _announcedKey = "";
            AnnounceFocus();
        }

        // ------------------------------------------------------------------ 播报
        private static void Announce()
        {
            if (_entries.Count == 0) { _announcedKey = ""; return; }

            StringBuilder key = new StringBuilder();
            for (int i = 0; i < _entries.Count; i++)
                key.Append(_entries[i].Floor).Append('/').Append(_entries[i].Name).Append('|');
            string k = key.ToString();
            if (k == _announcedKey) return;
            _announcedKey = k;

            if (_focus < 0 || _focus >= _entries.Count) _focus = 0;

            bool multiFloor = false;
            for (int i = 1; i < _entries.Count; i++)
                if (_entries[i].Floor != _entries[i - 1].Floor) { multiFloor = true; break; }

            bool useNums = HotkeysEnabled();
            StringBuilder sb = new StringBuilder();
            string curFloor = _visibleFloor == null ? "" : UiNav.FloorNameOf(_visibleFloor.name);
            sb.Append("地图选点，共 ").Append(_entries.Count).Append(" 个地点");
            if (!multiFloor && !string.IsNullOrEmpty(curFloor)) sb.Append("（").Append(curFloor).Append("）");
            sb.Append("：");

            string lastFloor = null;
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                if (multiFloor && e.Floor != lastFloor)
                {
                    if (i > 0) sb.Append("；");
                    if (!string.IsNullOrEmpty(e.Floor)) sb.Append(e.Floor).Append("：");
                    lastFloor = e.Floor;
                }
                else if (i > 0)
                {
                    sb.Append("、");
                }
                if (useNums && i < PageSize) sb.Append(i + 1).Append(" ");
                sb.Append(e.Name);
            }
            sb.Append("。上下方向键选择，回车确认。");

            Entry cur = _entries[_focus];
            sb.Append("当前：").Append(cur.Name);
            if (!string.IsNullOrEmpty(cur.Floor)) sb.Append("，").Append(cur.Floor);
            sb.Append("。").Append(_focus + 1).Append(" / ").Append(_entries.Count);

            string line = sb.ToString();
            A11yHost.Diag("MAPCHOICE 播报 " + _entries.Count + " 个地点 => " + line);
            Repeat.Say(line, true);
            Reader.Remember(line);
        }

        private static void AnnounceFocus()
        {
            if (_focus < 0 || _focus >= _entries.Count) return;
            Entry e = _entries[_focus];
            string line = e.Name;
            if (!string.IsNullOrEmpty(e.Floor)) line += "，" + e.Floor;
            line += "。" + (_focus + 1) + " / " + _entries.Count;
            A11yHost.Diag("MAPCHOICE 焦点 -> " + e.Name + " (" + (_focus + 1) + "/" + _entries.Count + ")");
            Repeat.Say(line, true);
            Reader.Remember(line);
        }

        // ------------------------------------------------------------------ 选择
        private static void Activate(int pick)
        {
            if (pick < 1 || pick > _entries.Count) return;
            if (Time.unscaledTime - _lastActivateAt < 0.8f) return;
            _lastActivateAt = Time.unscaledTime;

            Entry e = _entries[pick - 1];
            if (e == null || e.Button == null || e.Button.gameObject == null)
            {
                Repeat.Say("这个地点已经失效。");
                return;
            }
            A11yHost.Diag("MAPCHOICE 选择 " + pick + " -> " + e.Name + "（kind="
                          + (e.Area == null ? "?" : SafeKind(e.Area)) + "）");
            _choiceDiagAt = Time.unscaledTime + 1.5f;
            try
            {
                Repeat.Say(e.Name);
                bool ok = e.Area != null && ClickArea(e.Area);
                if (!ok && e.Button != null && e.Button.onClick != null)
                {
                    e.Button.onClick.Invoke();
                    ok = true;
                }
                A11yHost.Diag("MAPCHOICE 点击派发 方式=" + (ok ? "游戏事件" : "失败")
                              + " kind=" + (e.Area == null ? "?" : SafeKind(e.Area)));
            }
            catch (Exception ex)
            {
                A11yHost.Diag("MapChoice.Activate: " + ex.Message);
                Repeat.Say("选择失败。");
            }
        }

        private static bool ClickArea(WitchTrials.Views.MapArea a)
        {
            if (a == null) return false;
            WitchTrials.Views.MapAreaFocusButton fb = null;
            try { fb = a._focusButton; } catch { }
            if (fb == null || fb.gameObject == null) return false;

            UnityEngine.EventSystems.EventSystem es = null;
            try { es = UnityEngine.EventSystems.EventSystem.current; } catch { }

            bool dispatched = false;
            if (fb.interactable && es != null)
            {
                try
                {
                    var ped = new UnityEngine.EventSystems.PointerEventData(es);
                    ped.button = UnityEngine.EventSystems.PointerEventData.InputButton.Left;
                    ped.clickCount = 1;
                    dispatched = UnityEngine.EventSystems.ExecuteEvents.Execute(
                        fb.gameObject, ped,
                        UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                }
                catch (Exception e) { A11yHost.Diag("MapChoice.ClickArea 指针事件失败: " + e.Message); }
            }
            if (!dispatched && fb.onClick != null)
            {
                try { fb.onClick.Invoke(); dispatched = true; }
                catch (Exception e) { A11yHost.Diag("MapChoice.ClickArea onClick 失败: " + e.Message); }
            }
            return dispatched;
        }

        // ------------------------------------------------------------------ 按键
        // Keyboard.current 在 Unity 6 InputSystem 下始终可用；不要用 `kb || KeyEdge` 短路：
        // 短路会跳过 KeyEdge 的边沿状态更新，导致长按下一帧触发二次移动（实机 map.select 实测复现）。
        private static bool PressedUp()
        {
            Keyboard kb = Keyboard.current;
            if (kb != null) return kb.upArrowKey.wasPressedThisFrame;
            return KeyEdge.Pressed(KeyCode.UpArrow);
        }

        private static bool PressedDown()
        {
            Keyboard kb = Keyboard.current;
            if (kb != null) return kb.downArrowKey.wasPressedThisFrame;
            return KeyEdge.Pressed(KeyCode.DownArrow);
        }

        private static bool PressedHome()
        {
            Keyboard kb = Keyboard.current;
            if (kb != null) return kb.homeKey.wasPressedThisFrame;
            return KeyEdge.Pressed(KeyCode.Home);
        }

        private static bool PressedEnd()
        {
            Keyboard kb = Keyboard.current;
            if (kb != null) return kb.endKey.wasPressedThisFrame;
            return KeyEdge.Pressed(KeyCode.End);
        }

        private static bool PressedPageUp()
        {
            Keyboard kb = Keyboard.current;
            if (kb != null) return kb.pageUpKey.wasPressedThisFrame;
            return KeyEdge.Pressed(KeyCode.PageUp);
        }

        private static bool PressedPageDown()
        {
            Keyboard kb = Keyboard.current;
            if (kb != null) return kb.pageDownKey.wasPressedThisFrame;
            return KeyEdge.Pressed(KeyCode.PageDown);
        }

        private static bool PressedSubmit()
        {
            Keyboard kb = Keyboard.current;
            if (kb != null)
                return kb.enterKey.wasPressedThisFrame
                    || kb.numpadEnterKey.wasPressedThisFrame
                    || kb.spaceKey.wasPressedThisFrame;
            return KeyEdge.Pressed(KeyCode.Return)
                || KeyEdge.Pressed(KeyCode.KeypadEnter)
                || KeyEdge.Pressed(KeyCode.Space);
        }

        // ------------------------------------------------------------------ 诊断
        private static string SafeKind(WitchTrials.Views.MapArea a)
        {
            try { return a._areaKind.ToString(); } catch { return "?"; }
        }

        private static string VarText(Naninovel.CustomVariableValue v)
        {
            string type = "-";
            try { type = v.Type.ToString(); } catch { }
            try
            {
                if (type == "String") return type + ":" + v.String;
                if (type == "Number") return type + ":" + v.Number.ToString("0.###");
                if (type == "Boolean") return type + ":" + v.Boolean;
            }
            catch (Exception e) { return type + ":err:" + e.Message; }
            return type;
        }

        private static void DumpChosenVariables()
        {
            try
            {
                Naninovel.ICustomVariableManager vars =
                    Naninovel.Engine.GetService<Naninovel.ICustomVariableManager>();
                if (vars == null) { A11yHost.Diag("MAPCHOICE 变量: 没有 ICustomVariableManager"); return; }
                string id = "-";
                string flag = "-";
                try { if (vars.VariableExists("chosenAreaId")) id = VarText(vars.GetVariableValue("chosenAreaId")); }
                catch (Exception e) { id = "err:" + e.Message; }
                try { if (vars.VariableExists("chosenAreaFlag")) flag = VarText(vars.GetVariableValue("chosenAreaFlag")); }
                catch (Exception e) { flag = "err:" + e.Message; }
                A11yHost.Diag("MAPCHOICE 变量: chosenAreaId=[" + id + "] chosenAreaFlag=[" + flag + "]");
                bool failed = string.IsNullOrEmpty(id) || id == "-" || id == "[-]"
                              || id.StartsWith("err:", StringComparison.Ordinal);
                if (failed) Repeat.Say("选择没有生效，请重试。", false);
            }
            catch (Exception e) { A11yHost.Diag("MAPCHOICE 变量: " + e.Message); }
        }

        private static bool DiagOn()
        {
            try { return Plugin.CfgMapDiag || A11yHost.DiagOn || (Plugin.CfgDiagLog != null && Plugin.CfgDiagLog.Value); }
            catch { return false; }
        }

        private static bool HotkeysEnabled()
        {
            try { return Plugin.CfgChoiceHotkeys != null && Plugin.CfgChoiceHotkeys.Value; }
            catch { return false; }
        }
    }
}
