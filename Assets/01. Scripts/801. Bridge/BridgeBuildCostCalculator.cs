using System.Collections.Generic;

namespace WeGotOne
{
    public static class BridgeBuildCostCalculator
    {
        public static bool TryCreateConsumePlan(
            BridgeRef bridgeRef,
            IEnumerable<KeyValuePair<int, int>> inventoryCounts,
            IEnumerable<ItemRef> items,
            out IReadOnlyDictionary<int, int> consumePlan)
        {
            consumePlan = null;

            if (bridgeRef == null ||
                bridgeRef.RequiredValue <= 0 ||
                inventoryCounts == null ||
                items == null)
            {
                return false;
            }

            var itemBuildValues = new List<KeyValuePair<int, int>>();
            foreach (ItemRef item in items)
            {
                if (item == null)
                {
                    return false;
                }

                itemBuildValues.Add(new KeyValuePair<int, int>(item.ItemId, item.BuildValue));
            }

            return BridgeBuildCostPolicy.TryCreateConsumePlan(
                bridgeRef.RequiredValue,
                bridgeRef.MinimumRequirements,
                inventoryCounts,
                itemBuildValues,
                out consumePlan);
        }
    }
}
