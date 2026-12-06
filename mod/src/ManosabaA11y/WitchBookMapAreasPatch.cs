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
    /// 地图选择（@map）的缺陷修补：
    /// 实机 `MapPage.InitializeAreas` 执行后 `_displayableAreas` 仍为 0，
    /// 游戏的 `OnChoiceMapAreaAsync` 用空数组建 WhenAny 后永久等待。
    /// 在游戏自己的 InitializeAreas 返回后，按同一个 `_restrictionAreas` 名单
    /// 把 MapArea 填回 `_displayableAreas`；不合成点击、不新建 UI、不扩大范围。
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

                var kinds = new HashSet<string>(StringComparer.Ordinal);
                var restr = page._restrictionAreas;
                if (restr != null)
                {
                    var lst = restr.TryCast<Il2CppSystem.Collections.Generic.List<MapAreaKind>>();
                    if (lst != null)
                        for (int i = 0; i < lst.Count; i++) kinds.Add(lst[i].ToString());
                }
                if (kinds.Count == 0)
                {
                    A11yHost.Diag("WitchBookMapAreasPatch: InitializeAreas 无限制名单，跳过");
                    return;
                }

                var usable = new List<MapArea>();
                foreach (MapArea a in page.GetComponentsInChildren<MapArea>(true))
                {
                    if (a == null) continue;
                    if (!kinds.Contains(a.AreaKind.ToString())) continue;
                    usable.Add(a);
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
    }
}
