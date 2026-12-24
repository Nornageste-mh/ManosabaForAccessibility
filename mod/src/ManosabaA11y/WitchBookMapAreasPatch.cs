using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using WitchTrials.Models;
using WitchTrials.Views;

namespace ManosabaA11y
{
    /// <summary>
    /// 地图选择（@choiceMapArea）的缺陷修补：
    /// 实机 <c>MapPage.InitializeAreas</c> 执行后 <c>_displayableAreas</c> 仍可能为 0，
    /// 导致游戏的 <c>OnChoiceMapAreaAsync</c> 用空数组建 WhenAny 后永久等待。
    ///
    /// 修法：
    ///   1. 优先保留游戏自己已经填好的非空 <c>_displayableAreas</c>；
    ///   2. 为空时，按 <c>MapPage._floors</c> + <c>GetDisplayableIdVersionPairs()</c> + <c>floor.IsMatch(pair)</c>
    ///      只从当前生效版本的楼层收集匹配 <c>_restrictionAreas</c> 的 <c>MapArea</c>（避免 F2_1 / F2_2 重复）；
    ///   3. 若版本匹配未覆盖全部允许名单，再回退扫描其它非 Blueprint 楼层（优先当前可见楼层）并按 AreaKind 去重。
    ///   绝不扩大允许范围、不新建 UI、不合成鼠标。
    /// </summary>
    [HarmonyPatch(typeof(MapPage), nameof(MapPage.InitializeAreas))]
    internal static class WitchBookMapAreasPatch
    {
        private static void Postfix(MapPage __instance)
        {
            try
            {
                if (__instance == null) return;
                MapPage page = __instance;

                // 如果游戏自己已经正常填好了 _displayableAreas，不覆盖
                var existing = page._displayableAreas;
                if (existing != null && existing.Length > 0)
                {
                    A11yHost.Diag("WitchBookMapAreasPatch: 游戏已填 _displayableAreas=" + existing.Length + "，保持不变");
                    return;
                }

                HashSet<string> kinds = WitchBookHelper.GetRestrictionAreaKinds(page._restrictionAreas);
                if (kinds == null || kinds.Count == 0)
                {
                    A11yHost.Diag("WitchBookMapAreasPatch: InitializeAreas 无限制名单，跳过");
                    return;
                }

                var usable = new List<MapArea>(kinds.Count);
                var pickedKinds = new HashSet<string>(StringComparer.Ordinal);

                // 阶段 1：按游戏自己的楼层版本表（GetDisplayableIdVersionPairs + MapFloor.IsMatch）收集
                try
                {
                    var pairs = page.GetDisplayableIdVersionPairs();
                    var floors = page._floors;
                    if (pairs != null && pairs.Length > 0 && floors != null && floors.Length > 0)
                    {
                        for (int f = 0; f < floors.Length; f++)
                        {
                            MapFloor floor = floors[f];
                            if (floor == null || !MatchesAnyPair(floor, pairs)) continue;
                            CollectFromFloor(floor, kinds, pickedKinds, usable);
                        }
                    }
                }
                catch (Exception e) { A11yHost.Diag("WitchBookMapAreasPatch.matchedFloors: " + e.Message); }

                // 阶段 2：若名单里仍有未命中的地点，优先扫当前可见楼层，再扫其余非 Blueprint 楼层
                if (pickedKinds.Count < kinds.Count)
                {
                    MapFloor activeFloor = WitchBookHelper.GetActiveMapFloor(page);
                    if (activeFloor != null) CollectFromFloor(activeFloor, kinds, pickedKinds, usable);

                    MapFloor[] allFloors = null;
                    try { allFloors = page._floors; } catch { }
                    if (allFloors == null || allFloors.Length == 0)
                        allFloors = page.GetComponentsInChildren<MapFloor>(true);

                    if (allFloors != null)
                    {
                        for (int f = 0; f < allFloors.Length && pickedKinds.Count < kinds.Count; f++)
                        {
                            MapFloor floor = allFloors[f];
                            if (floor == null) continue;
                            if (floor.name != null && floor.name.StartsWith("Blueprint", StringComparison.OrdinalIgnoreCase))
                                continue;
                            CollectFromFloor(floor, kinds, pickedKinds, usable);
                        }
                    }
                }

                // 阶段 3：最后兜底（若楼层容器不完整，直接扫子树）
                if (usable.Count == 0)
                {
                    foreach (MapArea a in page.GetComponentsInChildren<MapArea>(true))
                    {
                        if (a == null) continue;
                        string k = a.AreaKind.ToString();
                        if (!kinds.Contains(k) || !pickedKinds.Add(k)) continue;
                        usable.Add(a);
                    }
                }

                if (usable.Count == 0)
                {
                    A11yHost.Diag("WitchBookMapAreasPatch: 名单=" + kinds.Count + " 但没有匹配 MapArea");
                    return;
                }

                var arr = new Il2CppReferenceArray<MapArea>(usable.Count);
                for (int i = 0; i < usable.Count; i++) arr[i] = usable[i];
                page._displayableAreas = arr;
                A11yHost.Diag("WitchBookMapAreasPatch: _displayableAreas=" + usable.Count +
                    " [" + string.Join(", ", usable.Select(a => a.AreaKind.ToString()).ToArray()) + "]");
            }
            catch (Exception ex)
            {
                A11yHost.Diag("WitchBookMapAreasPatch: " + ex.GetType().Name + " " + ex.Message);
            }
        }

        private static bool MatchesAnyPair(MapFloor floor, Il2CppReferenceArray<IdVersionPair> pairs)
        {
            for (int i = 0; i < pairs.Length; i++)
            {
                IdVersionPair pair = pairs[i];
                if (pair == null) continue;
                try { if (floor.IsMatch(pair)) return true; } catch { }
            }
            return false;
        }

        private static void CollectFromFloor(
            MapFloor floor,
            HashSet<string> allowedKinds,
            HashSet<string> pickedKinds,
            List<MapArea> dst)
        {
            if (floor == null) return;
            MapArea[] areas = null;
            try { areas = floor._mapAreas; } catch { }
            if (areas == null || areas.Length == 0)
                areas = floor.GetComponentsInChildren<MapArea>(true);
            if (areas == null) return;

            for (int i = 0; i < areas.Length; i++)
            {
                MapArea a = areas[i];
                if (a == null) continue;
                string k = a.AreaKind.ToString();
                if (!allowedKinds.Contains(k)) continue;
                if (!pickedKinds.Add(k)) continue;
                dst.Add(a);
            }
        }
    }
}
