using System;
using System.Collections.Generic;

namespace WeGotOne
{
    public sealed class WorldItemIdPolicy<T> where T : class
    {
        private readonly Dictionary<int, T> worldItems = new Dictionary<int, T>();
        private readonly HashSet<int> fixedWorldItemIds = new HashSet<int>();
        private int nextDynamicWorldItemId;

        public IReadOnlyDictionary<int, T> WorldItems => worldItems;
        public IEnumerable<int> FixedWorldItemIds => fixedWorldItemIds;

        public bool TryGetWorldItem(int worldItemId, out T worldItem)
        {
            return worldItems.TryGetValue(worldItemId, out worldItem);
        }

        public bool IsFixedWorldItem(int worldItemId)
        {
            return fixedWorldItemIds.Contains(worldItemId);
        }

        public void RegisterFixed(T worldItem, int worldItemId)
        {
            worldItems.Add(worldItemId, worldItem);
            fixedWorldItemIds.Add(worldItemId);
        }

        // Includes IDs skipped by the scene adapter when a fixed Plank has no WorldItem.
        public void CompleteFixedRegistration(int nextDynamicId)
        {
            nextDynamicWorldItemId = nextDynamicId;
        }

        public bool RegisterNewDynamic(T worldItem, out int worldItemId)
        {
            while (worldItems.ContainsKey(nextDynamicWorldItemId))
            {
                nextDynamicWorldItemId++;
            }

            worldItemId = nextDynamicWorldItemId;
            return RegisterDynamic(worldItem, worldItemId);
        }

        public bool RegisterDynamic(T worldItem, int worldItemId)
        {
            if (fixedWorldItemIds.Contains(worldItemId))
            {
                return false;
            }

            if (worldItems.TryGetValue(worldItemId, out T existing) &&
                !ReferenceEquals(existing, worldItem))
            {
                return false;
            }

            worldItems[worldItemId] = worldItem;
            nextDynamicWorldItemId = Math.Max(nextDynamicWorldItemId, worldItemId + 1);
            return true;
        }

        public bool UnregisterDynamic(int worldItemId, out T worldItem)
        {
            worldItem = null;
            if (fixedWorldItemIds.Contains(worldItemId) ||
                !worldItems.TryGetValue(worldItemId, out worldItem))
            {
                return false;
            }

            worldItems.Remove(worldItemId);
            return true;
        }
    }
}
