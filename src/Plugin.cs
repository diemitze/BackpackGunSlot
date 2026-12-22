using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;
using UnityEngine.EventSystems;

namespace BackpackGunSlot
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInProcess("EscapeFromTarkov.exe")]
    public sealed class Plugin : BasePlugin
    {
        public const string PluginGuid = "com.20fpsguy.backpackgunslot";
        public const string PluginName = "BackpackGunSlot";
        public const string PluginVersion = "2.0.0";

        internal static new ManualLogSource Log;

        internal static ConfigEntry<bool> ModEnabled;
        internal static ConfigEntry<string> SlotName;
        internal static ConfigEntry<string> Caption;
        internal static ConfigEntry<bool> DebugLogging;
        internal static ConfigEntry<LootSlotPlacement> LootSlot;
        private Harmony _harmony;

        public override void Load()
        {
            Log = base.Log;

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

            ClassInjector.RegisterTypeInIl2Cpp<BackpackSlotMarker>();
            ClassInjector.RegisterTypeInIl2Cpp<BackpackSlotBinding>();
            ClassInjector.RegisterTypeInIl2Cpp<LooseSlotSync>();
            ClassInjector.RegisterTypeInIl2Cpp<BackpackSlotTooltip>(new RegisterTypeOptions
            {
                Interfaces = new[] { typeof(IPointerEnterHandler), typeof(IPointerExitHandler) }
            });

            _harmony = new Harmony(PluginGuid);
            // One class at a time, so a moved game method only costs its own feature.
            foreach (var type in typeof(Plugin).Assembly.GetTypes())
            {
                try { _harmony.CreateClassProcessor(type).Patch(); }
                catch (Exception e) { Log.LogError($"Patch {type.Name} failed: {e}"); }
            }
            GunOnPack.Feature.Start(Config);
            AddComponent<Driver>();
            Log.LogInfo($"{PluginName} {PluginVersion} loaded");
        }

        public override bool Unload()
        {
            GunOnPack.Feature.Stop();
            foreach (var binding in Resources.FindObjectsOfTypeAll<BackpackSlotBinding>())
                binding.Shutdown();
            _harmony?.UnpatchSelf();
            SlotIcons.Clear();
            return true;
        }
    }

    internal sealed class Driver : MonoBehaviour
    {
        public Driver(IntPtr pointer) : base(pointer) { }

        private void LateUpdate() => GunOnPack.Feature.Tick();
    }
}
