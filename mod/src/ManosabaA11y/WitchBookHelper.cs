using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using GigaCreation.Essentials.Localization;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using WitchTrials.Models;
using WitchTrials.Views;

namespace ManosabaA11y
{
    /// <summary>
    /// 魔女手册（WitchBookUi）与地图（MapPage）的权威状态读取层。
    ///
    /// 为什么必须有这一层：
    ///   1. 游戏里 5 个页面（Clue / Profile / Map / Rule / Note）的 GameObject 常驻 active，
    ///      显隐由各自的 <c>WitchBookPageBase._canvas.enabled</c> 控制；
    ///      旧代码用 <c>Page_Maps.activeInHierarchy</c> 判定，导致打开任意页都被错判成地图页。
    ///   2. 地图楼层（MapFloor）同样靠 <c>MapFloor._canvas.enabled</c> 显隐，
    ///      旧代码用只查 CanvasGroup 的 <c>UiVis.Visible</c>，导致切层后仍停在 1F。
    ///   3. 底部条上的证物/人物卡（WitchBookItemButton）是纯图标，没有 TMP 文字，
    ///      但游戏已经在各页的 <c>_displayableItemMaps</c> 与 <c>_itemButtons</c> 里准备好了
    ///      全部本地化数据，可以直接读出名字，无需逐张模拟点击抓取。
    /// </summary>
    internal static class WitchBookHelper
    {
        private static readonly Regex TagRx = new Regex("<[^<>]{1,120}>", RegexOptions.Compiled);

        /// <summary>返回当前屏幕上可见的 WitchBookUi（否则 null）。</summary>
        internal static WitchBookUi FindVisibleBookUi()
        {
            try
            {
                var uis = Resources.FindObjectsOfTypeAll<WitchBookUi>();
                if (uis == null) return null;
                for (int i = 0; i < uis.Length; i++)
                {
                    WitchBookUi ui = uis[i];
                    if (ui == null || ui.gameObject == null) continue;
                    if (!ui.gameObject.scene.IsValid()) continue;
                    if (!ui.gameObject.activeInHierarchy) continue;
                    if (!IsBookVisible(ui)) continue;
                    return ui;
                }
            }
            catch (Exception e) { A11yHost.Diag("WitchBookHelper.FindVisibleBookUi: " + e.Message); }
            return null;
        }

        /// <summary>返回当前场景里已激活的 WitchBookUi（允许被确认对话框遮罩挡住 blocksRaycasts）。</summary>
        internal static WitchBookUi FindActiveBookUi()
        {
            try
            {
                var uis = Resources.FindObjectsOfTypeAll<WitchBookUi>();
                if (uis == null) return null;
                for (int i = 0; i < uis.Length; i++)
                {
                    WitchBookUi ui = uis[i];
                    if (ui == null || ui.gameObject == null) continue;
                    if (!ui.gameObject.scene.IsValid()) continue;
                    if (!ui.gameObject.activeInHierarchy) continue;
                    try { if (!ui.Visible) continue; } catch { }
                    CanvasGroup cg = ui.GetComponent<CanvasGroup>();
                    if (cg != null && cg.alpha < 0.05f) continue;
                    return ui;
                }
            }
            catch (Exception e) { A11yHost.Diag("WitchBookHelper.FindActiveBookUi: " + e.Message); }
            return null;
        }

        internal static bool IsBookVisible(WitchBookUi ui)
        {
            if (ui == null || !ui.isActiveAndEnabled) return false;
            try { if (!ui.Visible) return false; } catch { }
            CanvasGroup cg = ui.GetComponent<CanvasGroup>();
            if (cg == null) cg = ui.GetComponentInParent<CanvasGroup>();
            if (cg != null && cg.alpha < 0.5f) return false;
            Canvas c = ui.GetComponentInParent<Canvas>();
            if (c != null && !c.enabled) return false;
            return true;
        }

        /// <summary>
        /// 获取魔女手册当前真正显示的那一页。
        /// 优先查 <c>_pageDataMap</c> 里 <c>_page._canvas.enabled == true</c> 的项，
        /// 再退回 <c>screen._currentPage</c>。绝不用 <c>activeInHierarchy</c> 猜。
        /// </summary>
        internal static bool TryGetActivePage(
            WitchBookScreen screen,
            out WitchBookCategory category,
            out WitchBookPageBase page)
        {
            category = WitchBookCategory.Clue;
            page = null;
            if (screen == null) return false;

            try
            {
                var map = screen._pageDataMap;
                if (map != null)
                {
                    // 1) 最权威：哪一页的 Canvas.enabled == true
                    for (int i = 0; i < map.Length; i++)
                    {
                        var entry = map[i];
                        if (entry == null || entry._item == null || entry._item._page == null) continue;
                        WitchBookPageBase p = entry._item._page;
                        if (IsPageCanvasEnabled(p))
                        {
                            category = entry._category;
                            page = p;
                            return true;
                        }
                    }

                    // 2) 兜底：按 screen._currentPage 查找
                    WitchBookCategory cur = screen._currentPage;
                    for (int i = 0; i < map.Length; i++)
                    {
                        var entry = map[i];
                        if (entry == null || entry._item == null || entry._item._page == null) continue;
                        if (entry._category == cur)
                        {
                            category = cur;
                            page = entry._item._page;
                            return true;
                        }
                    }
                }
            }
            catch (Exception e) { A11yHost.Diag("WitchBookHelper.TryGetActivePage: " + e.Message); }
            return false;
        }

        internal static bool IsPageCanvasEnabled(WitchBookPageBase page)
        {
            if (page == null || !page.gameObject.activeInHierarchy) return false;
            try
            {
                if (page._canvas != null) return page._canvas.enabled;
                Canvas c = page.GetComponent<Canvas>();
                if (c != null) return c.enabled;
            }
            catch { }
            return false;
        }

        internal static bool IsMapPageActive(WitchBookScreen screen)
        {
            if (screen == null) return false;
            if (!TryGetActivePage(screen, out WitchBookCategory cat, out WitchBookPageBase page))
                return false;
            if (cat == WitchBookCategory.Map) return true;
            try { return page != null && page.TryCast<MapPage>() != null; } catch { return false; }
        }

        internal static string CategoryTitle(WitchBookCategory cat)
        {
            switch (cat)
            {
                case WitchBookCategory.Clue:    return "线索页";
                case WitchBookCategory.Profile: return "人物页";
                case WitchBookCategory.Map:     return "地图页";
                case WitchBookCategory.Rule:    return "规定页";
                case WitchBookCategory.Note:    return "记录页";
                default:                        return "";
            }
        }

        /// <summary>判断手册是否处于「出示证据」模式（不再硬编码 Page_Clues.activeInHierarchy）。</summary>
        internal static bool IsEvidenceMode(WitchBookUi ui)
        {
            if (ui == null || ui.gameObject == null || !ui.gameObject.activeInHierarchy) return false;
            try
            {
                WitchBookScreen scr = ui._witchBookScreen;
                if (scr == null) return false;

                int areaN = CountMapAreas(scr.RestrictionAreas);
                if (areaN > 0) return false;

                int catN = CountCategories(scr.RestrictionCategories);
                if (catN <= 0) return false;

                // 限制类别里只有 Map 时不是出示证据
                if (IsMapPageActive(scr)) return false;

                return true;
            }
            catch { return false; }
        }

        internal static int CountCategories(Il2CppSystem.Collections.Generic.IReadOnlyList<WitchBookCategory> cats)
        {
            if (cats == null) return 0;
            try
            {
                var lst = cats.TryCast<Il2CppSystem.Collections.Generic.List<WitchBookCategory>>();
                if (lst != null) return lst.Count;
                var arr = cats.TryCast<Il2CppStructArray<WitchBookCategory>>();
                if (arr != null) return arr.Length;
            }
            catch { }
            return 0;
        }

        internal static int CountMapAreas(Il2CppSystem.Collections.Generic.IReadOnlyCollection<MapAreaKind> areas)
        {
            if (areas == null) return 0;
            try
            {
                var lst = areas.TryCast<Il2CppSystem.Collections.Generic.List<MapAreaKind>>();
                if (lst != null) return lst.Count;
                var arr = areas.TryCast<Il2CppStructArray<MapAreaKind>>();
                if (arr != null) return arr.Length;
            }
            catch { }
            return 0;
        }

        internal static HashSet<string> GetRestrictionAreaKinds(Il2CppSystem.Collections.Generic.IReadOnlyCollection<MapAreaKind> areas)
        {
            if (areas == null) return null;
            try
            {
                var lst = areas.TryCast<Il2CppSystem.Collections.Generic.List<MapAreaKind>>();
                if (lst != null && lst.Count > 0)
                {
                    var set = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < lst.Count; i++) set.Add(lst[i].ToString());
                    return set;
                }
                var arr = areas.TryCast<Il2CppStructArray<MapAreaKind>>();
                if (arr != null && arr.Length > 0)
                {
                    var set = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < arr.Length; i++) set.Add(arr[i].ToString());
                    return set;
                }
            }
            catch { }
            return null;
        }

        // ====================================================================
        // 地图：当前楼层 & 浏览态地点列表
        // ====================================================================

        internal static MapFloor GetActiveMapFloor(MapPage mapPage)
        {
            if (mapPage == null) return null;
            try
            {
                var floors = mapPage._floors;
                if (floors != null && floors.Length > 0)
                {
                    for (int i = 0; i < floors.Length; i++)
                    {
                        MapFloor f = floors[i];
                        if (f != null && f._canvas != null && f._canvas.enabled) return f;
                    }
                }
                MapFloor[] all = mapPage.GetComponentsInChildren<MapFloor>(true);
                if (all != null)
                {
                    for (int i = 0; i < all.Length; i++)
                    {
                        MapFloor f = all[i];
                        if (f != null && f._canvas != null && f._canvas.enabled) return f;
                    }
                }
            }
            catch (Exception e) { A11yHost.Diag("WitchBookHelper.GetActiveMapFloor: " + e.Message); }
            return null;
        }

        /// <summary>地图浏览态下当前楼层的可见地点清单。</summary>
        internal static string GetBrowseMapAreasText(MapPage mapPage)
        {
            if (mapPage == null) return "";
            try
            {
                MapFloor floor = GetActiveMapFloor(mapPage);
                if (floor == null) return "";

                string floorName = UiNav.FloorNameOf(floor.name);
                MapArea[] areas = null;
                try { areas = floor._mapAreas; } catch { }
                if (areas == null || areas.Length == 0)
                    areas = floor.GetComponentsInChildren<MapArea>(true);
                if (areas == null || areas.Length == 0)
                    return string.IsNullOrEmpty(floorName) ? "" : floorName;

                // 优先收当前楼层名牌可见（alpha > 0.5）的地点；若全部 alpha <= 0.5（未悬停/不同动画态），再退回全部有字名牌
                var visibleNames = new List<string>(16);
                var fallbackNames = new List<string>(16);
                var seenVis = new HashSet<string>(StringComparer.Ordinal);
                var seenAll = new HashSet<string>(StringComparer.Ordinal);

                for (int i = 0; i < areas.Length; i++)
                {
                    MapArea a = areas[i];
                    if (a == null || !a.gameObject.activeInHierarchy) continue;
                    MapAreaLabel ml = null;
                    try { ml = a._areaLabel; } catch { }
                    if (ml == null || ml._label == null) continue;
                    string s = CleanInline(ml._label.text);
                    if (string.IsNullOrEmpty(s) || s.Length < 2) continue;

                    if (seenAll.Add(s)) fallbackNames.Add(s);

                    float alpha = 1f;
                    try { if (ml._canvasGroup != null) alpha = ml._canvasGroup.alpha; } catch { }
                    if (alpha > 0.5f && seenVis.Add(s)) visibleNames.Add(s);
                }

                var use = visibleNames.Count > 0 ? visibleNames : fallbackNames;
                if (use.Count == 0) return string.IsNullOrEmpty(floorName) ? "" : floorName;

                string joined = string.Join("、", use);
                return string.IsNullOrEmpty(floorName) ? joined : (floorName + "：" + joined);
            }
            catch (Exception e)
            {
                A11yHost.Diag("WitchBookHelper.GetBrowseMapAreasText: " + e.Message);
                return "";
            }
        }

        // ====================================================================
        // 各页面结构化内容读取（无 260 字截断、无跨页串台）
        // ====================================================================

        internal static bool ReadPageContent(WitchBookPageBase page, out string title, out string body)
        {
            title = "";
            body = "";
            if (page == null) return false;

            try
            {
                CluePage clue = page.TryCast<CluePage>();
                if (clue != null)
                {
                    title = ReadTmp(clue._subjectLabel != null ? clue._subjectLabel._label : null);
                    body = ReadTmp(clue._descriptionLabel);
                    return !string.IsNullOrEmpty(title) || !string.IsNullOrEmpty(body);
                }

                ProfilePage profile = page.TryCast<ProfilePage>();
                if (profile != null)
                {
                    title = ReadTmp(profile._authorLabel);
                    body = ReadTmp(profile._descriptionLabel);
                    return !string.IsNullOrEmpty(title) || !string.IsNullOrEmpty(body);
                }

                NotePage note = page.TryCast<NotePage>();
                if (note != null)
                {
                    title = ReadTmp(note._titleLabel);
                    body = ReadTmp(note._descriptionLabel);
                    return !string.IsNullOrEmpty(title) || !string.IsNullOrEmpty(body);
                }

                RulePage rule = page.TryCast<RulePage>();
                if (rule != null)
                {
                    string num = ReadTmp(rule._titleNumLabel);
                    string sub = ReadTmp(rule._subtitleLabel);
                    title = string.IsNullOrEmpty(num) ? sub
                        : (string.IsNullOrEmpty(sub) ? num : (num + " " + sub));
                    body = ReadTmp(rule._descriptionLabel);
                    return !string.IsNullOrEmpty(title) || !string.IsNullOrEmpty(body);
                }

                MapPage map = page.TryCast<MapPage>();
                if (map != null)
                {
                    body = GetBrowseMapAreasText(map);
                    return !string.IsNullOrEmpty(body);
                }
            }
            catch (Exception e) { A11yHost.Diag("WitchBookHelper.ReadPageContent: " + e.Message); }
            return false;
        }

        // ====================================================================
        // 底部条卡片（WitchBookItemButton）真实本地化名称
        // ====================================================================

        /// <summary>
        /// 获取魔女手册底部条目卡片的真实名称。
        /// 地图/规定/记录卡有自己的 <c>_label</c>；线索/人物卡是纯图标，直接从当前页的
        /// <c>_itemButtons</c> + <c>_displayableItemMaps</c> 读取本地化名称，零延迟、不点卡。
        /// </summary>
        internal static string GetItemButtonLabel(WitchBookItemButton btn, WitchBookUi bookUi)
        {
            if (btn == null) return "";
            try
            {
                // 1) 卡片自带文字（如 1F / 2F / 地下1F / 规定编号 / 记录标题）
                if (btn._label != null && !string.IsNullOrEmpty(btn._label.text))
                {
                    string direct = CleanInline(btn._label.text);
                    if (!string.IsNullOrEmpty(direct)) return direct;
                }

                // 2) 从所属 WitchBookScreen 当前页的数据表按按钮位置反查
                if (bookUi == null) bookUi = btn.GetComponentInParent<WitchBookUi>();
                WitchBookScreen scr = bookUi != null ? bookUi._witchBookScreen : null;
                if (scr == null) return "";

                if (!TryGetActivePage(scr, out WitchBookCategory _, out WitchBookPageBase page) || page == null)
                    return "";

                CluePage clue = page.TryCast<CluePage>();
                if (clue != null) return LookupClueLabel(clue, btn);

                ProfilePage profile = page.TryCast<ProfilePage>();
                if (profile != null) return LookupProfileLabel(profile, btn);

                NotePage note = page.TryCast<NotePage>();
                if (note != null) return LookupNoteLabel(note, btn);

                RulePage rule = page.TryCast<RulePage>();
                if (rule != null) return LookupRuleLabel(rule, btn);

                MapPage map = page.TryCast<MapPage>();
                if (map != null) return LookupMapLabel(map, btn);
            }
            catch (Exception e) { A11yHost.Diag("WitchBookHelper.GetItemButtonLabel: " + e.Message); }
            return "";
        }

        private static int FindButtonIndex(
            Il2CppSystem.Collections.Generic.List<WitchBookItemButton> list,
            WitchBookItemButton target)
        {
            if (list == null || target == null) return -1;
            int tid = target.GetInstanceID();
            for (int i = 0; i < list.Count; i++)
            {
                WitchBookItemButton it = list[i];
                if (it != null && it.GetInstanceID() == tid) return i;
            }
            return -1;
        }

        private static string LookupClueLabel(CluePage page, WitchBookItemButton btn)
        {
            int idx = FindButtonIndex(page._itemButtons, btn);
            var maps = page._displayableItemMaps;
            if (idx < 0 || maps == null || idx >= maps.Length) return "";
            var vi = maps[idx];
            if (vi == null || vi._item == null) return "";
            return PickLocalized(vi._item._name, page.CurrentLocale);
        }

        private static string LookupProfileLabel(ProfilePage page, WitchBookItemButton btn)
        {
            int idx = FindButtonIndex(page._itemButtons, btn);
            var maps = page._displayableItemMaps;
            if (idx < 0 || maps == null || idx >= maps.Length) return "";
            var vi = maps[idx];
            if (vi == null) return "";
            string id = vi._id;
            if (string.IsNullOrEmpty(id)) return "";

            try
            {
                if (page._naniCharacterManager != null)
                {
                    string display = page._naniCharacterManager.GetAuthorName(id);
                    display = CleanInline(display);
                    if (!string.IsNullOrEmpty(display)) return display;
                }
            }
            catch { }

            if (SpeakerNames.TryMap(id, out string mapped) && !string.IsNullOrEmpty(mapped))
                return mapped;
            return id;
        }

        private static string LookupNoteLabel(NotePage page, WitchBookItemButton btn)
        {
            int idx = FindButtonIndex(page._itemButtons, btn);
            var maps = page._displayableItemMaps;
            if (idx < 0 || maps == null || idx >= maps.Length) return "";
            var vi = maps[idx];
            if (vi == null || vi._item == null) return "";
            return PickLocalized(vi._item._title, page.CurrentLocale);
        }

        private static string LookupRuleLabel(RulePage page, WitchBookItemButton btn)
        {
            int idx = FindButtonIndex(page._itemButtons, btn);
            var maps = page._displayableItemMaps;
            if (idx < 0 || maps == null || idx >= maps.Length) return "";
            var vi = maps[idx];
            if (vi == null || vi._item == null) return "";
            string num = CleanInline(vi._item._numbering);
            string sub = PickLocalized(vi._item._subtitle, page.CurrentLocale);
            if (!string.IsNullOrEmpty(num) && !string.IsNullOrEmpty(sub)) return num + " " + sub;
            return !string.IsNullOrEmpty(sub) ? sub : num;
        }

        private static string LookupMapLabel(MapPage page, WitchBookItemButton btn)
        {
            int idx = FindButtonIndex(page._itemButtons, btn);
            var maps = page._displayableItemMaps;
            if (idx < 0 || maps == null || idx >= maps.Length) return "";
            var vi = maps[idx];
            if (vi == null || vi._item == null) return "";
            return PickLocalized(vi._item._buttonText, page.CurrentLocale);
        }

        private static string PickLocalized(Il2CppReferenceArray<LocalizedText> arr, LocaleKind locale)
        {
            if (arr == null || arr.Length == 0) return "";
            string fallback = "";
            for (int i = 0; i < arr.Length; i++)
            {
                LocalizedText lt = arr[i];
                if (lt == null || string.IsNullOrEmpty(lt._text)) continue;
                string cleaned = CleanInline(lt._text);
                if (string.IsNullOrEmpty(cleaned)) continue;
                if (lt._locale == locale) return cleaned;
                if (fallback.Length == 0) fallback = cleaned;
            }
            return fallback;
        }

        // ====================================================================
        // 文本清洗
        // ====================================================================

        internal static string ReadTmp(TMP_Text t)
        {
            if (t == null || string.IsNullOrEmpty(t.text)) return "";
            return CleanBlock(t.text);
        }

        /// <summary>单行标签清洗：去掉富文本标签和换行（避免「地下&lt;br&gt;1F」变成「地下，1F」）。</summary>
        internal static string CleanInline(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = TagRx.Replace(raw, "");
            s = s.Replace("\r", "").Replace("\n", "");
            s = TextProc.Clean(s);
            return TextProc.IsTrivial(s) ? "" : s;
        }

        /// <summary>段落正文清洗：保留自然停顿，去掉富文本标签。</summary>
        internal static string CleanBlock(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = TextProc.Clean(raw);
            return TextProc.IsTrivial(s) ? "" : s;
        }
    }
}
