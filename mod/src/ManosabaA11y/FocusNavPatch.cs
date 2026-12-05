using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ManosabaA11y
{
    /// <summary>
    /// Framework 交互要求：上下键只导航控件，左右键只调整滑条。
    /// uGUI 的 Toggle / Dropdown 自带左右改值语义，必须在 OnMove 层挡掉；
    /// 只放行 Slider（其 OnMove 由 Slider 自己重写，这里的基类 Prefix 不会覆盖它）。
    /// </summary>
    internal static class FocusNav
    {
        internal static bool BlockHorizontal(Selectable selectable, AxisEventData eventData)
        {
            if (eventData == null) return true;
            MoveDirection d = eventData.moveDir;
            if (d != MoveDirection.Left && d != MoveDirection.Right) return true;
            if (selectable is Slider) return true;
            A11yHost.Diag("FocusNav: block " + (selectable == null ? "<null>" : selectable.GetType().FullName)
                          + " dir=" + d);
            eventData.Use();
            return false;
        }
    }

    [HarmonyPatch(typeof(Selectable), "OnMove")]
    internal static class SelectableOnMovePatch
    {
        static bool Prefix(Selectable __instance, AxisEventData eventData)
        {
            return FocusNav.BlockHorizontal(__instance, eventData);
        }
    }


}
