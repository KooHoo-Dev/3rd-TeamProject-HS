using HelloServer;
using UnityEngine;
using WeGotOne.Fish_Interface;

namespace WeGotOne
{
    public class FishOctopusState : IFishState
    {
        /*
         * 문어 :
         * 감지 거리 내에 플레이어가 감지되면
         * 먹물을 한번 쏘고 도망다님.
         * 이후 플레이어가 감지거리를 벗어나기 전까진 도망만 다니고,
         * 상태가 초기화되는걸 기점으로 발사체를 쏠 수 있는 횟수가 초기화 됨
         */

        private Transform target;
        private FishStateManager owner;

        private float runawaySpeed = 6.0f;
        private float runawayDuration = 5.0f;
        private float runawayTimer;

        private const float BulletSpeed = 5f;

        private bool hasShot;

        public FishOctopusState(Transform target)
        {
            this.target = target;
        }

        public void Enter(FishStateManager owner)
        {
            this.owner = owner;

            if (target == null)
            {
                Exit();
                return;
            }

            ShootBullet();
        }

        public void Tick()
        {
            if (target == null)
            {
                Exit();
                return;
            }

            if (hasShot == false)
            {
                ShootBullet();
            }

            RunAway();
        }

        public void Exit()
        {
            hasShot = false;
            owner.ChangeState(new FishIdleState());
        }

        private void ShootBullet()
        {
            if (hasShot)
                return;
            
            if (owner == null)
                return;
            
            if (owner.BulletPrefab == null)
            {
                Exit();
                return;
            }

            FireBullet(owner, target.position);
            hasShot = true;

            if (RoomClient.IsInitialized == false)
                return;

            // 게스트는 이 상태를 돌리지 않으므로 같은 탄을 쏘라고 알린다. 대상은 게스트가 자기 화면의 그 플레이어로 찾는다.
            PlayerController targetPlayer = target.GetComponentInParent<PlayerController>();
            RoomClient.Instance.SendEvent(new GameEvent
            {
                Kind = "octopusShot",
                WorldItemId = owner.WorldItem.WorldItemId,
                PlayerId = targetPlayer.User.Id,
            });
        }

        // 먹물 탄 하나를 owner 위치에서 targetPosition 쪽으로 쏜다. 호스트 상태와 게스트 이벤트가 같이 쓴다.
        // 탄은 연출만 한다(맞으면 파티클).
        public static void FireBullet(FishStateManager owner, Vector3 targetPosition)
        {
            if (owner.BulletPrefab == null)
                return;

            GameObject bullet = Object.Instantiate(owner.BulletPrefab, owner.transform.position, Quaternion.identity);
            Vector2 direction = (targetPosition - owner.transform.position).normalized;
            if (bullet.TryGetComponent(out Bullet bulletScript))
            {
                bulletScript.Fire(direction, BulletSpeed);
            }
        }

        private void RunAway()
        {
            if (owner == null || owner.FishMovement == null)
                return;        
            
            Vector2 runawayDirection = (owner.transform.position - target.transform.position).normalized;

            owner.FishMovement.Move(runawayDirection, runawaySpeed);

            runawayTimer += Time.deltaTime;

            if (runawayTimer >= runawayDuration)
            {
                Exit();
            }
        }
    }
}