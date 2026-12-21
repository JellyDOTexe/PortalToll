using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace PortalToll
{
    // Reads backpack inventories from supported backpack mods through their public APIs, without depending on them.
    internal static class BackpackAccess
    {
        internal const string AdventureBackpacksGuid = "vapok.mods.adventurebackpacks";
        internal const string SmoothbrainBackpacksGuid = "org.bepinex.plugins.backpacks";

        private static bool initialized;
        private static bool failed;
        private static MethodInfo abGetBackpackInventory;     // ABAPI.GetBackpackInventory(ItemData) : Inventory
        private static MethodInfo sbGetAllBackpackInventories; // Backpacks.API.GetAllBackpackInventories(Inventory) : List<Inventory>
        private static Inventory probe;
        private static readonly AccessTools.FieldRef<Inventory, List<ItemDrop.ItemData>> itemsOf =
            AccessTools.FieldRefAccess<Inventory, List<ItemDrop.ItemData>>("m_inventory");

        internal static void Init()
        {
            if (initialized) return;
            initialized = true;
            abGetBackpackInventory = Find(AdventureBackpacksGuid, "AdventureBackpacks.API.ABAPI", "GetBackpackInventory", typeof(ItemDrop.ItemData));
            sbGetAllBackpackInventories = Find(SmoothbrainBackpacksGuid, "Backpacks.API", "GetAllBackpackInventories", typeof(Inventory));
        }

        // Looks the API up in the plugin's own assembly: other mods ship stub classes with the same names.
        private static MethodInfo Find(string guid, string typeName, string method, Type argument)
        {
            BepInEx.PluginInfo info;
            if (!Chainloader.PluginInfos.TryGetValue(guid, out info) || info.Instance == null) return null;
            Type type = info.Instance.GetType().Assembly.GetType(typeName);
            MethodInfo found = type == null ? null : AccessTools.Method(type, method, new[] { argument });
            if (found == null)
                Plugin.Log.LogWarning(info.Metadata.Name + " found, but " + typeName + "." + method + " is missing. Its backpacks are not checked.");
            else
                Plugin.Log.LogInfo("Checking backpacks from " + info.Metadata.Name + " " + info.Metadata.Version);
            return found;
        }

        // The inventory inside this item when it is a backpack from a supported mod, otherwise null.
        internal static Inventory InventoryOf(ItemDrop.ItemData item)
        {
            if (item == null || failed) return null;
            Init();
            try
            {
                if (abGetBackpackInventory != null)
                {
                    var inventory = abGetBackpackInventory.Invoke(null, new object[] { item }) as Inventory;
                    if (inventory != null) return inventory;
                }
                if (sbGetAllBackpackInventories != null)
                {
                    // The API reads the inventory's item list directly, so a one item probe asks about this item alone.
                    if (probe == null) probe = new Inventory("PortalTollProbe", null, 1, 1);
                    itemsOf(probe) = new List<ItemDrop.ItemData> { item };
                    var inventories = sbGetAllBackpackInventories.Invoke(null, new object[] { probe }) as List<Inventory>;
                    if (inventories != null && inventories.Count > 0) return inventories[0];
                }
            }
            catch (Exception e)
            {
                failed = true;
                Plugin.Log.LogError("Reading backpacks failed, backpacks are no longer checked: " + e);
            }
            return null;
        }
    }
}
