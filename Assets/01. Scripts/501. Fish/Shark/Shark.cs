using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace WeGotOne.Fish_Interface
{
    public class Shark : IFishState
    {
        private enum TargetType
        {
            None,
            Player,
            Fish
        }

        private FishStateManager owner;
        private Collider2D target;
        private FishStateManager fish;
        private PlayerController player;
        private float collisionRatio = 0.2f;
        private float idleTimer = 3f;
        private float rushSpeed = 5f;
        private Vector3 rushDirection;

        private int randNum;

        public Shark(Collider2D target)
        {
            this.target = target;
        }

        public void Enter(FishStateManager owner)
        {
            this.owner = owner;

            if (target.TryGetComponent(out FishStateManager fish) == true)
            {
                this.fish = fish;
            }
            else
            {
                this.fish = null;
            }
            
            player = target.GetComponentInParent<PlayerController>();
            rushDirection = target.transform.position - owner.transform.position;
        }

        public void Tick()
        {
            if (owner == null) return;

            if (fish != null)
            { 
                if (owner.CanEat(fish) == true)
                {
                    owner.ChangeState(new FishBaitState());
                }
            }
    
            if (player != null)
            { 
                owner.FishMovement.StopMove();
                
                idleTimer += Time.deltaTime;
                
                if(idleTimer >= 3f)
                    owner.FishMovement.Move(rushDirection, rushSpeed);
                
                if(idleTimer >= 10f)
                    Exit();
            }
        }

        // 지형 충돌 이벤트는 FishStateManager가 구독하고 현재 상태가 Shark일 때 넘겨준다.
        public void HandleTerrainSmashed(float impactStrength, float sfxPitch)
        {
            if (owner == null) return;
            
            owner.PlaySmashEffect(sfxPitch, withParticle: false);
            float damageToResistance = impactStrength * collisionRatio; 
            owner.DecreaseResistance(damageToResistance);
            owner.FishMovement.StopMove();
            Exit();
            Debug.Log($"지형 충돌! 저항도 {damageToResistance:F1} 감소.");
        }
        
        public void Exit()
        {   
            if (owner != null && owner.FishMovement != null)
            {
                owner.FishMovement.StopMove();
                owner.ChangeState(new FishIdleState());
            }
        }
    }
}