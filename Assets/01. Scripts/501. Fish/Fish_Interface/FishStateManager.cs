using System.Collections.Generic;
using HelloServer;
using UnityEngine;
using Random = UnityEngine.Random;

namespace WeGotOne.Fish_Interface
{
    public class FishStateManager : MonoBehaviour, ICatchable
    {
        public enum BaitType
        {
            Player,
            SmallFish,
            MediumFish,
            LargeFish,
            None,
        }

        [Header("물고기 이름")]
        [field: SerializeField]
        public string FishName { get; private set; }

        public FishObjectPool ObjectPool;

        [SerializeField] private FishMovement fishMovement;
        public WorldItem WorldItem { get; private set; }
        public FishMovement FishMovement => fishMovement;

        [Header("저항도(Resistance) 설정")]
        [SerializeField]
        private float maxResistance = 20f;

        // 물 감지 센서
        [SerializeField] private FishObstacleSensor obstacleSensor;
        private FishCollisionHandler collisionHandler;
        public FishObstacleSensor ObstacleSensor => obstacleSensor;

        // 물 탈출 피드백 함수 예외값을 위한 bool값.
        public bool IsGrabbed => CurrentState is FishCaughtState || CurrentState is FishExhaustedState;
        public float MaxResistance => maxResistance; // 저항도
        [Header("현재 저항도")]
        [field: SerializeField] public float CurrentResistance { get; private set; }
        [field: SerializeField] public ParticleSystem HitParticle { get; private set; }

        public string CurrentStateName
        {
            get
            {
                if (CurrentState is FishIdleState) return "Idle";
                if (CurrentState is FishPatrolState) return "Patrol";
                if (CurrentState is FishCaughtState) return "Caught";
                if (CurrentState is FishExhaustedState) return "Exhausted";
                if (CurrentState is FishFaintState) return "Faint";
                if (CurrentState is FishRunawayState) return "Runaway";
                if (CurrentState is AbductionState) return "Abduction";
                if (CurrentState is FishItemState) return "FishItem";
                return "Unknown";
            }
        }

        public IFishState CurrentState;

        public Vector3 TargetPosition;

        [Header("먹이 정보")]
        public BaitType myType; // 내 타입 (내가 대상일 경우 어떤 취급인지)
        public BaitType baitType; // 먹이 타입 (내가 타겟으로 삼을 대상)
        public float Hunger; // 배고픔 게이지 (이걸로 먹을지 말지 결정)
        public float HungerLimit; // 이거 이하면 먹는거
        public float HungerAmount; // 내가 먹히면 얼마나 채워주는지
        public FishStateManager BaitInfo; // 먹이 정보
        public PlayerController TargetInfo; // 플레이어 정보

        [Header("문어 발사체 정보")]
        [SerializeField] private GameObject bulletPrefab;
        public GameObject BulletPrefab => bulletPrefab;

        [Header("납치 기믹 설정")] // 납치 상태 설정
        // 납치 할 장소
        [field: SerializeField] public Transform AbductionDestination { get; set; } 
        // 플레이어를 어디에 달고 다닐지
        [field: SerializeField] public Transform PlayerAttachPosition { get; set; }
        public Transform PlayerRootPosition { get; set; }
        public Vector2 StartPosition { get; set; }

        [Header("공격 가능 여부")]
        public bool IsAttack = true;
        [Header("기절 쿨타임")]
        public float FaintDuration;

        // 기절 파티클용
        [SerializeField] public ParticleSystem confusedParticle;
        [field: SerializeField] public GameObject RunawayParticle { get; set; }
        
        public float StartPosY { get; set; }
        
        public Animator Animator { get; set; }
        
        private readonly HashSet<HandControllerV2> grabbingHands = new HashSet<HandControllerV2>();

        private void Awake()
        {
            WorldItem = GetComponent<WorldItem>();
            Animator = GetComponent<Animator>();
        }

        private void OnEnable()
        {
            grabbingHands.Clear();

            StartPosition = transform.position;
            StartPosY = transform.position.y;
            fishMovement = GetComponent<FishMovement>();
            obstacleSensor = GetComponent<FishObstacleSensor>();
            if (obstacleSensor != null)
            {
                obstacleSensor.OnMovementBlocked += HandleWaterBoundary;
            }
            // 풀에서 재사용되므로 OnEnable에서 한 번 구독하고 OnDisable에서 해지한다.
            // 상태(Caught/Shark)가 각자 구독하면 Exit 없이 상태가 바뀔 때 구독이 쌓여 충돌 한 번에 여러 번 깎인다.
            collisionHandler = GetComponent<FishCollisionHandler>();
            if (collisionHandler != null)
            {
                collisionHandler.OnTerrainSmashed += HandleTerrainSmashed;
            }

            ResetResistance();
            StopConfusedParticle();
            TargetPosition = Vector3.zero;
            BaitInfo = null;
            TargetInfo = null;
            PlayerRootPosition = null;
            Hunger = Random.Range(60f, 100f);
            FishName = gameObject.name;
            
            switch (WorldItem.ItemId)
            {
                case 4: AbductionDestination = GameObject.Find("Squid Destination").transform;
                    break;
                case 9: AbductionDestination = GameObject.Find("Seahorse Destination").transform;
                    break;
            }

            ObjectPool = FindFirstObjectByType<FishObjectPool>();
            ChangeState(new FishIdleState());
        }

        // 게스트는 물고기 상태를 스스로 정하지 않는다. 호스트 스냅샷의 상태 이름으로 연출만 맞춘다(ApplyRemoteState).
        // 게스트가 따로 돌리면 놓았을 때 기절/도망을 게스트 쪽 저항도로 정해 호스트와 어긋난다.
        // 자식 트리거(SharkCollider·OctopusCollider·ShrimpPunch)도 이 값으로 게스트에서 멈춘다.
        public bool CanRunLocalGameLogic =>
            RoomClient.IsInitialized == false ||
            RoomClient.Instance.Me == null ||
            RoomClient.Instance.Me.IsHost;

        private void Update()
        {
            if (CanRunLocalGameLogic == false) return;

            DecreaseFishHunger();
            CurrentState?.Tick();
        }

        private void OnDisable()
        {
            if (obstacleSensor != null)
            {
                obstacleSensor.OnMovementBlocked -= HandleWaterBoundary;
            }
            if (collisionHandler != null)
            {
                collisionHandler.OnTerrainSmashed -= HandleTerrainSmashed;
            }
            CurrentState.Exit();
        }

        private void HandleWaterBoundary(RaycastHit2D obstacleHit)
        {
            if (CurrentState is FishPatrolState patrolState)
            {
                patrolState.SetNewWaypoint(obstacleHit);
            }
        }

        private void HandleTerrainSmashed(float impactStrength, float sfxPitch)
        {
            if (CurrentState is FishCaughtState caughtState)
            {
                caughtState.HandleTerrainSmashed(impactStrength, sfxPitch);
            }
            else if (CurrentState is Shark sharkState)
            {
                sharkState.HandleTerrainSmashed(impactStrength, sfxPitch);
            }
        }

        private void OnTriggerEnter2D(Collider2D other)
        {
            if (CanRunLocalGameLogic == false) return;

            // 현재 상태 먹이 추적 + other에 물고기 상태머신 잇으면
            if (CurrentState is FishBaitState && other.TryGetComponent(out FishStateManager fishState))
            {
                // 배고픔 관련. 다른 물고기 들어왔을때 배고프면 먹게
                if (fishState == BaitInfo && Hunger < HungerLimit)
                {
                    IncreaseFishHunger(fishState.HungerAmount);
                    BaitInfo = null;
                    ChangeState(new FishIdleState());
                }
            }
        }

        # region 배고픔 관련

        private void DecreaseFishHunger()
        {
            Hunger = Mathf.Max(0f, Hunger -= Time.deltaTime);
        }

        public void IncreaseFishHunger(float amount)
        {
            Hunger += amount;
        }

        public bool CanEat(FishStateManager fish)
        {
            if (fish.myType < baitType)
            {
                BaitInfo = fish;
                return true;
            }

            return false;
        }

        # endregion

        #region 저항도 제어 함수

        public void DecreaseResistance(float amount)
        {
            CurrentResistance = Mathf.Max(0f, CurrentResistance - amount);
        }

        public void ResetResistance()
        {
            CurrentResistance = maxResistance;
        }

        #endregion

        #region ICatchable 인터페이스 구현 (손 주도 상호작용)

        public void OnGrabbed(HandControllerV2 hand) // 시그니처 수정
        {
            if (CanRunLocalGameLogic == false) return;

            if (hand != null)
            {
                grabbingHands.Add(hand); // 추가: 잡은 손 등록
            }
            

            // 이미 잡혀서 힘겨루기/탈진 중이라면 다른 손이 추가로 잡아도 상태 재진입 방지
            if (CurrentState is FishCaughtState || CurrentState is FishExhaustedState)
                return;

            if (CurrentState is FishFaintState)
            {
                TransitionTo(new FishExhaustedState());
            }
            else
            {
                if (WorldItem.ItemId != 9)
                    TransitionTo(new FishCaughtState());
            }
        }

        public void OnReleased(HandControllerV2 hand) // 시그니처 수정
        {
            if (CanRunLocalGameLogic == false) return;

            if (hand != null)
            {
                grabbingHands.Remove(hand); // 추가: 놓은 손 제거
            }

            // [핵심]: 아직 다른 손(본인의 반대 손이든, 다른 플레이어의 손이든)이 잡고 있다면 즉시 리턴
            if (grabbingHands.Count > 0)
                return;

            // --- 아래는 모든 손이 완전히 놓였을 때(grabbingHands.Count == 0)만 실행 ---

            if (FishName.Contains("Seahorse"))
            {
                CurrentState.Exit();
                return;
            }

            float resistanceRatio = CurrentResistance / maxResistance;

            if (resistanceRatio < 0.3f)
            {
                TransitionTo(new FishFaintState());
            }
            else
            {
                TransitionTo(new FishRunawayState());
            }
        }

        public void OnMissed()
        {
            if (CanRunLocalGameLogic == false) return;

            if (CurrentState is FishIdleState)
            {
                TransitionTo(new FishRunawayState());
            }
        }

        #endregion

        #region 비동기 FSM 코어

        public void ChangeState(IFishState newState)
        {
            TransitionTo(newState);
        }

        private void TransitionTo(IFishState newState)
        {
            if (newState == null) return;

            CurrentState = newState;
            CurrentState.Enter(this);
        }

        public void OnPlayerCaught(Transform playerTransform)
        {
            if (CanRunLocalGameLogic == false) return;

            // 이미 납치 중이 아닐 때만 실행
            if (!(CurrentState is AbductionState))
            {
                PlayerRootPosition = playerTransform;

                // TODO: 플레이어의 조작을 제한하는 로직 호출 (예: playerTransform.GetComponent<PlayerController>().Lock())

                // 납치 상태로 전환
                ChangeState(new AbductionState());
            }
        }

        #endregion

        # region 상태이상 파티클

        // 파티클 켜주는 함수
        public void PlayConfusedParticle()
        {
            // 파티클 없으면 리턴
            if (confusedParticle == null)
                return;
            // 파티클 실행중이면 리턴 (켜져있는데 또 켜면 어색함)
            if (confusedParticle.isPlaying)
                return;

            // 안켜져있을때만 켜는거에요
            confusedParticle.gameObject.SetActive(true);
        }

        public void StopConfusedParticle()
        {
            // 파티클 없으면 리턴
            if (confusedParticle == null)
                return;

            // 안켜져있을때만 켜는거에요
            confusedParticle.gameObject.SetActive(false);
        }

        // 도망 연출. 호스트 상태 클래스와 게스트 스냅샷 반영이 같이 쓴다.
        public void SetRunawayVisual(bool isOn)
        {
            if (RunawayParticle)
                RunawayParticle.SetActive(isOn);
            if (Animator)
                Animator.speed = isOn ? 20 : 1;
        }

        // 게스트: 호스트 스냅샷의 상태 이름이 바뀌었을 때 호스트와 같은 연출로 맞춘다.
        // playEnterSound가 false면(막 나타난 물고기·중간 입장) 진입 순간 소리는 내지 않는다.
        public void ApplyRemoteState(string stateName, bool playEnterSound)
        {
            SetRunawayVisual(stateName == "Runaway");

            if (stateName == "Exhausted")
            {
                PlayConfusedParticle();
                if (playEnterSound)
                    AudioManager.Instance.PlaySfx(AudioManager.Sfx.Confused);
            }
            else
            {
                StopConfusedParticle();
            }
        }

        # endregion

        #region 지형 충돌 연출

        // 지형에 부딪힌 순간. 호스트가 부르면 게스트에게도 같은 연출을 보내고,
        // 게스트가 그 이벤트로 부르면 SendEvent가 무시하므로 다시 보내지 않는다.
        // withParticle: 잡힌 물고기 충돌은 파티클+소리, 상어 돌진 충돌은 소리만(지금 호스트 연출 그대로).
        public void PlaySmashEffect(float sfxPitch, bool withParticle)
        {
            // Fish Hit 자식은 프리팹에서 꺼져 있다. 꺼진 오브젝트의 Play()는 아무것도 하지 않으므로 먼저 켠다.
            if (withParticle && HitParticle)
            {
                HitParticle.gameObject.SetActive(true);
                HitParticle.Play();
            }
            if (AudioManager.Instance.sfxClips[(int)AudioManager.Sfx.FishTerrainSmashed])
                AudioManager.Instance.PlaySfx(AudioManager.Sfx.FishTerrainSmashed, sfxPitch);

            if (RoomClient.IsInitialized)
            {
                RoomClient.Instance.SendEvent(new GameEvent
                {
                    Kind = withParticle ? "fishSmashed" : "fishSmashSound",
                    WorldItemId = WorldItem.WorldItemId,
                    Pitch = sfxPitch,
                });
            }
        }

        #endregion
    }
}