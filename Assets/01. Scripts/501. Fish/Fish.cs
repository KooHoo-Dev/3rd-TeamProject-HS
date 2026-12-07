using UnityEngine;
using HelloServer;
using WeGotOne.Fish_Interface;

namespace WeGotOne
{
    public class Fish : MonoBehaviour
    {
        private WorldItem worldItem;
        private FishStateManager stateManager;
        // 마지막으로 연출에 반영한 호스트 상태 이름
        private string appliedStateName;

        private void Awake()
        {
            worldItem = GetComponent<WorldItem>();
            stateManager = GetComponent<FishStateManager>();
        }

        public void ApplySnapshot(FishState state, bool applyImmediately)
        {
            transform.localScale = new Vector3(state.ScaleX, transform.localScale.y, transform.localScale.z);
            worldItem.ApplyTransformSnapshot(
                new Vector2(state.X, state.Y),
                Quaternion.Euler(0f, 0f, state.Angle),
                applyImmediately);

            // 상태 이름이 바뀐 순간에만 연출을 맞춘다. 막 나타난 물고기(applyImmediately)는 소리 없이 지금 상태만 맞춘다.
            if (stateManager != null && (applyImmediately || state.CurrentState != appliedStateName))
            {
                stateManager.ApplyRemoteState(state.CurrentState, playEnterSound: applyImmediately == false);
                appliedStateName = state.CurrentState;
            }
        }
    }
}
