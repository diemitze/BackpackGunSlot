using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace BackpackGunSlot
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInProcess("EscapeFromTarkov.exe")]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.20fpsguy.backpackgunslot";
        public const string PluginName = "BackpackGunSlot";
        public const string PluginVersion = "1.1.2";

        internal static ManualLogSource Log;

        internal static ConfigEntry<bool> ModEnabled;
        internal static ConfigEntry<string> SlotName;
        internal static ConfigEntry<string> Caption;
        internal static ConfigEntry<bool> DebugLogging;
        internal static ConfigEntry<LootSlotPlacement> LootSlot;
        private Harmony _harmony;

        private void Awake()
        {
            Log = Logger;

            ModEnabled = Config.Bind("General", "Enabled", true,
                "Show the gun slot of your backpack in the inventory.");

            // Must match the slot name the server mod injects onto the backpack template.
            SlotName = Config.Bind("General", "Slot name", "mod_backpack_weapon",
                "Name of the backpack gun slot. Only change this if you changed it in the server config too.");

            Caption = Config.Bind("General", "Slot caption", "ON PACK",
                "Text shown above the backpack gun slot.");

            LootSlot = Config.Bind("General", "Dropped pack slot", LootSlotPlacement.Below,
                "Where the ON PACK slot sits next to a pack lying on the ground: below its grids, or upright to their right. " +
                "Applies the next time the pack is opened.");

            DebugLogging = Config.Bind("General", "Debug logging", false,
                "Write extra details about the slot to the log.");

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(Plugin).Assembly);
            GunOnPack.Feature.Start(Config);
            Log.LogInfo($"{PluginName} {PluginVersion} loaded");
        }

        private void LateUpdate() => GunOnPack.Feature.Tick();

        private void OnDestroy()
        {
            GunOnPack.Feature.Stop();
            foreach (var binding in UnityEngine.Resources.FindObjectsOfTypeAll<BackpackSlotBinding>())
                binding.Shutdown();
            _harmony?.UnpatchSelf();
            SlotIcons.Clear();
        }
    }
}
