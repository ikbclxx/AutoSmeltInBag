using HarmonyLib;

namespace AutoSmeltInBag
{
    internal static class AutoSmeltPatches
    {
        [HarmonyPostfix]
        [HarmonyPatch(typeof(VFPreload), "InvokeOnLoadWorkEnded")]
        private static void VFPreload_InvokeOnLoadWorkEnded_Postfix()
        {
            AutoSmeltPlugin.Instance?.Engine?.EnsureCatalogInitialized();
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Player), nameof(Player.GameTick))]
        private static void Player_GameTick_Postfix(Player __instance, long time)
        {
            AutoSmeltPlugin.Instance?.Engine?.OnPlayerGameTick(__instance, time);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(GameMain), nameof(GameMain.Begin))]
        private static void GameMain_Begin_Postfix()
        {
            AutoSmeltPlugin.Instance?.Engine?.EnsureCatalogInitialized();
            AutoSmeltPlugin.Instance?.Engine?.ResetForSaveChange("检测到存档载入，已重置运行时状态与跨档降级检查");
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(GameMain), nameof(GameMain.End))]
        private static void GameMain_End_Postfix()
        {
            AutoSmeltPlugin.Instance?.InventoryBar?.OnSaveEnded();
            AutoSmeltPlugin.Instance?.Engine?.ResetForSaveChange("已退出当前存档");
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(UIInventoryWindow), "_OnOpen")]
        private static void UIInventoryWindow_OnOpen_Postfix(UIInventoryWindow __instance)
        {
            AutoSmeltPlugin.Instance?.InventoryBar?.OnInventoryOpened(__instance);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(UIInventoryWindow), "_OnClose")]
        private static void UIInventoryWindow_OnClose_Postfix()
        {
            AutoSmeltPlugin.Instance?.InventoryBar?.OnInventoryClosed();
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(UIInventoryWindow), "_OnDestroy")]
        private static void UIInventoryWindow_OnDestroy_Postfix()
        {
            AutoSmeltPlugin.Instance?.InventoryBar?.Destroy();
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(GameHistoryData), nameof(GameHistoryData.UnlockRecipe))]
        private static void GameHistoryData_UnlockRecipe_Postfix()
        {
            AutoSmeltPlugin.Instance?.InventoryBar?.OnRecipeUnlocked();
        }
    }
}
