using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using WitchTrials.Models;
using WitchTrials.Views;

namespace ManosabaA11y
{
    /// <summary>
    /// 整屏界面辅助：魔女手册（WitchBookUi）与对话记录（LogUI）。
    ///
    /// 修复要点（替换旧版 DeepSeek 生成的错误判据）：
    ///   1. 不再用 <c>Page_Maps.activeInHierarchy</c> 判断是否在地图页（游戏 5 个页面常驻 active，
    ///      仅靠各自 <c>_canvas.enabled</c> 显隐，旧写法导致所有页都被错当成地图页）；
    ///   2. 直接通过 <c>WitchBookHelper</c> 读当前激活页的结构化标题与完整正文（不截断在 260 字），
    ///      并写入 <c>Reader.Remember</c> 让玩家可按 <c>=</c> 重听当前条目；
    ///   3. 地图浏览态按 <c>MapFloor._canvas.enabled</c> 读当前楼层地点，不再永远卡在 1F；
    ///   4. 切页签/换条目/切楼层后通过 <c>ForceReannounce()</c> 立即播报，不再被 1 秒去抖吞掉。
    /// </summary>
    internal static class ScreenAssist
    {
        private const float ScanInterval = 0.35f;
        private const float ScanIntervalIdle = 1.2f;

        private static float _nextScanAt;
        private static bool _foundLastScan;
        private static Transform _active;
        private static string _activeTitle;
        private static string _lastKey;
        private static float _lastAnnounceAt;
        private static bool _forceNext;

        /// <summary>魔女手册的「地图」页当前是否真的在显示。</summary>
        internal static bool MapVisible { get; private set; }

        /// <summary>通知下一次扫描立刻重新检查并播报（切页签 / 选条目 / 切楼层后调用）。</summary>
        internal static void ForceReannounce()
        {
            _forceNext = true;
            _nextScanAt = 0f;
        }

        internal static void Update()
        {
            try
            {
                if (_active != null) HandleCloseKey(_active, _activeTitle);

                if (!_forceNext && Time.unscaledTime < _nextScanAt) return;
                _forceNext = false;
                _nextScanAt = Time.unscaledTime + (_foundLastScan ? ScanInterval : ScanIntervalIdle);

                WitchBookUi bookUi = WitchBookHelper.FindVisibleBookUi();
                if (bookUi != null)
                {
                    _foundLastScan = true;
                    Transform root = bookUi.transform;
                    if (root != _active)
                    {
                        _active = root;
                        _activeTitle = "魔女手册";
                        _lastKey = null;
                    }
                    AnnounceWitchBook(bookUi);
                    return;
                }

                // 魔女手册不可见时清理地图选点状态
                MapVisible = false;
                MapChoice.Clear();

                Transform logUi = FindVisibleLogUi();
                _foundLastScan = logUi != null;
                if (logUi == null)
                {
                    _active = null;
                    _activeTitle = null;
                    _lastKey = null;
                    return;
                }

                if (logUi != _active)
                {
                    _active = logUi;
                    _activeTitle = "对话记录";
                    _lastKey = null;
                }
                AnnounceLogUi(logUi);
            }
            catch (Exception e) { A11yHost.Diag("ScreenAssist: " + e.Message); }
        }

        // ------------------------------------------------------------------ 魔女手册播报
        private static void AnnounceWitchBook(WitchBookUi bookUi)
        {
            WitchBookScreen scr = bookUi._witchBookScreen;
            if (scr == null) return;

            if (!WitchBookHelper.TryGetActivePage(scr, out WitchBookCategory category, out WitchBookPageBase page))
                return;

            bool isMap = category == WitchBookCategory.Map || (page != null && page.TryCast<MapPage>() != null);
            MapVisible = isMap;

            if (isMap)
            {
                MapChoice.Observe(page != null ? page.transform : bookUi.transform, bookUi.transform);
                if (MapChoice.HasChoice) return;
            }
            else
            {
                MapChoice.Clear();
            }

            // 证物出示模式下由 Evidence 接管播报，避免抢麦
            if (Evidence.IsChoosing) return;

            string pageTitle = WitchBookHelper.CategoryTitle(category);
            string itemTitle = "";
            string itemBody = "";
            if (page != null) WitchBookHelper.ReadPageContent(page, out itemTitle, out itemBody);

            string key = "book|" + category + "|" + itemTitle + "|" + itemBody;
            if (key == _lastKey) return;
            if (Time.unscaledTime - _lastAnnounceAt < 0.25f) return;
            _lastKey = key;
            _lastAnnounceAt = Time.unscaledTime;

            StringBuilder sb = new StringBuilder();
            sb.Append("魔女手册");
            if (!string.IsNullOrEmpty(pageTitle)) sb.Append("，").Append(pageTitle);
            sb.Append("。");
            if (!string.IsNullOrEmpty(itemTitle))
            {
                sb.Append(itemTitle).Append("。");
            }
            if (!string.IsNullOrEmpty(itemBody))
            {
                sb.Append(itemBody);
                if (!itemBody.EndsWith("。", StringComparison.Ordinal) && !itemBody.EndsWith("！", StringComparison.Ordinal) && !itemBody.EndsWith("？", StringComparison.Ordinal))
                    sb.Append("。");
            }
            if (isMap)
            {
                sb.Append("按 PageUp 或 PageDown 切换楼层。");
            }

            string line = sb.ToString();
            A11yHost.Diag("ScreenAssist: 播报 " + line);
            Repeat.Say(line, true);
            Reader.Remember(line);
        }

        // ------------------------------------------------------------------ 对话记录播报
        private static Transform FindVisibleLogUi()
        {
            try
            {
                Naninovel.UI.CustomUI[] all = Resources.FindObjectsOfTypeAll<Naninovel.UI.CustomUI>();
                if (all == null) return null;
                for (int i = 0; i < all.Length; i++)
                {
                    Naninovel.UI.CustomUI ui = all[i];
                    if (ui == null || ui.gameObject == null) continue;
                    string bare = (ui.name ?? "").Replace(" (Clone)", "");
                    if (!string.Equals(bare, "LogUI", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!ui.gameObject.scene.IsValid()) continue;
                    if (!UiVis.Visible(ui.transform)) continue;
                    return ui.transform;
                }
            }
            catch (Exception e) { A11yHost.Diag("ScreenAssist.FindLog: " + e.Message); }
            return null;
        }

        private static void AnnounceLogUi(Transform root)
        {
            string body = CollectText(root, 18, 400);
            string key = "log|" + body;
            if (key == _lastKey) return;
            if (Time.unscaledTime - _lastAnnounceAt < 0.5f) return;
            _lastKey = key;
            _lastAnnounceAt = Time.unscaledTime;

            StringBuilder sb = new StringBuilder("对话记录。");
            if (!string.IsNullOrEmpty(body)) sb.Append("内容：").Append(body).Append("。");
            string line = sb.ToString();
            A11yHost.Diag("ScreenAssist: 播报 " + line);
            Repeat.Say(line, true);
            Reader.Remember(line);
        }

        // ------------------------------------------------------------------ Esc 关闭
        internal static bool SimulateEscape()
        {
            if (_active == null) return false;
            if (MapChoice.HasChoice)
            {
                A11yHost.Diag("ScreenAssist: 模拟 Esc 被拦住（正在选择地点）");
                Repeat.Say("请先选择一个地点。");
                return false;
            }
            if (Evidence.IsChoosing)
            {
                A11yHost.Diag("ScreenAssist: 模拟 Esc 被拦住（正在出示证据）");
                Repeat.Say("请先出示证据。");
                return false;
            }
            CloseScreen(_active, _activeTitle);
            return true;
        }

        private static void HandleCloseKey(Transform root, string title)
        {
            bool esc = false;
            try { esc = Plugin.SpecDown("Escape"); } catch { }
            if (!esc) return;

            if (MapChoice.HasChoice)
            {
                Repeat.Say("请先选择一个地点。");
                A11yHost.Diag("ScreenAssist: 地图在等选择，Esc 已忽略");
                return;
            }
            if (Evidence.IsChoosing)
            {
                Repeat.Say("请先出示证据。");
                A11yHost.Diag("ScreenAssist: 证物在等选择，Esc 已忽略");
                return;
            }
            CloseScreen(root, title);
        }

        private static void CloseScreen(Transform root, string title)
        {
            Transform close = FindDescendant(root, "CloseButton", 5);
            if (close == null) close = FindDescendant(root, "Button_Close", 5);
            if (close == null)
            {
                A11yHost.Diag("ScreenAssist: " + title + " 没找到关闭按钮，Esc 忽略");
                return;
            }
            Button b = close.GetComponent<Button>();
            if (b == null) { A11yHost.Diag("ScreenAssist: 关闭按钮不是 Button"); return; }
            try
            {
                b.onClick.Invoke();
                A11yHost.Diag("ScreenAssist: Esc 关闭 " + title + "（path=" + PathOf(close) + "）");
                Repeat.Say("已关闭" + title + "。", true);
                _active = null;
                _lastKey = null;
            }
            catch (Exception e) { A11yHost.Diag("ScreenAssist.Esc: " + e.Message); }
        }

        // ------------------------------------------------------------------ 文本收集（对话记录用）
        private static string CollectText(Transform root, int maxItems, int maxChars)
        {
            try
            {
                TMP_Text[] texts = root.GetComponentsInChildren<TMP_Text>(true);
                if (texts == null) return "";
                StringBuilder sb = new StringBuilder();
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                int items = 0;
                for (int i = 0; i < texts.Length && items < maxItems; i++)
                {
                    TMP_Text tt = texts[i];
                    if (tt == null || !tt.gameObject.activeInHierarchy) continue;
                    if (!UiVis.Visible(tt.transform)) continue;
                    string raw = tt.text;
                    if (string.IsNullOrEmpty(raw)) continue;
                    string s = TextProc.Clean(raw);
                    if (string.IsNullOrEmpty(s) || s.Length < 2) continue;
                    if (UiNav.GameTextIsNoise(s)) continue;
                    if (LooksLikeKey(s)) continue;
                    if (!seen.Add(s)) continue;
                    if (sb.Length + s.Length + 1 > maxChars) break;
                    if (sb.Length > 0) sb.Append("，");
                    sb.Append(s);
                    items++;
                }
                return sb.ToString();
            }
            catch (Exception e) { A11yHost.Diag("ScreenAssist.Text: " + e.Message); return ""; }
        }

        private static bool LooksLikeKey(string s)
        {
            bool hasLetter = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c > 127) return false;
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) hasLetter = true;
            }
            return hasLetter;
        }

        private static Transform FindDescendant(Transform root, string name, int maxDepth)
        {
            try
            {
                Queue<KeyValuePair<Transform, int>> q = new Queue<KeyValuePair<Transform, int>>();
                q.Enqueue(new KeyValuePair<Transform, int>(root, 0));
                while (q.Count > 0)
                {
                    KeyValuePair<Transform, int> kv = q.Dequeue();
                    Transform t = kv.Key;
                    if (t == null) continue;
                    if (t != root && string.Equals(t.name, name, StringComparison.OrdinalIgnoreCase)) return t;
                    if (kv.Value >= maxDepth) continue;
                    for (int i = 0; i < t.childCount; i++) q.Enqueue(new KeyValuePair<Transform, int>(t.GetChild(i), kv.Value + 1));
                }
            }
            catch { }
            return null;
        }

        private static string PathOf(Transform t)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                int guard = 0;
                while (t != null && guard++ < 8)
                {
                    if (sb.Length > 0) sb.Insert(0, "/");
                    sb.Insert(0, t.name);
                    t = t.parent;
                }
                return sb.ToString();
            }
            catch { return "?"; }
        }
    }
}
