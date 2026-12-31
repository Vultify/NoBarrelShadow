using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using EFT;
using EFT.NextObservedPlayer;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace NoBarrelShadow
{
    [BepInPlugin("com.vultify.nobarrelshadow", "No Barrel Shadow", "3.0.0")]
    [BepInDependency("com.sptushonka.core", "~5.0.0")]
    public class NoBarrelShadowPlugin : BasePlugin
    {
        internal static ManualLogSource PluginLog;
        public static ConfigEntry<bool> DebugLogging;

        // every flashlight-type attachment falls under one of these three parents
        private const string CategoryFlashlight = "55818b084bdc2d5b648b4571";
        private const string CategoryLightLaser = "55818b0e4bdc2dde698b456e";
        private const string CategoryTacticalCombo = "55818b164bdc2ddc698b456c";

        // laser/IR-only units, no beam to boost; fragments not ids, color variants get their own ids
        private static readonly string[] ExcludedCodenameFragments =
        {
            "anpeq",     // AN/PEQ-15, AN/PEQ-2
            "la5",       // LA-5B, internally "insight_la5" not "la5b"
            "dbal",      // DBAL series minus the DBAL-PL, handled below
            "perst",     // Perst-3
            "ngal",      // L3Harris NGAL, visible laser and IR only
            "mawl",      // MAWL-C1+
            "ls321",     // Holosun LS321
            "dlp",       // TT DLP, laser only
            "ncstar",    // NcSTAR blue laser
            "raptar",    // RAPTAR ES rangefinder
            "2irs",      // Klesch-2IRS, internally "2irs" not "2iks"
        };

        // dbal_pl has a real LED flashlight, keep it out of the dbal fragment
        private static bool IsExcludedByCodename(string codename)
        {
            string lower = codename.ToLowerInvariant();
            if (lower.Contains("dbal_pl") || lower.Contains("dbalpl")) return false;

            foreach (var fragment in ExcludedCodenameFragments)
            {
                if (lower.Contains(fragment)) return true;
            }
            return false;
        }

        // content mods add items late, recheck when the count changes
        private static int _lastCataloguedCount = -1;

        internal static readonly Dictionary<string, ConfigEntry<float>> RangeMultipliers = new Dictionary<string, ConfigEntry<float>>();
        internal static readonly Dictionary<string, ConfigEntry<float>> IntensityMultipliers = new Dictionary<string, ConfigEntry<float>>();

        // precomputed offline, the locale system isn't ready this early
        private static Dictionary<string, string> _knownNames;

        // learned in-raid where locale actually works, saved so each name is learned once ever
        private static Dictionary<string, string> _learnedNames;
        private static readonly string LearnedNamesFileName = "light_names_learned.json";
        private static bool _hasAttemptedLearning;

        // NoBarrelShadowAPI registrations, any plugin load order
        internal static ConfigFile PluginConfig;

        public override void Load()
        {
            PluginLog = Log;
            PluginConfig = Config;

            DebugLogging = Config.Bind(
                "1. Settings",
                "Debug Logging",
                false,
                "Enable detailed debug logging to BepInEx/LogOutput.log — use when reporting bugs");

            LoadKnownNames();
            LoadLearnedNames();

            new PatchManager(this, true).EnablePatches();
            NoBarrelShadowAPI.FlushPending();
            ClassInjector.RegisterTypeInIl2Cpp<LightCatalogue>();
            AddComponent<LightCatalogue>();
            PluginLog.LogInfo("No Barrel Shadow loaded — flashlight shadows disabled.");
        }

        // BepInEx throws on = newline tab \ " ' [ ] in a section or key name. Items from content
        // packs routinely carry brackets — "[WTT ContentBackport] (flashlight Surefire M600 Ultra
        // Scout)" — so the name a light is shown under cannot go into a key untouched, and those
        // lights ended up with no slider at all.
        private static readonly char[] ForbiddenInConfigKeys =
            { '=', '\n', '\t', '\\', '"', '\'', '[', ']' };

        private static readonly HashSet<string> UsedConfigKeys = new HashSet<string>();

        private static string ConfigKeyFor(string displayName, string id)
        {
            var cleaned = new StringBuilder(displayName.Length);

            foreach (var c in displayName)
            {
                if (Array.IndexOf(ForbiddenInConfigKeys, c) >= 0) continue;

                // dropping a bracket leaves the space that was beside it
                if (c == ' ' && cleaned.Length > 0 && cleaned[cleaned.Length - 1] == ' ') continue;

                cleaned.Append(c);
            }

            var key = cleaned.ToString().Trim();
            if (key.Length == 0) key = id;

            // two names differing only in stripped characters would otherwise share one slider
            if (!UsedConfigKeys.Add(key))
            {
                key = $"{key} ({id.Substring(Math.Max(0, id.Length - 6))})";
                UsedConfigKeys.Add(key);
            }

            return key;
        }

        // shared by the catalog pass and API registrations
        internal static void RegisterLightConfig(string id, string displayName)
        {
            if (RangeMultipliers.ContainsKey(id)) return;

            try
            {
                var key = ConfigKeyFor(displayName, id);

                RangeMultipliers[id] = PluginConfig.Bind(
                    "2. Range Multipliers",
                    $"{key} — Range",
                    1.0f,
                    new ConfigDescription(
                        $"Multiplier applied to {displayName}'s light range (1.0 = default, unchanged)",
                        new AcceptableValueRange<float>(0.1f, 5.0f)));

                IntensityMultipliers[id] = PluginConfig.Bind(
                    "3. Intensity Multipliers",
                    $"{key} — Intensity",
                    1.0f,
                    new ConfigDescription(
                        $"Multiplier applied to {displayName}'s light intensity (1.0 = default, unchanged)",
                        new AcceptableValueRange<float>(0.1f, 5.0f)));

                // so dragging a slider shows up on the beam immediately
                RangeMultipliers[id].SettingChanged += (_, __) => LightRangeHelper.ReapplyAll();
                IntensityMultipliers[id].SettingChanged += (_, __) => LightRangeHelper.ReapplyAll();
            }
            catch (System.Exception ex)
            {
                PluginLog.LogWarning($"[NBS] Failed to bind config for '{displayName}' (id={id}): {ex.Message}");
            }
        }

        private static string ModDirectory => Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "";

        private void LoadKnownNames()
        {
            try
            {
                string path = Path.Combine(ModDirectory, "light_names.json");

                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    _knownNames = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>();
                    PluginLog.LogInfo($"[NBS] Loaded {_knownNames.Count} known light name(s) from light_names.json");
                }
                else
                {
                    _knownNames = new Dictionary<string, string>();
                    PluginLog.LogWarning("[NBS] light_names.json not found — falling back to codename cleanup for all lights.");
                }
            }
            catch (System.Exception ex)
            {
                _knownNames = new Dictionary<string, string>();
                PluginLog.LogWarning($"[NBS] Failed to load light_names.json: {ex.Message}");
            }
        }

        private void LoadLearnedNames()
        {
            try
            {
                string path = Path.Combine(ModDirectory, LearnedNamesFileName);
                _learnedNames = File.Exists(path)
                    ? (JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? new Dictionary<string, string>())
                    : new Dictionary<string, string>();

                if (_learnedNames.Count > 0)
                    PluginLog.LogInfo($"[NBS] Loaded {_learnedNames.Count} previously learned light name(s).");
            }
            catch (System.Exception ex)
            {
                _learnedNames = new Dictionary<string, string>();
                PluginLog.LogWarning($"[NBS] Failed to load {LearnedNamesFileName}: {ex.Message}");
            }
        }

        internal static void UpdateCatalogue()
        {
            if (!Singleton<ItemFactory>.Instantiated) return;

            var templates = Singleton<ItemFactory>.Instance?.ItemTemplates;
            if (templates == null) return;

            int currentCount = templates.Count;
            if (currentCount != _lastCataloguedCount)
            {
                CatalogueLights();
                _lastCataloguedCount = currentCount;
                _hasAttemptedLearning = false;
                LightRangeHelper.ReapplyAll();
            }

            // locale lookups only resolve in-raid, earlier attempts echo raw keys
            if (!_hasAttemptedLearning && Singleton<GameWorld>.Instantiated && Singleton<GameWorld>.Instance.MainPlayer != null)
            {
                _hasAttemptedLearning = true;
                TryLearnUnknownNames();
            }
        }

        private static void TryLearnUnknownNames()
        {
            var templates = Singleton<ItemFactory>.Instance.ItemTemplates;
            var unknown = new List<(string Id, string Codename, string ShortName)>();

            foreach (var kvp in templates)
            {
                var template = kvp.Value;
                if (!template.ParentId.HasValue) continue;

                string parentId = template.ParentId.Value.ToString();
                bool isLightCategory = parentId == CategoryFlashlight
                    || parentId == CategoryLightLaser
                    || parentId == CategoryTacticalCombo;
                if (!isLightCategory) continue;

                string codename = template._name;
                if (string.IsNullOrEmpty(codename)) continue;
                if (IsExcludedByCodename(codename)) continue;

                string id = template.StringId;
                if (_knownNames.ContainsKey(id) || _learnedNames.ContainsKey(id)) continue;

                string shortName = template._id.LocalizedShortName();

                // failed lookup echoes the key back instead of returning null
                bool looksUnresolved = string.IsNullOrEmpty(shortName)
                    || shortName.Contains(id)
                    || shortName.EndsWith(" ShortName", System.StringComparison.OrdinalIgnoreCase);

                if (looksUnresolved) continue;

                unknown.Add((id, codename, shortName));
            }

            if (unknown.Count == 0) return;

            var shortNameCounts = new Dictionary<string, int>();
            foreach (var u in unknown)
            {
                shortNameCounts.TryGetValue(u.ShortName, out var n);
                shortNameCounts[u.ShortName] = n + 1;
            }

            int learned = 0;
            foreach (var u in unknown)
            {
                string finalName;
                if (shortNameCounts[u.ShortName] == 1)
                {
                    finalName = u.ShortName;
                }
                else
                {
                    string variant = ExtractVariantWord(u.Codename);
                    if (variant == null) continue; // no safe disambiguator, stays on codename fallback
                    finalName = $"{u.ShortName} ({variant})";
                }

                _learnedNames[u.Id] = finalName;
                PluginLog.LogInfo($"[NBS] Learned name for '{u.Codename}': {finalName}");
                learned++;
            }

            if (learned > 0)
            {
                try
                {
                    string path = Path.Combine(ModDirectory, LearnedNamesFileName);
                    File.WriteAllText(path, JsonSerializer.Serialize(_learnedNames, new JsonSerializerOptions { WriteIndented = true }));
                    PluginLog.LogInfo($"[NBS] Saved {learned} newly learned light name(s) to {LearnedNamesFileName} — they'll be used starting next launch.");
                }
                catch (System.Exception ex)
                {
                    PluginLog.LogWarning($"[NBS] Failed to save {LearnedNamesFileName}: {ex.Message}");
                }
            }
        }

        private static readonly string[] VariantWords =
        {
            "tan", "black", "blk", "fde", "od", "khaki", "coyote", "foliage",
            "gray", "grey", "green", "grn", "olive", "sand", "digital", "arid",
            "wine", "multicam", "ranger", "desert", "urban"
        };

        // color word from the codename, only for splitting shortname collisions
        private static string ExtractVariantWord(string codename)
        {
            var tokens = codename.ToLowerInvariant().Split('_', '-');
            foreach (var token in tokens)
            {
                foreach (var word in VariantWords)
                {
                    if (token == word)
                        return char.ToUpper(word[0]) + word.Substring(1);
                }
            }
            return null;
        }

        private static void CatalogueLights()
        {
            var templates = Singleton<ItemFactory>.Instance.ItemTemplates;
            int found = 0;
            var usedKeys = new HashSet<string>();

            foreach (var kvp in templates)
            {
                var template = kvp.Value;

                if (!template.ParentId.HasValue) continue;

                string parentId = template.ParentId.Value.ToString();
                bool isLightCategory = parentId == CategoryFlashlight
                    || parentId == CategoryLightLaser
                    || parentId == CategoryTacticalCombo;

                if (!isLightCategory) continue;

                string id = template.StringId;

                // codenames aren't unique, clones keep the donor's _name, the id is the anchor
                string uniqueKey = template._name;

                if (string.IsNullOrEmpty(uniqueKey)) continue;
                if (IsExcludedByCodename(uniqueKey)) continue;

                string displayName;
                if (_knownNames != null && _knownNames.TryGetValue(id, out var knownName))
                    displayName = knownName;
                else if (_learnedNames != null && _learnedNames.TryGetValue(id, out var learnedName))
                    displayName = learnedName;
                else
                    displayName = CleanCodename(uniqueKey);

                NoBarrelShadowPlugin.DebugLog($"Cataloguing candidate: id={id}, name={displayName}, codename={uniqueKey}, parent={parentId}");

                if (!usedKeys.Add(id))
                {
                    PluginLog.LogWarning($"[NBS] Skipped a flashlight item — duplicate item id '{id}'.");
                    continue;
                }

                RegisterLightConfig(id, displayName);
                found++;
            }

            PluginLog.LogInfo($"[NBS] Catalogued {found} flashlight-type item(s) for range/intensity adjustment.");
        }

        private static readonly string[] CodenamePrefixes =
        {
            "tactical_all_", "tactical_base_", "tactical_",
            "flashlight_base_", "flashlight_all_", "flashlight_",
            "scope_all_", "scope_base_", "base_"
        };

        // codename to F12 label; loops because some codenames stack prefixes
        private static string CleanCodename(string codename)
        {
            string name = codename;

            bool strippedSomething;
            do
            {
                strippedSomething = false;
                foreach (var prefix in CodenamePrefixes)
                {
                    if (name.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase))
                    {
                        name = name.Substring(prefix.Length);
                        strippedSomething = true;
                        break;
                    }
                }
            } while (strippedSomething);

            name = name.Replace('_', ' ').Replace('-', ' ');

            var words = name.Split(' ');
            for (int i = 0; i < words.Length; i++)
            {
                if (words[i].Length > 0)
                    words[i] = char.ToUpper(words[i][0]) + words[i].Substring(1);
            }

            return string.Join(" ", words);
        }

        internal static void DebugLog(string message)
        {
            // Info not Debug, the default BepInEx filter drops Debug from disk
            if (DebugLogging.Value)
                PluginLog.LogInfo($"[NBS Debug] {message}");
        }
    }

    // other mods register their lights here with their own display name, call from Load, any load order
    public static class NoBarrelShadowAPI
    {
        private static readonly List<(string Id, string DisplayName)> Pending = new List<(string, string)>();

        public static void RegisterLight(string templateId, string displayName)
        {
            if (string.IsNullOrEmpty(templateId) || string.IsNullOrEmpty(displayName)) return;

            if (NoBarrelShadowPlugin.PluginConfig == null)
            {
                Pending.Add((templateId, displayName));
                return;
            }

            NoBarrelShadowPlugin.RegisterLightConfig(templateId, displayName);
        }

        internal static void FlushPending()
        {
            foreach (var entry in Pending)
                NoBarrelShadowPlugin.RegisterLightConfig(entry.Id, entry.DisplayName);
            Pending.Clear();
        }
    }

    // BasePlugin has no Unity callbacks. Poll on the main thread for late item registrations.
    public sealed class LightCatalogue(IntPtr pointer) : MonoBehaviour(pointer)
    {
        private float _nextCheck;

        public void Update()
        {
            float now = Time.unscaledTime;
            if (now < _nextCheck) return;
            _nextCheck = now + 1f;
            LightRangeHelper.PruneDestroyed();
            NoBarrelShadowPlugin.UpdateCatalogue();
        }
    }

    public sealed class DisableFlashlightShadowsInitPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(TacticalComboVisualController), nameof(TacticalComboVisualController.Init));

        [PatchPostfix]
        public static void Postfix(TacticalComboVisualController __instance)
        {
            var player = __instance.GetComponentInParent<Player>();
            LightRangeHelper.Refresh(__instance, player != null && player.IsYourPlayer);
        }
    }

    public sealed class DisableFlashlightShadowsPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
#pragma warning disable SPT0002 // ObservedFlashlightShadowsPatch handles the inlined caller below.
            AccessTools.Method(typeof(TacticalComboVisualController), nameof(TacticalComboVisualController.UpdateBeams));
#pragma warning restore SPT0002

        [PatchPostfix]
        public static void Postfix(TacticalComboVisualController __instance, bool __0)
        {
            LightRangeHelper.Refresh(__instance, __0);
        }
    }

    // This caller inlines TacticalComboVisualController.UpdateBeams in build 48982.
    public sealed class ObservedFlashlightShadowsPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(ObservedPlayerFirearmHandsController), nameof(ObservedPlayerFirearmHandsController.UpdateBeams));

        [PatchPostfix]
        public static void Postfix(ObservedPlayerFirearmHandsController __instance)
        {
            var controllers = __instance._tacticalComboVisualControllers;
            if (controllers == null) return;
            foreach (var controller in controllers)
            {
                if (controller != null) LightRangeHelper.Refresh(controller, false);
            }
        }
    }

    public static class LightRangeHelper
    {
        // always multiply off the true original, never compound
        private static readonly Dictionary<int, (Light Light, float Range, float Intensity)> BaseValues = new();

        // The game only calls UpdateBeams when a light's state changes, so without this a slider
        // does nothing until you toggle the light off and on. Keep the live controllers so a
        // config change can re-apply straight away.
        private static readonly List<TacticalComboVisualController> Live =
            new List<TacticalComboVisualController>();

        internal static void PruneDestroyed()
        {
            Live.RemoveAll(c => c == null);
            foreach (var entry in BaseValues)
            {
                if (entry.Value.Light == null) BaseValues.Remove(entry.Key);
            }
        }

        internal static void Refresh(TacticalComboVisualController instance, bool isYourPlayer)
        {
            if (!isYourPlayer)
                Live.Remove(instance);
            else if (!Live.Contains(instance))
                Live.Add(instance);

            ApplyMultipliers(instance, isYourPlayer);
        }

        public static void ReapplyAll()
        {
            Live.RemoveAll(c => c == null);
            foreach (var instance in Live)
            {
                ApplyMultipliers(instance, true);
            }
        }

        private static void ApplyMultipliers(TacticalComboVisualController instance, bool isYourPlayer)
        {
            var lights = instance._lights;
            if (lights == null) return;

            string itemId = isYourPlayer ? instance.LightMod?.Item?.StringTemplateId : null;
            ConfigEntry<float> range = null, intensity = null;
            if (!string.IsNullOrEmpty(itemId))
            {
                NoBarrelShadowPlugin.RangeMultipliers.TryGetValue(itemId, out range);
                NoBarrelShadowPlugin.IntensityMultipliers.TryGetValue(itemId, out intensity);
            }

            foreach (var light in lights)
            {
                if (light == null) continue;
                if (light.shadows != LightShadows.None)
                {
                    NoBarrelShadowPlugin.DebugLog($"Disabling shadows on {light.name}, local player={isYourPlayer}");
                    light.shadows = LightShadows.None;
                }

                // Restore the original beam when the player drops the weapon.
                int id = light.GetInstanceID();
                if (!BaseValues.TryGetValue(id, out var original) || original.Light == null)
                {
                    if (range == null && intensity == null) continue;
                    original = (light, light.range, light.intensity);
                    BaseValues[id] = original;
                }

                light.range = original.Range * (range?.Value ?? 1f);
                light.intensity = original.Intensity * (intensity?.Value ?? 1f);
                if (!isYourPlayer) BaseValues.Remove(id);
            }
        }
    }
}
