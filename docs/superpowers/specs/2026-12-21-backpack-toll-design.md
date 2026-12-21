# Backpack toll — design

## Why
A player reports that metal inside a Vapok Adventure Backpacks backpack goes through portals without paying the toll. That makes portals a free way to move metal in bulk, which undoes the point of the mod: boats should stay the best way to ship metal. They also asked for Smoothbrain's Backpacks to be covered.

## What's broken today
- `AllowRestrictedItems` (postfix on `Inventory.IsTeleportable`) lifts the block for *every* inventory. Adventure Backpacks checks each backpack's inner inventory with `IsTeleportable`, so our lift tells it the metal is fine.
- `ChargeToll` only reads the player's own inventory.

## Goals
- Metal in worn or carried backpacks (Adventure Backpacks, Smoothbrain Backpacks) counts toward the toll.
- New setting `BackpackItems` in `2 - Toll`: `Toll` (default) / `Block` / `Ignore`.
  - Toll: pockets and backpacks are totalled per item type, so 10 iron in pockets plus 10 in a backpack is 20 iron and costs 10 at 0.5. The toll comes out of the pockets first, then the backpacks.
  - Block: the portal refuses a player whose backpacks hold restricted items, as in vanilla.
  - Ignore: the 1.3.0 behaviour (backpack contents are not tolled and not blocked).
- Fail safe: Portal Toll stops lifting the block for inventories other than the player's own. A backpack mod we don't support that blocks on its own keeps blocking.

## Non-goals
- Generic support for every container mod.
- A hard dependency on either backpack mod; both are reached by reflection and are optional.

## Approaches
1. **Per-mod adapters via reflection** (chosen): Smoothbrain through its public `Backpacks.API` (`GetAllBackpackInventories`), Adventure Backpacks through its `BackpackComponent.GetInventory()` on the equipped backpack and any backpack items. Small, testable, and gives a real toll.
2. Block-only: just stop lifting the block for backpack inventories. Simple, but it doesn't toll anything, so it is offered as the `Block` mode only.
3. Universal hook: record every inventory that gets an `IsTeleportable` call during the portal check. It depends on call order and caching inside other mods, so it's too fragile.

## Left to the builder
- Harmony priorities and how the lift is scoped, so the `Toll` mode still lets supported backpacks through.
- Exact reflection targets after checking the current Smoothbrain Backpacks build.
- README and CHANGELOG entries, and the version bump (1.4.0).
