using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using HelloServer;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using WeGotOne.Fish_Interface;

namespace WeGotOne.Tests
{
    // 호스트·게스트 동기화 확인. 계획: report/WGO/2026-12-07-동기화-대상-PlayMode-테스트-계획.md
    //
    // 에디터 RoomClient 하나 + 테스트가 흉내 내는 상대 클라이언트(FakeRoomPeer) 하나로 RoomClient.prefab의 서버(AWS)에 붙는다.
    // - A: 가짜 클라이언트가 먼저 들어가 호스트. 정해 둔 스냅샷을 보내고 에디터(게스트) 화면을 검사한다.
    // - B: 에디터가 먼저 들어가 호스트. 가짜 게스트가 요청을 보내고, 가짜 게스트가 받은 것을 검사한다.
    //
    // 필요: 그 서버가 feature/event-channel 이후 빌드여야 event·guestEvent를 전달한다(main은 버림).
    // 공용 서버라 한 테스트가 방 1개·2명만 쓰고, 끝날 때 나간다. 테스트는 차례로 돌아 동시에 방 1개다.
    // PlayMode 테스트. 게임 코드 어셈블리(WeGotOne.asmdef)를 참조하고, 테스트마다 메인 메뉴 씬을 불러 시작한다.
    //
    // 단계 D: 게스트 물고기의 자식 트리거(상어·문어·새우)는 게스트에서 멈추고(A5·A6·A7), 보여야 할 연출은 호스트 이벤트로 받는다(A6b·A7b).
    [Category("NetworkSync")]
    public class TestNetworkSync
    {
        private const int MainMenuSceneBuildIndex = 0;
        private const float TimeoutSeconds = 10f;
        private const int GameSceneBuildIndex = 1;
        // "한 번만"을 확인할 때 첫 번째 뒤로 더 듣는 시간
        private const float ListenSeconds = 1.5f;

        // ItemData.tsv 번호
        private const int ClownFishItemId = 1;
        private const int SharkItemId = 3;
        private const int MantisShrimpItemId = 5;
        private const int OctopusItemId = 7;
        // 씬 고정 오브젝트 번호와 겹치지 않을 큰 값
        private const int TestFishWorldItemId = 900001;

        private FakeRoomPeer peer;
        // RoomClient.prefab의 url. 에디터와 가짜 클라이언트가 같은 서버에 붙는다.
        private string serverUrl;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            yield return LeaveRoom();

            if (peer != null)
            {
                peer.Dispose();
                peer = null;
            }

            // NUnit은 테스트 객체 하나로 모든 테스트를 돌리므로 가짜 호스트 월드를 비운다.
            hostFish = null;
            hostBridgeCount = 0;
            lastSnapshotSend = Task.CompletedTask;
            guestFish = null;
        }

        // 실제 게임의 나가기(QuitGame)와 같은 길로 끊는다.
        // 연결된 채로 플레이 모드를 끄면 RoomClient.RunAsync의 finally가 이미 파괴된 RoomClient의
        // destroyCancellationToken을 읽어 MissingReferenceException 로그를 남기고, 테스트가 그 로그로 실패한다.
        // RoomClient는 DontDestroyOnLoad라 다음 테스트까지 남는다. 나가 두어야 다음 테스트가 새 방에 들어간다.
        private static IEnumerator LeaveRoom()
        {
            if (RoomClient.IsInitialized == false) yield break;
            if (RoomClient.Instance.IsBusy == false) yield break;

            RoomClient.Instance.QuitGame().Forget();
            yield return WaitUntil(() => RoomClient.Instance.IsBusy == false, "RoomClient 나가기");
        }

        // ── A. 에디터 = 게스트 ──

        // A1: 호스트 물고기 상태 Idle → Runaway → Idle 이 게스트 도망 연출(파티클·애니 속도)로 그대로 보인다.
        [UnityTest]
        public IEnumerator A1_GuestFollowsHostRunawayVisual()
        {
            yield return JoinAsGuest();
            yield return ShowGuestFish(ClownFishItemId, "Idle");
            FishStateManager fishManager = guestFish;
            Assert.IsNotNull(fishManager.RunawayParticle, "흰동가리 프리팹에 RunawayParticle이 없다");
            Assert.IsFalse(fishManager.RunawayParticle.activeSelf, "Idle인데 도망 파티클이 켜져 있다");

            hostFish.CurrentState = "Runaway";
            yield return WaitUntil(() => fishManager.RunawayParticle.activeSelf, "Runaway → 도망 파티클 켜짐", SendGuestSnapshot);
            if (fishManager.Animator != null)
                Assert.AreEqual(20f, fishManager.Animator.speed, "Runaway 애니 속도");

            hostFish.CurrentState = "Idle";
            yield return WaitUntil(() => fishManager.RunawayParticle.activeSelf == false, "Idle → 도망 파티클 꺼짐", SendGuestSnapshot);
            if (fishManager.Animator != null)
                Assert.AreEqual(1f, fishManager.Animator.speed, "Idle 애니 속도");
        }

        // A2: 잡혀 있던(Caught) 물고기가 지침(Exhausted)이 되면 혼란 파티클이 켜지고 Confused 소리가 한 번 난다.
        [UnityTest]
        public IEnumerator A2_GuestPlaysConfusedOnceWhenHostFishExhausted()
        {
            yield return JoinAsGuest();
            yield return ShowGuestFish(ClownFishItemId, "Caught");
            FishStateManager fishManager = guestFish;
            Assert.IsNotNull(fishManager.confusedParticle, "흰동가리 프리팹에 confusedParticle이 없다");

            SfxCounter confusedSound = new SfxCounter(AudioManager.Sfx.Confused);
            hostFish.CurrentState = "Exhausted";
            yield return WaitUntil(() => fishManager.confusedParticle.gameObject.activeSelf, "Exhausted → 혼란 파티클 켜짐",
                () => { SendGuestSnapshot(); confusedSound.Update(); });
            yield return Listen(() => { SendGuestSnapshot(); confusedSound.Update(); });

            Assert.AreEqual(1, confusedSound.Count, "Confused 소리 횟수");
        }

        // A3: 막 나타난 물고기(중간 입장)가 이미 Exhausted면 파티클만 켜고 진입 소리는 내지 않는다.
        [UnityTest]
        public IEnumerator A3_GuestShowsExhaustedWithoutSoundOnSpawn()
        {
            yield return JoinAsGuest();
            SfxCounter confusedSound = new SfxCounter(AudioManager.Sfx.Confused);
            yield return ShowGuestFish(ClownFishItemId, "Exhausted", confusedSound.Update);
            FishStateManager fishManager = guestFish;
            yield return Listen(() => { SendGuestSnapshot(); confusedSound.Update(); });

            Assert.IsTrue(fishManager.confusedParticle.gameObject.activeSelf, "Exhausted로 나타났는데 혼란 파티클이 꺼져 있다");
            Assert.AreEqual(0, confusedSound.Count, "막 나타난 물고기의 Confused 소리 횟수");
        }

        // A4: 호스트 이벤트 fishSmashed → 그 물고기의 충돌 파티클과 충돌 소리가 한 번.
        [UnityTest]
        public IEnumerator A4_GuestPlaysSmashEffectFromHostEvent()
        {
            yield return JoinAsGuest();
            yield return ShowGuestFish(ClownFishItemId, "Caught");
            FishStateManager fishManager = guestFish;
            Assert.IsNotNull(fishManager.HitParticle, "흰동가리 프리팹에 HitParticle이 없다");

            SfxCounter smashSound = new SfxCounter(AudioManager.Sfx.FishTerrainSmashed);
            yield return WaitForTask(SendHostEvent("fishSmashed"), "fishSmashed 보내기");
            yield return WaitUntil(() => fishManager.HitParticle.isPlaying, "충돌 파티클 재생",
                () => { SendGuestSnapshot(); smashSound.Update(); });
            yield return Listen(() => { SendGuestSnapshot(); smashSound.Update(); });

            Assert.AreEqual(1, smashSound.Count, "FishTerrainSmashed 소리 횟수");
        }

        // A5: 상어가 게스트 플레이어와 겹쳐도 게스트 상어는 스스로 돌진(Shark) 상태가 되면 안 된다.
        // 단계 D 전에는 SharkCollider가 게스트에서도 ChangeState(new Shark)를 해 지형 충돌 소리가 호스트 이벤트와 겹칠 수 있었다.
        [UnityTest]
        public IEnumerator A5_GuestSharkDoesNotStartOwnRush()
        {
            yield return JoinAsGuest();
            yield return ShowGuestFish(SharkItemId, "Idle");
            FishStateManager fishManager = guestFish;

            bool startedOwnRush = false;
            yield return Listen(() =>
            {
                FollowGuestPlayer();
                SendGuestSnapshot();
                if (fishManager.CurrentState is Shark)
                    startedOwnRush = true;
            });

            Assert.IsFalse(startedOwnRush, "게스트 상어가 자기 트리거로 Shark 상태가 됐다");
        }

        // A6: 문어가 게스트 플레이어와 겹쳐도 게스트는 먹물 탄을 따로 만들지 않는다.
        // 단계 D 전에는 OctopusCollider가 게스트에서도 FishOctopusState.Enter → Bullet Instantiate를 했다. 호스트 탄은 A6b의 이벤트로 보여 준다.
        [UnityTest]
        public IEnumerator A6_GuestOctopusDoesNotShootOwnBullet()
        {
            yield return JoinAsGuest();
            int bulletsBefore = CountActiveBullets();
            yield return ShowGuestFish(OctopusItemId, "Idle");

            int mostBullets = 0;
            yield return Listen(() =>
            {
                FollowGuestPlayer();
                SendGuestSnapshot();
                mostBullets = Math.Max(mostBullets, CountActiveBullets() - bulletsBefore);
            });

            Assert.AreEqual(0, mostBullets, "게스트가 만든 먹물 탄 개수");
        }

        // A7: 펀치할 수 있는(Idle) 새우가 게스트 몸에 닿아도 게스트는 스스로 펀치 파티클을 내지 않는다.
        // 게스트 몸은 키네마틱이라 넉백은 호스트 스냅샷으로 오고, 파티클은 A7b의 이벤트로 받는다.
        // 펀치 트리거(Punch Area)는 새우 앞쪽에 떨어져 있으므로, 그 트리거 중심이 Player 태그인 몸에 오도록 새우를 옮긴다.
        // 이 배치는 단계 D 전(cd02e17) A7_Control에서 Idle 새우가 실제로 펀치해 닿는 것을 확인했다.
        [UnityTest]
        public IEnumerator A7_GuestShrimpDoesNotPunchOnItsOwn()
        {
            bool punched = false;
            yield return ShowShrimpOnGuestBody("Idle", result => punched = result);
            Assert.IsFalse(punched, "게스트 새우가 자기 트리거로 펀치 파티클을 냈다");
        }

        // A7b: 호스트 이벤트 fishPunched → 게스트 새우의 펀치 파티클이 켜진다.
        [UnityTest]
        public IEnumerator A7b_GuestShowsPunchFromHostEvent()
        {
            yield return JoinAsGuest();
            yield return ShowGuestFish(MantisShrimpItemId, "Idle");
            ShrimpPunch punch = guestFish.GetComponentInChildren<ShrimpPunch>(true);
            // 테스트 전용: 펀치 파티클은 private 필드라 리플렉션으로 읽는다.
            ParticleSystem punchParticle = (ParticleSystem)typeof(ShrimpPunch)
                .GetField("punchParticle", BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(punch);

            yield return WaitForTask(SendHostEvent("fishPunched"), "fishPunched 보내기");
            yield return WaitUntil(() => punchParticle.gameObject.activeSelf, "펀치 파티클 켜짐", SendGuestSnapshot);
        }

        // A6b: 호스트 이벤트 octopusShot{게스트 플레이어} → 게스트 화면에 먹물 탄이 하나 생긴다.
        [UnityTest]
        public IEnumerator A6b_GuestShowsOctopusShotFromHostEvent()
        {
            yield return JoinAsGuest();
            yield return ShowGuestFish(OctopusItemId, "Idle");
            int bulletsBefore = CountActiveBullets();

            yield return WaitForTask(SendHostEvent("octopusShot", RoomClient.Instance.Me.Id), "octopusShot 보내기");
            yield return WaitUntil(() => CountActiveBullets() - bulletsBefore == 1, "게스트 먹물 탄 1개", SendGuestSnapshot);
        }

        // 새우를 hostState로 보여 주고, 펀치 트리거 중심을 게스트 몸에 맞춘 채 ListenSeconds 동안 펀치 파티클이 켜졌는지 본다.
        private IEnumerator ShowShrimpOnGuestBody(string hostState, Action<bool> report)
        {
            yield return JoinAsGuest();
            yield return ShowGuestFish(MantisShrimpItemId, hostState);
            ShrimpPunch punch = guestFish.GetComponentInChildren<ShrimpPunch>(true);
            Assert.IsNotNull(punch, "사마귀새우 프리팹에 ShrimpPunch가 없다");
            // 테스트 전용: 펀치 파티클은 private 필드라 리플렉션으로 읽는다.
            ParticleSystem punchParticle = (ParticleSystem)typeof(ShrimpPunch)
                .GetField("punchParticle", BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(punch);
            Assert.IsNotNull(punchParticle, "ShrimpPunch에 punchParticle이 없다");
            Collider2D punchArea = punch.GetComponent<Collider2D>();
            Assert.IsNotNull(punchArea, "ShrimpPunch에 트리거 콜라이더가 없다");
            Vector3 punchAreaOffset = punchArea.bounds.center - guestFish.transform.position;

            bool punched = false;
            yield return Listen(() =>
            {
                FollowGuestPlayer(punchAreaOffset);
                SendGuestSnapshot();
                if (punchParticle.gameObject.activeSelf)
                    punched = true;
            });

            report(punched);
        }

        // A10: 호스트 다리 개수 0 → 1 이면 게스트 다리 개수가 1이 되고 BridgeBuild 소리가 한 번.
        [UnityTest]
        public IEnumerator A10_GuestBuildsBridgeOnceFromSnapshot()
        {
            yield return JoinAsGuest();
            Assert.AreEqual(0, BridgeManager.Instance.CurrentBridgeCount, "시작할 때 게스트 다리 개수");

            SfxCounter bridgeSound = new SfxCounter(AudioManager.Sfx.BridgeBuild);
            hostBridgeCount = 1;
            yield return WaitUntil(() => BridgeManager.Instance.CurrentBridgeCount == 1, "게스트 다리 개수 1",
                () => { SendGuestSnapshot(); bridgeSound.Update(); });
            yield return Listen(() => { SendGuestSnapshot(); bridgeSound.Update(); });

            Assert.AreEqual(1, bridgeSound.Count, "BridgeBuild 소리 횟수");
        }

        // A11: 호스트 이벤트 respawnStarted{호스트 플레이어} → 게스트 화면의 그 원격 플레이어가 죽는 연출을 시작한다.
        [UnityTest]
        public IEnumerator A11_GuestStartsRemoteRespawnFromHostEvent()
        {
            yield return JoinAsGuest();
            PlayerController hostPlayer = null;
            yield return WaitUntil(() => TryFindPlayer(peer.Me.Id, out hostPlayer), "게스트에 호스트 원격 플레이어가 생김", SendGuestSnapshot);
            Assert.IsFalse(hostPlayer.IsRespawning, "시작할 때 이미 리스폰 중이다");

            yield return WaitForTask(peer.SendAsync(new EventMessage
            {
                Events = new[] { new GameEvent { Kind = "respawnStarted", PlayerId = peer.Me.Id } },
            }), "respawnStarted 보내기");
            yield return WaitUntil(() => hostPlayer.IsRespawning, "원격 플레이어 리스폰 시작", SendGuestSnapshot);
        }

        // ── B. 에디터 = 호스트 ──

        // B1: 게스트 리스폰 요청(guestEvent) → 호스트가 그 플레이어를 죽이고 respawnStarted를 한 번 알린다.
        [UnityTest]
        public IEnumerator B1_GuestRespawnRequestComesBackAsOneEvent()
        {
            yield return JoinAsHost();

            yield return WaitForTask(peer.SendAsync(new GuestEventMessage { Kind = "respawn" }), "리스폰 요청 보내기");
            yield return WaitUntil(() => CountEvents("respawnStarted", e => e.PlayerId == peer.Me.Id) > 0, "가짜 게스트가 respawnStarted를 받음");

            // 죽어 있는 동안 같은 알림이 또 오지 않는지 조금 더 듣는다.
            yield return new WaitForSecondsRealtime(1f);
            Assert.AreEqual(1, CountEvents("respawnStarted", e => e.PlayerId == peer.Me.Id), "respawnStarted는 한 번만 와야 한다");
        }

        // B2: 호스트 물고기 지형 충돌 연출 → 가짜 게스트가 같은 WorldItemId의 fishSmashed를 한 번 받는다.
        [UnityTest]
        public IEnumerator B2_HostSmashComesAsOneEventWithSameWorldItemId()
        {
            yield return JoinAsHost();
            FishStateManager fishManager = SpawnHostFish(ClownFishItemId);
            int worldItemId = fishManager.WorldItem.WorldItemId;

            fishManager.PlaySmashEffect(1f, withParticle: true);
            yield return WaitUntil(() => CountEvents("fishSmashed", e => e.WorldItemId == worldItemId) > 0, "가짜 게스트가 fishSmashed를 받음");
            yield return new WaitForSecondsRealtime(1f);

            Assert.AreEqual(1, CountEvents("fishSmashed", e => e.WorldItemId == worldItemId), "fishSmashed 횟수");
        }

        // B3: 파티클 없는 충돌(상어 돌진 충돌과 같은 길) → 가짜 게스트가 같은 WorldItemId의 fishSmashSound를 한 번 받고 fishSmashed는 받지 않는다.
        // 상어가 실제로 돌진해 부딪히는 물리는 MPPM으로 본다.
        [UnityTest]
        public IEnumerator B3_HostSmashWithoutParticleComesAsOneSoundEvent()
        {
            yield return JoinAsHost();
            FishStateManager fishManager = SpawnHostFish(ClownFishItemId);
            int worldItemId = fishManager.WorldItem.WorldItemId;

            fishManager.PlaySmashEffect(1f, withParticle: false);
            yield return WaitUntil(() => CountEvents("fishSmashSound", e => e.WorldItemId == worldItemId) > 0, "가짜 게스트가 fishSmashSound를 받음");
            yield return new WaitForSecondsRealtime(1f);

            Assert.AreEqual(1, CountEvents("fishSmashSound", e => e.WorldItemId == worldItemId), "fishSmashSound 횟수");
            Assert.AreEqual(0, CountEvents("fishSmashed", e => e.WorldItemId == worldItemId), "fishSmashed 횟수");
        }

        // B6: 호스트 물고기 상태를 Runaway로 바꾸면 가짜 게스트가 받는 스냅샷의 CurrentState도 Runaway가 된다.
        [UnityTest]
        public IEnumerator B6_HostFishStateNameGoesIntoSnapshot()
        {
            yield return JoinAsHost();
            FishStateManager fishManager = SpawnHostFish(ClownFishItemId);
            int worldItemId = fishManager.WorldItem.WorldItemId;

            fishManager.ChangeState(new FishRunawayState());
            Assert.AreEqual("Runaway", fishManager.CurrentStateName, "호스트 물고기 상태 이름");
            yield return WaitUntil(() => LatestSnapshotFishState(worldItemId) == "Runaway", "스냅샷의 물고기 상태가 Runaway");
        }

        // ── 입장 ──

        private IEnumerator LoadMainMenu()
        {
            SceneManager.LoadScene(MainMenuSceneBuildIndex);
            yield return WaitUntil(() => RoomClient.IsInitialized, "RoomClient 준비");

#if UNITY_EDITOR
            serverUrl = new UnityEditor.SerializedObject(RoomClient.Instance).FindProperty("url").stringValue;
#endif
        }

        // 가짜 클라이언트가 먼저 들어가 호스트, 에디터가 게스트.
        private IEnumerator JoinAsGuest()
        {
            yield return LoadMainMenu();

            string roomCode = NewRoomCode();
            Task<FakeRoomPeer> joinHost = FakeRoomPeer.JoinAsync(serverUrl, roomCode, "가짜 호스트");
            yield return WaitForTask(joinHost, $"가짜 호스트 입장 ({serverUrl}가 열려 있는지 확인)");
            peer = joinHost.Result;
            Assert.IsTrue(peer.Me.IsHost, "먼저 들어간 가짜 클라이언트가 호스트가 아니다");

            RoomClient.Instance.Join(roomCode, "에디터 게스트", Color.white);
            yield return WaitUntil(IsInGameScene, "에디터 게스트가 게임 씬에 들어감");
            Assert.IsFalse(RoomClient.Instance.Me.IsHost, "에디터가 게스트가 아니다");
        }

        // 에디터가 먼저 들어가 호스트, 가짜 클라이언트가 게스트.
        private IEnumerator JoinAsHost()
        {
            yield return LoadMainMenu();

            string roomCode = NewRoomCode();
            RoomClient.Instance.Join(roomCode, "에디터 호스트", Color.white);
            yield return WaitUntil(IsInGameScene, "에디터 호스트가 게임 씬에 들어감");
            Assert.IsTrue(RoomClient.Instance.Me.IsHost, "에디터가 호스트가 아니다 (방 코드가 겹쳤는지 확인)");

            Task<FakeRoomPeer> joinGuest = FakeRoomPeer.JoinAsync(serverUrl, roomCode, "가짜 게스트");
            yield return WaitForTask(joinGuest, "가짜 게스트 입장");
            peer = joinGuest.Result;
            yield return WaitUntil(() => RoomClient.Instance.RemoteCount == 2, "호스트에 가짜 게스트 플레이어가 생김");
        }

        private static string NewRoomCode()
        {
            return "T" + UnityEngine.Random.Range(10000, 99999);
        }

        private static bool IsInGameScene()
        {
            bool hasWelcome = RoomClient.Instance.Me != null;
            bool isGameScene = SceneManager.GetActiveScene().buildIndex == GameSceneBuildIndex;
            bool hasLocalPlayer = RoomClient.Instance.LocalPlayer != null;
            return hasWelcome && isGameScene && hasLocalPlayer;
        }

        // ── A 도우미: 가짜 호스트가 보내는 스냅샷 ──

        // 가짜 호스트 월드. 테스트가 값을 바꾸고 매 프레임 SendGuestSnapshot으로 보낸다.
        private FishState hostFish;
        private int hostBridgeCount;
        private Task lastSnapshotSend = Task.CompletedTask;
        private FishStateManager guestFish;

        // 게스트 플레이어 옆(겹치지 않게)에 물고기 하나를 두고, 게스트에 그 물고기가 생길 때까지 스냅샷을 보낸다.
        private IEnumerator ShowGuestFish(int itemId, string state, Action eachFrame = null)
        {
            Vector3 fishPosition = RoomClient.Instance.LocalPlayer.Body.transform.position + new Vector3(6f, 0f, 0f);
            hostFish = new FishState
            {
                WorldItemId = TestFishWorldItemId,
                ItemId = itemId,
                X = fishPosition.x,
                Y = fishPosition.y,
                ScaleX = 1f,
                Angle = 0f,
                CurrentState = state,
            };

            yield return WaitUntil(() => TryGetGuestFish(out guestFish), $"게스트에 물고기 {itemId}가 생김",
                () => { SendGuestSnapshot(); eachFrame?.Invoke(); });
        }

        // 물고기를 게스트 플레이어 몸 위치로 옮긴다(트리거가 겹치게).
        // fishPartOffset: 물고기 기준점에서 몸에 맞출 부분(예: 새우 펀치 트리거)까지의 거리. 기본은 기준점 자체.
        private void FollowGuestPlayer(Vector3 fishPartOffset = default)
        {
            Vector3 bodyPosition = RoomClient.Instance.LocalPlayer.Body.transform.position - fishPartOffset;
            hostFish.X = bodyPosition.x;
            hostFish.Y = bodyPosition.y;
        }

        // 실제 호스트처럼 스냅샷을 계속 보낸다. 앞의 전송이 끝나야 다음 것을 보낸다.
        private void SendGuestSnapshot()
        {
            if (lastSnapshotSend.IsCompleted == false) return;

            FishState[] fishes = hostFish != null ? new[] { hostFish } : Array.Empty<FishState>();
            SnapshotMessage snapshot = new SnapshotMessage
            {
                Players = Array.Empty<PlayerState>(),
                Fishes = fishes,
                Planks = Array.Empty<PlankState>(),
                InventoryEntries = Array.Empty<InventoryEntryState>(),
                CurrentBridgeCount = hostBridgeCount,
                // 0이면 게스트가 게임 오버로 판정한다.
                ActivePlayerCount = 2,
                IsDay = true,
            };
            lastSnapshotSend = peer.SendAsync(RoomClient.DeflateSnapshot(snapshot));
        }

        private Task SendHostEvent(string kind, string playerId = null)
        {
            return peer.SendAsync(new EventMessage
            {
                Events = new[] { new GameEvent { Kind = kind, WorldItemId = TestFishWorldItemId, Pitch = 1f, PlayerId = playerId } },
            });
        }

        private static bool TryGetGuestFish(out FishStateManager fishManager)
        {
            fishManager = null;
            if (WorldItemRegistry.Instance.TryGetWorldItem(TestFishWorldItemId, out WorldItem worldItem) == false)
                return false;

            fishManager = worldItem.GetComponent<FishStateManager>();
            return fishManager != null;
        }

        private static bool TryFindPlayer(string userId, out PlayerController player)
        {
            foreach (PlayerController candidate in UnityEngine.Object.FindObjectsByType<PlayerController>(FindObjectsSortMode.None))
            {
                if (candidate.User != null && candidate.User.Id == userId)
                {
                    player = candidate;
                    return true;
                }
            }

            player = null;
            return false;
        }

        private static int CountActiveBullets()
        {
            return UnityEngine.Object.FindObjectsByType<Bullet>(FindObjectsInactive.Exclude, FindObjectsSortMode.None).Length;
        }

        // ── B 도우미 ──

        // FishSpawner.Spawn과 같은 길로 호스트에 물고기를 하나 만든다. 플레이어와 떨어진 곳에 둔다.
        private static FishStateManager SpawnHostFish(int itemId)
        {
            WorldItem fish = FishObjectPool.Instance.Get(itemId, RoomClient.Instance.LocalPlayer.Body.transform.position + new Vector3(8f, 0f, 0f));
            if (fish.TryGetComponent(out FishMovement fishMovement))
                fishMovement.SetWaterArea(GameObject.Find("WaterBorderLine").GetComponent<Collider2D>());

            Assert.IsTrue(WorldItemRegistry.Instance.RegisterNewDynamic(fish, out _), "호스트 물고기 등록");
            return fish.GetComponent<FishStateManager>();
        }

        private int CountEvents(string kind, Func<GameEvent, bool> matches)
        {
            int count = 0;
            foreach (string json in peer.ReceivedOfType("event"))
            {
                foreach (GameEvent gameEvent in JsonConvert.DeserializeObject<EventMessage>(json).Events)
                {
                    bool isKind = gameEvent.Kind == kind;
                    if (isKind && matches(gameEvent))
                        count++;
                }
            }

            return count;
        }

        private string LatestSnapshotFishState(int worldItemId)
        {
            string json = peer.LastOfType("snapshot");
            if (json == null) return null;

            foreach (FishState fish in RoomClient.InflateSnapshot(json).Fishes)
            {
                if (fish.WorldItemId == worldItemId)
                    return fish.CurrentState;
            }

            return null;
        }

        // ── 기다리기 ──

        private static IEnumerator WaitForTask(Task task, string what)
        {
            float deadline = Time.realtimeSinceStartup + TimeoutSeconds;
            while (task.IsCompleted == false)
            {
                if (Time.realtimeSinceStartup > deadline)
                    Assert.Fail($"{what}: {TimeoutSeconds}초 안에 끝나지 않았다");
                yield return null;
            }

            if (task.IsFaulted)
                throw task.Exception.GetBaseException();
        }

        // eachFrame: 기다리는 동안 매 프레임 할 일(가짜 호스트의 스냅샷 전송 등).
        private static IEnumerator WaitUntil(Func<bool> condition, string what, Action eachFrame = null)
        {
            float deadline = Time.realtimeSinceStartup + TimeoutSeconds;
            while (condition() == false)
            {
                if (Time.realtimeSinceStartup > deadline)
                    Assert.Fail($"{what}: {TimeoutSeconds}초 안에 되지 않았다");
                eachFrame?.Invoke();
                yield return null;
            }
        }

        // ListenSeconds 동안 매 프레임 eachFrame을 부른다. "한 번만"·"한 번도 없음" 확인용.
        private static IEnumerator Listen(Action eachFrame)
        {
            float end = Time.realtimeSinceStartup + ListenSeconds;
            while (Time.realtimeSinceStartup < end)
            {
                eachFrame();
                yield return null;
            }
        }

        // AudioManager의 SfxPlayer 채널을 매 프레임 보고, 그 효과음이 새로 재생되기 시작한 횟수를 센다.
        // PlaySfx는 빈 채널에 clip을 넣고 Play하므로, 채널이 그 clip으로 "안 울림 → 울림"이 되거나 재생 위치가 처음으로 돌아가면 한 번.
        private sealed class SfxCounter
        {
            private readonly AudioSource[] channels;
            private readonly AudioClip clip;
            private readonly bool[] wasPlaying;
            private readonly float[] lastTimes;

            public int Count { get; private set; }

            public SfxCounter(AudioManager.Sfx sfx)
            {
                clip = AudioManager.Instance.sfxClips[(int)sfx];
                Assert.IsNotNull(clip, $"AudioManager에 {sfx} 소리가 없다");
                channels = AudioManager.Instance.transform.Find("SfxPlayer").GetComponents<AudioSource>();
                wasPlaying = new bool[channels.Length];
                lastTimes = new float[channels.Length];
                for (int i = 0; i < channels.Length; i++)
                {
                    wasPlaying[i] = IsPlayingClip(channels[i]);
                    lastTimes[i] = wasPlaying[i] ? channels[i].time : 0f;
                }
            }

            public void Update()
            {
                for (int i = 0; i < channels.Length; i++)
                {
                    // clip이 없는 채널의 time을 읽으면 Unity가 매 프레임 경고를 찍으므로, 그 clip을 재생 중일 때만 읽는다.
                    bool isPlaying = IsPlayingClip(channels[i]);
                    float time = isPlaying ? channels[i].time : 0f;
                    bool restarted = isPlaying && wasPlaying[i] && time < lastTimes[i];
                    if (isPlaying && (wasPlaying[i] == false || restarted))
                        Count++;

                    wasPlaying[i] = isPlaying;
                    lastTimes[i] = time;
                }
            }

            private bool IsPlayingClip(AudioSource channel)
            {
                return channel.isPlaying && channel.clip == clip;
            }
        }

        // 테스트의 "두 번째 플레이어". Protocol 메시지로 서버에 붙고, 받은 메시지를 모두 기록한다.
        private sealed class FakeRoomPeer : IDisposable
        {
            private readonly ClientWebSocket socket = new ClientWebSocket();
            private readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);
            private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
            private readonly List<string> receivedMessages = new List<string>();

            public User Me { get; private set; }

            public static async Task<FakeRoomPeer> JoinAsync(string url, string roomCode, string nickName)
            {
                FakeRoomPeer peer = new FakeRoomPeer();
                Uri address = new Uri($"{url}?code={Uri.EscapeDataString(roomCode)}");
                await peer.socket.ConnectAsync(address, peer.cancellation.Token);
                await peer.SendAsync(new HelloMessage { NickName = nickName, R = 1f, G = 0.5f, B = 0.5f });

                while (peer.Me == null)
                {
                    string json = await peer.socket.ReceiveTextAsync(peer.cancellation.Token);
                    if (json == null)
                        throw new InvalidOperationException($"서버가 입장 전에 연결을 닫았다: {peer.socket.CloseStatusDescription}");

                    if (TypeOf(json) == "welcome")
                        peer.Me = JsonConvert.DeserializeObject<WelcomeMessage>(json).User;
                }

                peer.ReceiveLoopAsync();
                return peer;
            }

            public Task SendAsync(object message)
            {
                return socket.SendTextAsync(sendLock, JsonConvert.SerializeObject(message), cancellation.Token);
            }

            public List<string> ReceivedOfType(string type)
            {
                List<string> matchingMessages = new List<string>();
                lock (receivedMessages)
                {
                    foreach (string json in receivedMessages)
                    {
                        if (TypeOf(json) == type)
                            matchingMessages.Add(json);
                    }
                }

                return matchingMessages;
            }

            public string LastOfType(string type)
            {
                lock (receivedMessages)
                {
                    for (int i = receivedMessages.Count - 1; i >= 0; i--)
                    {
                        if (TypeOf(receivedMessages[i]) == type)
                            return receivedMessages[i];
                    }
                }

                return null;
            }

            public void Dispose()
            {
                cancellation.Cancel();
                socket.Dispose();
                cancellation.Dispose();
            }

            private async void ReceiveLoopAsync()
            {
                try
                {
                    while (true)
                    {
                        string json = await socket.ReceiveTextAsync(cancellation.Token);
                        if (json == null) return;

                        lock (receivedMessages)
                            receivedMessages.Add(json);
                    }
                }
                catch (Exception e) when (e is OperationCanceledException || e is ObjectDisposedException || e is WebSocketException)
                {
                    // 테스트가 끝나 Dispose했거나 서버가 끊었다. 받은 것만 남긴다.
                }
            }

            private static string TypeOf(string json)
            {
                return JsonConvert.DeserializeObject<TypeOnly>(json).Type;
            }
        }
    }
}
