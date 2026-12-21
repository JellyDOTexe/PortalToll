using System;
using System.Collections.Generic;

namespace PortalToll
{
    public enum Rounding { Up, Down, Nearest, Random }

    // What happens to restricted items inside backpacks from supported backpack mods.
    public enum BackpackMode { Toll, Block, Ignore }

    // One item the player carries, as far as the portal rules care.
    public struct Carried
    {
        public bool InBackpack;          // found inside a backpack's inventory
        public bool Restricted;          // the item's prefab is not teleportable (what the unmodded game blocks)
        public bool Forbidden;           // tool tier 1000+: never allowed through
        public bool Altered;             // teleport flag switched off at runtime: some mod's container holding restricted items
        public bool IsSupportedBackpack; // a backpack whose contents Portal Toll can read
    }

    // Toll and portal rules that need neither Unity nor the game, so they can be unit tested.
    public static class TollRules
    {
        // Items lost from a total of this type. The small offsets keep float error from turning an exact half into one extra item.
        public static int Loss(int total, float fraction, int freeAllowance, Rounding mode, Func<double> random)
        {
            int taxable = total - freeAllowance;
            if (taxable <= 0 || fraction <= 0f) return 0;
            double exact = taxable * (double)fraction;
            int loss;
            switch (mode)
            {
                case Rounding.Down: loss = (int)Math.Floor(exact + 0.0001); break;
                case Rounding.Nearest: loss = (int)Math.Floor(exact + 0.5001); break;
                case Rounding.Random:
                    loss = (int)Math.Floor(exact + 0.0001);
                    if (random() < exact - loss) loss++;
                    break;
                default: loss = (int)Math.Ceiling(exact - 0.0001); break;
            }
            return Math.Max(0, Math.Min(loss, taxable));
        }

        // How much to take from each stack, in order, so the first stacks are emptied first.
        public static int[] Take(int loss, IReadOnlyList<int> stacks)
        {
            var take = new int[stacks.Count];
            int left = loss;
            for (int i = 0; i < stacks.Count && left > 0; i++)
            {
                take[i] = Math.Min(Math.Max(0, stacks[i]), left);
                left -= take[i];
            }
            return take;
        }

        // Whether this item pays the toll. Ignore mode leaves backpack contents alone.
        public static bool Tolls(Carried item, BackpackMode mode)
        {
            return !(item.InBackpack && mode == BackpackMode.Ignore);
        }

        // Whether a player carrying these items (backpack contents included) may use a portal.
        public static bool CanPass(IEnumerable<Carried> items, BackpackMode mode)
        {
            foreach (Carried item in items)
            {
                if (item.Forbidden) return false;
                if (item.Altered && !item.IsSupportedBackpack) return false;
                if (mode == BackpackMode.Block && item.InBackpack && item.Restricted) return false;
            }
            return true;
        }
    }
}
