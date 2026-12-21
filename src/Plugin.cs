using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace PortalToll
{
    public enum MessageMode { Center, TopLeft, Off }

    // Portals normally refuse a player who carries metal (any item the game marks as not teleportable).
    // This plugin lets the player through and has the portal destroy a share of those items instead.
    [BepInPlugin(Guid, "Portal Toll", "1.4.0")]
    [BepInDependency(BackpackAccess.AdventureBackpacksGuid, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(BackpackAccess.SmoothbrainBackpacksGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "jellydotexe.portaltoll";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> LiftPortalBlock;
        internal static ConfigEntry<float> LossFraction;
        internal static ConfigEntry<Rounding> RoundingMode;
        internal static ConfigEntry<int> FreeAllowance;
        internal static ConfigEntry<string> ItemOverrides;
        internal static ConfigEntry<BackpackMode> BackpackItems;
        internal static ConfigEntry<bool> TollStonePortals;
        internal static ConfigEntry<bool> TollTeleportAllWorlds;
        internal static ConfigEntry<MessageMode> Message;
        internal static ConfigEntry<string> MessageText;

        // The portal whose Teleport() call is running right now, if any.
        internal static TeleportWorld ActivePortal;

        // Parsed ItemOverrides: item name (lower case) -> loss fraction.
        private static Dictionary<string, float> overrides = new Dictionary<string, float>();

        // One setting per restricted item, created once the game's item list is loaded: prefab name (lower case) -> entry.
        private static readonly Dictionary<string, ConfigEntry<float>> itemEntries = new Dictionary<string, ConfigEntry<float>>();
        private const string ItemSection = "5 - Items";

        // One setting per portal type, created once the game's prefab list is loaded: prefab name (lower case) -> entry.
        private static readonly Dictionary<string, ConfigEntry<float>> portalEntries = new Dictionary<string, ConfigEntry<float>>();
        private const string PortalSection = "6 - Portals";
        private static Plugin instance;

        private void Awake()
        {
            Log = Logger;
            instance = this;
            Enabled = Config.Bind("1 - General", "Enabled", true,
                "Master switch. When off, portals behave as in the unmodded game.");
            LiftPortalBlock = Config.Bind("1 - General", "LiftPortalBlock", true,
                "Let players carrying restricted items (metal etc.) use portals. When off, portals still refuse them " +
                "as in the unmodded game, and the toll only applies where the game lets items through.");

            LossFraction = Config.Bind("2 - Toll", "LossFraction", 0.5f,
                new ConfigDescription("Share of each restricted item type destroyed per portal trip. 0 = nothing, 0.5 = half, 1 = everything.",
                    new AcceptableValueRange<float>(0f, 1f)));
            RoundingMode = Config.Bind("2 - Toll", "Rounding", Rounding.Up,
                "What to do when the loss is not a whole number (for example half of 5). " +
                "Up: lose 3. Down: lose 2. Nearest: closest whole number, halves go up. " +
                "Random: lose 2 or 3 by chance, so the average matches LossFraction exactly.");
            FreeAllowance = Config.Bind("2 - Toll", "FreeAllowance", 0,
                new ConfigDescription("This many items of each type pass untouched; the toll is taken only from the rest. 0 = toll everything.",
                    new AcceptableValueRange<int>(0, 9999)));
            ItemOverrides = Config.Bind("2 - Toll", "ItemOverrides", "",
                "Loss fraction for single items, as a comma separated list of Name:Fraction. " +
                "Example: IronScrap:0.25, DragonEgg:0, BlackMetal:1. Use prefab names (the names the spawn command uses). " +
                "0 makes an item toll free. Items the game normally lets through can be listed too, and are then tolled. " +
                "A value set in the '" + ItemSection + "' section wins over this list.");

            BackpackItems = Config.Bind("2 - Toll", "BackpackItems", BackpackMode.Toll,
                "Restricted items inside backpacks (Adventure Backpacks, Smoothbrain Backpacks). " +
                "Toll: counted and tolled with everything else. Block: the portal refuses you, as in the unmodded game. " +
                "Ignore: not counted (Portal Toll 1.3.0 behaviour).");

            TollStonePortals = Config.Bind("3 - Free portals", "TollStonePortals", true,
                "Charge the toll at stone portals, which let everything through in the unmodded game. " +
                "When off, portals of that kind are free whatever the '" + PortalSection + "' section says.");
            TollTeleportAllWorlds = Config.Bind("3 - Free portals", "TollTeleportAllWorlds", true,
                "Charge the toll in worlds with the 'teleport all' modifier, where the unmodded game lets everything through.");

            Message = Config.Bind("4 - Message", "Message", MessageMode.Center,
                "Where to show what the portal took. Center: large text mid screen. TopLeft: small text top left. Off: no message.");
            MessageText = Config.Bind("4 - Message", "MessageText", "The portal consumed {0}",
                "Text of the message. {0} is replaced by the list of lost items.");

            ParseOverrides();
            ItemOverrides.SettingChanged += (_, __) => ParseOverrides();
            new Harmony(Guid).PatchAll(typeof(Patches));
        }

        private static void ParseOverrides()
        {
            var parsed = new Dictionary<string, float>();
            foreach (string entry in ItemOverrides.Value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = entry.Split(':');
                float fraction;
                if (parts.Length != 2 || parts[0].Trim().Length == 0 ||
                    !float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out fraction))
                {
                    Log.LogWarning("ItemOverrides: skipped '" + entry.Trim() + "', expected Name:Fraction such as IronScrap:0.25");
                    continue;
                }
                parsed[parts[0].Trim().ToLowerInvariant()] = Mathf.Clamp01(fraction);
            }
            overrides = parsed;
        }

        // Adds a setting for every restricted item in the game's item list, including items from other mods.
        // Safe to call repeatedly; items that already have a setting are skipped.
        internal static void RegisterItemSettings()
        {
            if (instance == null || ObjectDB.instance == null) return;
            ConfigFile config = instance.Config;
            bool saveOnSet = config.SaveOnConfigSet;
            config.SaveOnConfigSet = false;
            int added = 0;
            try
            {
                foreach (GameObject prefab in ObjectDB.instance.m_items)
                {
                    if (prefab == null) continue;
                    ItemDrop drop = prefab.GetComponent<ItemDrop>();
                    if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null) continue;
                    ItemDrop.ItemData.SharedData shared = drop.m_itemData.m_shared;
                    if (shared.m_teleportable || shared.m_toolTier >= 1000) continue;
                    string key = prefab.name.ToLowerInvariant();
                    if (itemEntries.ContainsKey(key)) continue;
                    string shown = Localization.instance != null ? Localization.instance.Localize(shared.m_name) : shared.m_name;
                    itemEntries[key] = config.Bind(ItemSection, prefab.name, -1f,
                        new ConfigDescription(shown + ": share destroyed per portal trip. -1 = use LossFraction, 0 = toll free, 1 = everything.",
                            new AcceptableValueRange<float>(-1f, 1f)));
                    added++;
                }
            }
            catch (Exception e)
            {
                Log.LogWarning("Could not create item settings: " + e);
            }
            finally
            {
                config.SaveOnConfigSet = saveOnSet;
            }
            if (added > 0)
            {
                config.Save();
                Log.LogInfo("Added settings for " + added + " restricted items");
            }
        }

        // Adds a setting for every portal type in the game's prefab list, including portals from other mods.
        // Safe to call repeatedly; portals that already have a setting are skipped.
        internal static void RegisterPortalSettings()
        {
            if (instance == null || ZNetScene.instance == null) return;
            ConfigFile config = instance.Config;
            bool saveOnSet = config.SaveOnConfigSet;
            config.SaveOnConfigSet = false;
            int added = 0;
            try
            {
                foreach (GameObject prefab in ZNetScene.instance.m_prefabs)
                {
                    if (prefab == null || prefab.GetComponent<TeleportWorld>() == null) continue;
                    if (BindPortal(config, prefab.name)) added++;
                }
            }
            catch (Exception e)
            {
                Log.LogWarning("Could not create portal settings: " + e);
            }
            finally
            {
                config.SaveOnConfigSet = saveOnSet;
            }
            if (added > 0)
            {
                config.Save();
                Log.LogInfo("Added settings for " + added + " portal types");
            }
        }

        private static bool BindPortal(ConfigFile config, string prefabName)
        {
            string key = prefabName.ToLowerInvariant();
            if (key.Length == 0 || portalEntries.ContainsKey(key)) return false;
            portalEntries[key] = config.Bind(PortalSection, prefabName, 1f,
                new ConfigDescription("Toll multiplier at this kind of portal. 1 = normal toll, 0.5 = half, 0 = free, 2 = double. " +
                    "It scales every item's rate, and a rate can never go above 1 (everything).",
                    new AcceptableValueRange<float>(0f, 10f)));
            return true;
        }

        // Prefab name of a placed portal: the object's name without Unity's "(Clone)" suffix.
        internal static string PortalName(TeleportWorld portal)
        {
            string name = portal.gameObject.name;
            int cut = name.IndexOf("(Clone)", StringComparison.Ordinal);
            if (cut >= 0) name = name.Substring(0, cut);
            return name.Trim();
        }

        // Toll multiplier for this portal. A portal type seen for the first time gets its setting here.
        internal static float MultiplierFor(TeleportWorld portal)
        {
            if (portal == null) return 1f;
            string name = PortalName(portal);
            ConfigEntry<float> entry;
            if (!portalEntries.TryGetValue(name.ToLowerInvariant(), out entry))
            {
                if (instance == null || !BindPortal(instance.Config, name)) return 1f;
                entry = portalEntries[name.ToLowerInvariant()];
            }
            return Mathf.Max(0f, entry.Value);
        }

        // Loss fraction for this item, or 0 when it is not tolled.
        internal static float FractionFor(ItemDrop.ItemData item)
        {
            // Never toll a container: taking it would destroy everything inside.
            if (IsAltered(item) || BackpackAccess.InventoryOf(item) != null) return 0f;
            float fraction;
            ConfigEntry<float> entry;
            if (item.m_dropPrefab != null && itemEntries.TryGetValue(item.m_dropPrefab.name.ToLowerInvariant(), out entry) && entry.Value >= 0f)
                return entry.Value;
            if (overrides.Count > 0)
            {
                if (item.m_dropPrefab != null && overrides.TryGetValue(item.m_dropPrefab.name.ToLowerInvariant(), out fraction)) return fraction;
                if (overrides.TryGetValue(item.m_shared.m_name.ToLowerInvariant(), out fraction)) return fraction;
            }
            return IsRestricted(item) ? LossFraction.Value : 0f;
        }

        // Whether the item's prefab is teleportable. Backpack mods switch the flag off on their own copy when the backpack holds metal.
        private static bool PrefabTeleportable(ItemDrop.ItemData item)
        {
            if (item.m_dropPrefab != null && ObjectDB.instance != null)
            {
                GameObject prefab = ObjectDB.instance.GetItemPrefab(item.m_dropPrefab.name);
                ItemDrop drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
                if (drop != null && drop.m_itemData != null && drop.m_itemData.m_shared != null) return drop.m_itemData.m_shared.m_teleportable;
            }
            return item.m_shared.m_teleportable;
        }

        // An item the unmodded game keeps from portals (metal, eggs...).
        internal static bool IsRestricted(ItemDrop.ItemData item) { return !PrefabTeleportable(item); }

        // A container some mod marked as not teleportable at runtime, because of what is inside it.
        internal static bool IsAltered(ItemDrop.ItemData item) { return !item.m_shared.m_teleportable && PrefabTeleportable(item); }

        private static Carried Describe(ItemDrop.ItemData item, bool inBackpack)
        {
            return new Carried
            {
                InBackpack = inBackpack,
                Restricted = IsRestricted(item),
                Forbidden = item.m_shared.m_toolTier >= 1000,
                Altered = IsAltered(item),
                // Backpacks inside backpacks are not read, so they count as unknown containers.
                IsSupportedBackpack = !inBackpack && BackpackAccess.InventoryOf(item) != null,
            };
        }

        // Everything the player carries: pockets first, then the contents of supported backpacks (also in Ignore mode,
        // so forbidden items inside still keep the portal shut).
        // stacks lists the same items in the same order, with the inventory each one is in.
        internal static List<Carried> Scan(Player player, out List<(Inventory inv, ItemDrop.ItemData item)> stacks)
        {
            var carried = new List<Carried>();
            stacks = new List<(Inventory, ItemDrop.ItemData)>();
            Inventory pockets = player.GetInventory();
            var backpacks = new List<Inventory>();
            foreach (ItemDrop.ItemData item in pockets.GetAllItems())
            {
                carried.Add(Describe(item, false));
                stacks.Add((pockets, item));
                Inventory inside = BackpackAccess.InventoryOf(item);
                if (inside != null && inside != pockets && !backpacks.Contains(inside)) backpacks.Add(inside);
            }
            foreach (Inventory backpack in backpacks)
            {
                foreach (ItemDrop.ItemData item in backpack.GetAllItems())
                {
                    carried.Add(Describe(item, true));
                    stacks.Add((backpack, item));
                }
            }
            return carried;
        }

        // Whether this inventory is inside a supported backpack the player carries in their pockets.
        internal static bool IsCarriedBackpack(Player player, Inventory inventory)
        {
            foreach (ItemDrop.ItemData item in player.GetInventory().GetAllItems())
            {
                if (BackpackAccess.InventoryOf(item) == inventory) return true;
            }
            return false;
        }

        internal static int LossFor(int total, float fraction)
        {
            return TollRules.Loss(total, fraction, FreeAllowance.Value, RoundingMode.Value, () => UnityEngine.Random.value);
        }

        internal static void ChargeToll(Player player, TeleportWorld portal)
        {
            if (!TollStonePortals.Value && portal != null && portal.m_allowAllItems) return;
            if (!TollTeleportAllWorlds.Value && ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(GlobalKeys.TeleportAll)) return;
            float multiplier = MultiplierFor(portal);
            if (multiplier <= 0f) return;

            List<(Inventory inv, ItemDrop.ItemData item)> stacks;
            List<Carried> carried = Scan(player, out stacks);
            BackpackMode mode = BackpackItems.Value;
            Inventory pockets = player.GetInventory();
            var byName = new Dictionary<string, List<(Inventory inv, ItemDrop.ItemData item)>>();
            var fractions = new Dictionary<string, float>();
            var order = new List<string>();
            for (int s = 0; s < stacks.Count; s++)
            {
                var stack = stacks[s];
                if (!TollRules.Tolls(carried[s], mode)) continue;
                float fraction = FractionFor(stack.item);
                if (fraction <= 0f) continue;
                string name = stack.item.m_shared.m_name;
                if (!byName.ContainsKey(name))
                {
                    byName[name] = new List<(Inventory, ItemDrop.ItemData)>();
                    fractions[name] = Mathf.Clamp01(fraction * multiplier);
                    order.Add(name);
                }
                byName[name].Add(stack);
            }
            if (order.Count == 0) return;

            var lost = new List<string>();
            foreach (string name in order)
            {
                List<(Inventory inv, ItemDrop.ItemData item)> group = byName[name];
                var counts = new List<int>();
                int total = 0;
                foreach (var stack in group) { counts.Add(stack.item.m_stack); total += stack.item.m_stack; }
                int[] take = TollRules.Take(LossFor(total, fractions[name]), counts);
                int removed = 0;
                // Pockets come first in the list, so they are emptied before backpacks.
                for (int i = 0; i < group.Count; i++)
                {
                    if (take[i] <= 0) continue;
                    var stack = group[i];
                    if (stack.inv == pockets && take[i] >= stack.item.m_stack && stack.item.m_equipped) player.UnequipItem(stack.item, false);
                    if (stack.inv.RemoveItem(stack.item, take[i])) removed += take[i];
                }
                if (removed > 0) lost.Add(removed + " " + Localization.instance.Localize(name));
            }
            if (lost.Count == 0) return;

            string list = string.Join(", ", lost);
            string text = MessageText.Value.Contains("{0}") ? MessageText.Value.Replace("{0}", list) : MessageText.Value + " " + list;
            Log.LogInfo(text);
            if (Message.Value == MessageMode.Off) return;
            player.Message(Message.Value == MessageMode.TopLeft ? MessageHud.MessageType.TopLeft : MessageHud.MessageType.Center, text);
        }
    }

    internal static class Patches
    {
        // Lift the "you carry metal" block for the player's own inventory and their supported backpacks.
        // Runs first so other mods' checks run after it and can still refuse the trip. Other inventories keep the game's answer.
        [HarmonyPatch(typeof(Inventory), nameof(Inventory.IsTeleportable))]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.First)]
        private static void AllowRestrictedItems(Inventory __instance, ref bool __result)
        {
            if (__result || !Plugin.Enabled.Value || !Plugin.LiftPortalBlock.Value) return;
            Player player = Player.m_localPlayer;
            if (player == null || __instance == null) return;
            try
            {
                List<(Inventory inv, ItemDrop.ItemData item)> stacks;
                if (__instance == player.GetInventory())
                {
                    __result = TollRules.CanPass(Plugin.Scan(player, out stacks), Plugin.BackpackItems.Value);
                    return;
                }
                if (Plugin.BackpackItems.Value == BackpackMode.Block || !Plugin.IsCarriedBackpack(player, __instance)) return;
                var inside = new List<Carried>();
                foreach (ItemDrop.ItemData item in __instance.GetAllItems())
                {
                    inside.Add(new Carried
                    {
                        InBackpack = true,
                        Restricted = Plugin.IsRestricted(item),
                        Forbidden = item.m_shared.m_toolTier >= 1000,
                        Altered = Plugin.IsAltered(item),
                    });
                }
                __result = TollRules.CanPass(inside, Plugin.BackpackItems.Value);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Portal check failed: " + e);
            }
        }

        // The item list is filled in stages (game, then other mods), so look again at each stage.
        [HarmonyPatch(typeof(ObjectDB), "Awake")]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void AfterObjectDBAwake() { Plugin.RegisterItemSettings(); }

        [HarmonyPatch(typeof(ObjectDB), nameof(ObjectDB.CopyOtherDB))]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void AfterCopyOtherDB() { Plugin.RegisterItemSettings(); }

        [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
        [HarmonyPostfix]
        private static void AfterPlayerSpawned()
        {
            Plugin.RegisterItemSettings();
            Plugin.RegisterPortalSettings();
        }

        // Other mods add their portals to the prefab list around this point; the spawn hook above catches late ones.
        [HarmonyPatch(typeof(ZNetScene), "Awake")]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void AfterZNetSceneAwake() { Plugin.RegisterPortalSettings(); }

        [HarmonyPatch(typeof(TeleportWorld), nameof(TeleportWorld.Teleport))]
        [HarmonyPrefix]
        private static void BeforePortalTeleport(TeleportWorld __instance)
        {
            Plugin.ActivePortal = __instance;
        }

        [HarmonyPatch(typeof(TeleportWorld), nameof(TeleportWorld.Teleport))]
        [HarmonyFinalizer]
        private static void AfterPortalTeleport()
        {
            Plugin.ActivePortal = null;
        }

        // Charge only when a portal actually started the teleport (TeleportTo returns false on cooldown etc.).
        [HarmonyPatch(typeof(Player), nameof(Player.TeleportTo))]
        [HarmonyPostfix]
        private static void AfterTeleportTo(Player __instance, bool __result)
        {
            if (!__result || Plugin.ActivePortal == null || !Plugin.Enabled.Value) return;
            if (__instance != Player.m_localPlayer) return;
            try
            {
                Plugin.ChargeToll(__instance, Plugin.ActivePortal);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Toll failed: " + e);
            }
        }
    }
}
