using UnityEngine;
using WeGotOne.Fish_Interface;

namespace WeGotOne
{
    public class SharkCollider : MonoBehaviour
    {
        private FishStateManager fishStateManager;
        private Collider2D target;

        private void OnEnable()
        {
            fishStateManager = GetComponentInParent<FishStateManager>();
        }
    
        private void OnTriggerEnter2D(Collider2D other)
        {
            // 게스트는 돌진을 스스로 시작하지 않는다. 돌진 충돌 소리는 호스트의 fishSmashSound 이벤트로 받는다.
            if (fishStateManager.CanRunLocalGameLogic == false)
                return;

            target = other;
            if(other.GetComponentInParent<PlayerController>() != null || other.TryGetComponent(out FishStateManager fish) == true)
                fishStateManager.ChangeState(new Shark(other));
        }

        private void OnTriggerExit2D(Collider2D other)
        {
            if (target == null)
                return;

            if (other.gameObject != target.gameObject)
                return;

            target = null;
        }
    }
}