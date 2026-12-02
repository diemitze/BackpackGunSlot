using System;
using BepInEx.Configuration;
using UnityEngine;

namespace BackpackGunSlot.GunOnPack
{
    public enum PackSide { Right, Left }

    /// <summary>
    /// Draws the gun in a backpack's gun slot on the pack itself, on players, bots and packs lying
    /// in the world. Started, ticked and stopped by <see cref="Plugin"/>.
    /// </summary>
    internal static class Feature
    {
        private const string Section = "Gun on pack";

        internal static ConfigEntry<bool> Enabled, ShowDropped;
        internal static ConfigEntry<PackSide> Side;
        internal static ConfigEntry<float> DrawDistance, ShadowDistance;
        internal static MountManager Manager;

        private static ConfigFile _config;
        private static EventHandler<SettingChangedEventArgs> _settingChanged;

        internal static bool Debugging => Plugin.DebugLogging.Value;
        internal static string SlotName => Plugin.SlotName.Value?.Trim() ?? "";

        internal static void Start(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Show on pack", true,
                Describe("Draw the gun in a backpack's gun slot on the pack itself.", order: 5));
            Side = config.Bind(Section, "Side", PackSide.Right,
                Describe("Which side of the pack the gun hangs on.", order: 4));
            ShowDropped = config.Bind(Section, "Dropped packs", true,
                Describe("Also draw guns on packs lying in the world.", order: 3));
            DrawDistance = config.Bind(Section, "Draw distance", 200f, Describe(
                "Guns on packs further away than this many metres are not drawn. 0 draws them at any distance.",
                order: 2, range: new AcceptableValueRange<float>(0f, 1000f)));
            ShadowDistance = config.Bind(Section, "Shadow distance", 30f, Describe(
                "Only guns on packs within this many metres cast shadows. 0 turns their shadows off.",
                order: 1, range: new AcceptableValueRange<float>(0f, 300f)));

            Manager = new MountManager();
            _config = config;
            _settingChanged = (_, __) => Manager?.SettingsChanged();
            config.SettingChanged += _settingChanged;
            // After every LateUpdate, so the pack's bones have their final pose for the frame.
            Application.onBeforeRender += Render;
        }

        /// <summary>Called from the plugin's LateUpdate.</summary>
        internal static void Tick() => Manager?.Tick();

        private static void Render() => Manager?.Render();

        internal static void Stop()
        {
            Application.onBeforeRender -= Render;
            if (_config != null && _settingChanged != null) _config.SettingChanged -= _settingChanged;
            _config = null;
            _settingChanged = null;
            Manager?.ClearAll();
            Manager = null;
            PackMeshes.Clear();
        }

        private static ConfigDescription Describe(string text, int order, AcceptableValueBase range = null) =>
            new ConfigDescription(text, range, new ConfigurationManagerAttributes { Order = order });

        /// <summary>Display hints read by name by the F12 settings menu.</summary>
        private sealed class ConfigurationManagerAttributes
        {
            public int? Order;
        }
    }
}
