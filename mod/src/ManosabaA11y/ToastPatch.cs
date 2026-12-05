using HarmonyLib;
using Naninovel.UI;

namespace ManosabaA11y
{
    /// <summary>
    /// Toast 是游戏自己的系统横幅（@toast 共 78 处），例如“已保存”“获得线索”。
    /// 这里只挂游戏自己的 <see cref="ToastAppearance.SetText"/>，把文本交给 Repeat；
    /// 不新建 UI、不改游戏状态。SetText 是 void，不存在 G15 的 UniTask 返回类型问题。
    /// </summary>
    [HarmonyPatch(typeof(ToastAppearance), "SetText")]
    internal static class ToastAppearanceSetTextPatch
    {
        private static void Postfix(string text)
        {
            try
            {
                if (string.IsNullOrEmpty(text)) return;
                string clean = TextProc.Clean(text);
                if (string.IsNullOrEmpty(clean) || TextProc.IsTrivial(clean)) return;
                A11yHost.Diag("Toast: " + clean);
                // toast 通常是状态提示，不打断正在朗读的剧情；没有语音时也能听到。
                Repeat.Say(clean, false);
            }
            catch (System.Exception e)
            {
                A11yHost.Diag("Toast: " + e.GetType().Name + ": " + e.Message);
            }
        }
    }
}
