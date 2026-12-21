# Backpack Toll Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Restricted items inside Adventure Backpacks and Smoothbrain Backpacks backpacks are tolled (or blocked, or ignored, per a new `BackpackItems` setting), and Portal Toll stops opening the portal for inventories it can't see.

**Architecture:** Unity-free rules (rounding, splitting a loss across stacks, the "may this player pass" decision) move into `src/Core/` and are unit tested with xunit, following the `vrykolathas/tests` pattern of compiling core files straight into the test project. The game layer reaches both backpack mods through their public APIs by reflection (`BackpackAccess.cs`), and `Plugin.cs` uses the core rules for both the portal block and the toll.

**Tech Stack:** C# netstandard2.1, BepInEx 5, Harmony; xunit on net8.0 for tests. Build with `~/.dotnet/dotnet` (dotnet is not on PATH).

**Spec:** `docs/superpowers/specs/2026-12-21-backpack-toll-design.md`

## Global Constraints

- New setting: section `2 - Toll`, key `BackpackItems`, enum `BackpackMode { Toll, Block, Ignore }`, default `Toll`.
- Toll mode: pockets and backpacks are totalled per item type. The toll is taken from pockets first, then from backpacks in the order the adapters return them.
- No hard dependency on either backpack mod. Find each by plugin GUID in `BepInEx.Bootstrap.Chainloader.PluginInfos`: Adventure Backpacks `vapok.mods.adventurebackpacks` (type `AdventureBackpacks.API.ABAPI`), Smoothbrain `org.bepinex.plugins.backpacks` (type `Backpacks.API`). Resolve each type from *that plugin's* assembly, because other mods ship stub `Backpacks.API` classes.
- Never toll an item that is itself a backpack (a supported one, or any item whose teleport flag was changed at runtime). Destroying a backpack destroys everything in it.
- Version 1.4.0 (csproj `Version`, `BepInPlugin`, manifest.json, CHANGELOG).

## Key facts from recon (Adventure Backpacks 2.4.6, Smoothbrain Backpacks 1.3.8)

- Both mods clone a backpack item's `m_shared` and set `m_teleportable = innerInventory.IsTeleportable()`. Today our postfix answers `true` for *every* inventory, which is the leak.
- Adventure Backpacks also has a postfix on `Inventory.IsTeleportable` for the player's inventory that returns false when a backpack holds restricted items.
- APIs: `ABAPI.GetBackpackInventory(ItemData) : Inventory` (null if not a backpack). Smoothbrain has `Backpacks.API.GetAllBackpackInventories(Inventory) : List<Inventory>`, which iterates `inventory.m_inventory`. To ask about one item, pass a probe `new Inventory("probe", null, 1, 1)` whose public `m_inventory` field is set to a one-item list. Don't call `AddItem`, so nothing is mutated.
- **"Altered"** means an item whose runtime `m_shared.m_teleportable` is false while its prefab's (`ObjectDB.instance.GetItemPrefab(item.m_dropPrefab.name)`) is true. That's how any container mod marks a backpack holding metal, and it's the fail-safe signal for unknown mods.

## Review Focus

1. **A full Smoothbrain or AB backpack in Toll mode must never be destroyed by the toll.** Covered by `Classify` tests: altered and supported-backpack items are never toll targets.
2. **An unknown container mod must keep the portal shut in every mode**, both when it changes its item's teleport flag (covered by `CanPass_AlteredItem_Blocks`) and when it runs its own postfix that returns false (our postfix runs first, so it can't overwrite that answer).
3. **Forbidden items (tool tier 1000+) inside a backpack must still block, in Ignore mode too.** Covered by `CanPass_ForbiddenInBackpack_Blocks`, plus our lift of a backpack inventory running `CanPass` over that inventory's own items (Task 2 Step 3). Check it in game in step 6(d).
4. **Toll counting across pockets and backpack must not double-round.** One total per item type. Covered by `Take_SpillsFromPocketsIntoBackpack`.
5. **Ignore mode must restore 1.3.0 behaviour even with a supported backpack full of metal.** Covered by `CanPass_IgnoreMode_SupportedBackpackPasses`.

---

### Task 1: Core rules and test project

**Files:**
- Create: `src/Core/TollRules.cs` (namespace `PortalToll`, no `UnityEngine`/Valheim references)
- Modify: `src/PortalToll.csproj`: exclude `../tests/**`. The SDK globbing only covers `src/**`, so just make sure `src/Core` compiles.
- Create: `tests/PortalToll.Tests/PortalToll.Tests.csproj` (copy the shape of `../vrykolathas/tests/Vrykolathas.Tests/Vrykolathas.Tests.csproj`; `<Compile Include="../../src/Core/**/*.cs" />`)
- Create: `tests/PortalToll.Tests/TollRulesTests.cs`
- Modify: `.gitignore`: add `bin/` and `obj/` under tests, if not already covered.

**Interfaces (Produces):**
```csharp
public enum Rounding { Up, Down, Nearest, Random }          // moved from Plugin.cs
public enum BackpackMode { Toll, Block, Ignore }
public struct Carried {
    public bool InBackpack;   // found inside a backpack's inventory
    public bool Restricted;   // prefab is non-teleportable (what vanilla blocks)
    public bool Forbidden;    // tool tier >= 1000
    public bool Altered;      // runtime teleport flag false, prefab flag true (container holding metal)
    public bool IsSupportedBackpack; // a backpack whose inventory we can read
}
public static class TollRules {
    public static int Loss(int total, float fraction, int freeAllowance, Rounding mode, Func<double> random);
    public static int[] Take(int loss, IReadOnlyList<int> stacks); // per-stack amounts, in order, sum == min(loss, sum(stacks))
    public static bool CanPass(IEnumerable<Carried> items, BackpackMode mode);
}
```
`Loss` is today's `Plugin.LossFor`, ported to `System.Math`. Keep the ±0.0001 offsets, and `Random` uses `random() < exact - floor`.
`CanPass` rules, in order: any `Forbidden` → false. Any `Altered && !IsSupportedBackpack` → false. If mode is `Block`, any `InBackpack && Restricted` → false. Otherwise true. (The caller doesn't pass backpack contents in Ignore mode.)

- [ ] **Step 1: Write the failing tests** in `TollRulesTests.cs`:
  - `Loss_UpRoundsAgainstPlayer`: `Loss(5, 0.5f, 0, Up, ()=>0)` == 3; `Loss(1, 0.5f, 0, Up, ()=>0)` == 1; `Loss(20, 0.5f, 0, Up, ()=>0)` == 10.
  - `Loss_Down_Nearest`: `Loss(5,0.5f,0,Down,…)` == 2; `Loss(5,0.5f,0,Nearest,…)` == 3; `Loss(5,0.3f,0,Nearest,…)` == 2.
  - `Loss_Random`: `Loss(5,0.5f,0,Random,()=>0.9)` == 2; `()=>0.1` → 3.
  - `Loss_FreeAllowance`: `Loss(10,0.5f,4,Up,…)` == 3; `Loss(3,0.5f,4,Up,…)` == 0.
  - `Take_SpillsFromPocketsIntoBackpack`: `Take(10, new[]{4, 3, 20})` == `{4, 3, 3}`.
  - `Take_LossLargerThanStacks`: `Take(50, new[]{4, 3})` == `{4, 3}`.
  - `CanPass_RestrictedInPockets_Passes` (Toll) → true.
  - `CanPass_ForbiddenInBackpack_Blocks`: `{InBackpack, Forbidden}` → false in Toll and Ignore.
  - `CanPass_AlteredItem_Blocks`: `{Altered}` → false in all three modes.
  - `CanPass_BlockMode_RestrictedInBackpack_Blocks` → false; same item in Toll → true.
  - `CanPass_IgnoreMode_SupportedBackpackPasses`: `{Altered, IsSupportedBackpack}` in Ignore → true.
- [ ] **Step 2:** Run `~/.dotnet/dotnet test tests/PortalToll.Tests`. Expected: build FAIL (`TollRules` not defined).
- [ ] **Step 3:** Implement `src/Core/TollRules.cs` as specified. Delete `Rounding` from `Plugin.cs`, and make `Plugin.LossFor` call `TollRules.Loss(total, fraction, FreeAllowance.Value, RoundingMode.Value, () => UnityEngine.Random.value)`.
- [ ] **Step 4:** Run `~/.dotnet/dotnet test tests/PortalToll.Tests`. Expected: all pass. Then run `cd src && ~/.dotnet/dotnet build -c Release`. Expected: 0 errors.
- [ ] **Step 5:** Commit: `git add src tests .gitignore && git commit -m "Move toll rules into a Unity-free core with tests"`.

### Task 2: Backpack access, portal block and toll

**Files:**
- Create: `src/BackpackAccess.cs`
- Modify: `src/Plugin.cs`

**Interfaces:**
- Consumes: `TollRules`, `Carried`, `BackpackMode` from Task 1.
- Produces:
```csharp
internal static class BackpackAccess {
    internal static void Init();                          // call from Awake after Chainloader; logs which mods were found
    internal static Inventory InventoryOf(ItemData item); // AB first, then Smoothbrain probe; null if not a supported backpack; swallows+logs reflection errors once
}
// Plugin:
internal static ConfigEntry<BackpackMode> BackpackItems;
internal static bool IsAltered(ItemDrop.ItemData item);       // prefab flag true && runtime flag false
internal static bool IsRestricted(ItemDrop.ItemData item);    // prefab flag false (fallback: runtime flag) — replaces m_shared.m_teleportable in FractionFor
internal static List<Carried> Scan(Player player, out List<(Inventory inv, ItemDrop.ItemData item)> stacks);
```
`Init` resolves the methods with `AccessTools.Method` on the type from `Chainloader.PluginInfos[guid].Instance.GetType().Assembly`. Use lazy init on first call if `Awake` ran before the backpack plugins loaded. Add `[BepInDependency(guid, SoftDependency)]` for both GUIDs so they load first.

`Scan` walks the pocket inventory, then (unless mode is `Ignore`) each supported backpack's inventory, and returns one `Carried` per item. It also returns the item stacks in the same order (pockets first) for the toll to remove from.

- [ ] **Step 1:** Add the `BackpackItems` config entry in `2 - Toll`. Description: "Restricted items inside backpacks (Adventure Backpacks, Smoothbrain Backpacks). Toll: counted and tolled with everything else. Block: the portal refuses you, as in the unmodded game. Ignore: not counted (Portal Toll 1.3.0 behaviour)."
- [ ] **Step 2:** Implement `BackpackAccess` and `Scan`/`IsAltered`/`IsRestricted`. `FractionFor` returns 0 for any item where `IsAltered(item)` or `BackpackAccess.InventoryOf(item) != null`.
- [ ] **Step 3:** Rewrite `AllowRestrictedItems` with `[HarmonyPriority(Priority.First)]`, so that postfixes from other mods run after ours and can still refuse the trip. Keep the `Enabled`/`LiftPortalBlock` guards, and if `__result` is already true, leave it. Otherwise:
  - `__instance` is `Player.m_localPlayer.GetInventory()` → `__result = TollRules.CanPass(Scan(...), BackpackItems.Value)`.
  - `__instance` is the inventory of a supported backpack the local player carries (reference-equal to `BackpackAccess.InventoryOf(item)` for a pocket item) and the mode is not `Block` → `__result = CanPass` over that inventory's items, treated as pocket items. That way Adventure Backpacks' own check and Smoothbrain's teleport flag both come out "may pass" by their own logic, and a forbidden item inside still refuses.
  - Any other inventory → unchanged (the vanilla answer).
  None of `Scan`/`InventoryOf`/`CanPass` may call `Inventory.IsTeleportable` (that would recurse).
- [ ] **Step 4:** Rewrite `ChargeToll` over `Scan`'s stacks. Total per item name across all stacks with fraction > 0. Compute `Loss` once per name. Use `TollRules.Take` over that name's stack counts (in order) and remove each amount with `stack.inv.RemoveItem(item, n)`. Only unequip when the stack is in the pocket inventory. The message is unchanged.
- [ ] **Step 5:** Run `cd src && ~/.dotnet/dotnet build -c Release && cd .. && ~/.dotnet/dotnet test tests/PortalToll.Tests`. Expected: 0 errors, and all tests pass.
- [ ] **Step 6:** In-game check in `../../testenv-portaltoll`. Copy the built dll there, plus Adventure Backpacks 2.4.6 from `../../staging`, and on a second pass Smoothbrain 1.3.8. For each mod:
  - (a) 20 iron in pockets → 10 left.
  - (b) 10 iron in pockets + 10 in the backpack → 10 total remain. The pockets are emptied first, and the backpack itself survives.
  - (c) Block mode with iron in the backpack → portal refuses, with the vanilla message.
  - (d) Ignore mode → backpack iron untouched, pockets tolled; and with a forbidden item in the backpack, the portal still refuses.
  - (e) Neither backpack mod installed → (a) still works, and the log shows no reflection errors.
  Ask the user to run these if the game can't be launched from here.
- [ ] **Step 7:** Commit: `git add src/BackpackAccess.cs src/Plugin.cs && git commit -m "Toll, block or ignore restricted items in backpacks"`.

### Task 3: Release notes and version

**Files:** `src/Plugin.cs` (`BepInPlugin` version), `src/PortalToll.csproj`, `manifest.json`, `CHANGELOG.md`, `README.md`

- [ ] **Step 1:** Bump to 1.4.0. CHANGELOG `## 1.4.0` entries:
  - "Metal in backpacks (Adventure Backpacks, Smoothbrain Backpacks) now pays the toll. New `BackpackItems` setting: Toll, Block or Ignore."
  - "Backpacks and other containers from mods Portal Toll doesn't know about now block portals as in the unmodded game, instead of letting metal through."
- [ ] **Step 2:** README: replace the "modded backpacks" known issue with a "Backpacks" subsection under Config describing `BackpackItems` and the supported mods. Keep the existing casual tone.
- [ ] **Step 3:** Build Release, package `PortalToll-1.4.0.zip` the same way as 1.3.0 (`unzip -l PortalToll-1.3.0.zip` for layout), and verify with `unzip -l`.
- [ ] **Step 4:** Commit: `git commit -am "Portal Toll 1.4.0: backpack toll"`. Don't push or upload; the user decides on release.
