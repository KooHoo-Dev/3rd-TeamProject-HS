using System.Collections.Generic;
using UnityEngine;

namespace WeGotOne
{
    public class WorldItemRegistry: SceneSingleton<WorldItemRegistry>
    {
        private const string PlankGroupName = "Plank Group";

        private readonly WorldItemIdPolicy<WorldItem> idPolicy = new WorldItemIdPolicy<WorldItem>();

        public IReadOnlyDictionary<int, WorldItem> WorldItems => idPolicy.WorldItems;
        public IEnumerable<int> FixedWorldItemIds => idPolicy.FixedWorldItemIds;

        protected override void Awake()
        {
            base.Awake();
            RegisterFixedPlanks();
        }

        public bool TryGetWorldItem(int worldItemId, out WorldItem worldItem)
        {
            return idPolicy.TryGetWorldItem(worldItemId, out worldItem);
        }

        public bool IsFixedWorldItem(int worldItemId)
        {
            return idPolicy.IsFixedWorldItem(worldItemId);
        }

        public bool RegisterNewDynamic(WorldItem worldItem, out int worldItemId)
        {
            if (idPolicy.RegisterNewDynamic(worldItem, out worldItemId) == false)
                return false;

            worldItem.AssignWorldItemId(worldItemId);
            return true;
        }

        public bool RegisterDynamic(WorldItem worldItem, int worldItemId)
        {
            if (idPolicy.IsFixedWorldItem(worldItemId))
            {
                Debug.LogError($"[WorldItemRegistry] 고정 WorldItemId를 동적으로 등록할 수 없습니다: {worldItemId}");
                return false;
            }

            if (idPolicy.RegisterDynamic(worldItem, worldItemId) == false)
            {
                Debug.LogError($"[WorldItemRegistry] WorldItemId가 이미 등록되어 있습니다: {worldItemId}");
                return false;
            }

            worldItem.AssignWorldItemId(worldItemId);
            return true;
        }

        public bool UnregisterDynamic(int worldItemId, out WorldItem worldItem)
        {
            if (idPolicy.UnregisterDynamic(worldItemId, out worldItem) == false)
                return false;

            worldItem.AssignWorldItemId(-1);
            return true;
        }

        private void RegisterFixedPlanks()
        {
            GameObject plankGroup = GameObject.Find(PlankGroupName);
            if (plankGroup == null)
            {
                Debug.LogError($"[WorldItemRegistry] '{PlankGroupName}'을 찾을 수 없습니다.");
                return;
            }

            int nextFixedWorldItemId = 0;
            RegisterFixedPlanksRecursively(plankGroup.transform, ref nextFixedWorldItemId);
            idPolicy.CompleteFixedRegistration(nextFixedWorldItemId);
        }

        private void RegisterFixedPlanksRecursively(Transform parent, ref int nextFixedWorldItemId)
        {
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (child.TryGetComponent<Plank>(out _) && child.TryGetComponent(out WorldItem worldItem))
                {
                    int worldItemId = nextFixedWorldItemId++;
                    idPolicy.RegisterFixed(worldItem, worldItemId);
                    worldItem.AssignWorldItemId(worldItemId);
                }
                else if (child.TryGetComponent<Plank>(out _))
                {
                    Debug.LogError($"[WorldItemRegistry] 고정 Plank에 WorldItem이 없습니다: {child.name}");
                    nextFixedWorldItemId++;
                }
                RegisterFixedPlanksRecursively(child, ref nextFixedWorldItemId);
            }
        }
    }
}
