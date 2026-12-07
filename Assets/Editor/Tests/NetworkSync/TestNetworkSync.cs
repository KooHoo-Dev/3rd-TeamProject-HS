using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using HelloServer;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using WeGotOne.Fish_Interface;

namespace WeGotOne.Editor.Tests
{
    // 호스트·게스트 동기화 확인. 계획: report/WGO/2026-12-07-동기화-대상-PlayMode-테스트-계획.md
    //
    // 에디터 RoomClient 하나 + 테스트가 흉내 내는 상대 클라이언트(FakeRoomPeer) 하나로 RoomClient.prefab의 서버(AWS)에 붙는다.
    // - A: 가짜 클라이언트가 먼저 들어가 호스트. 정해 둔 스냅샷을 보내고 에디터(게스트) 화면을 검사한다.
    // - B: 에디터가 먼저 들어가 호스트. 가짜 게스트가 요청을 보내고, 가짜 게스트가 받은 것을 검사한다.
    //
    // 필요: 그 서버가 feature/event-channel 이후 빌드여야 event·guestEvent를 전달한다(main은 버림).
    // 공용 서버라 한 테스트가 방 1개·2명만 쓰고, 끝날 때 나간다. 테스트는 차례로 돌아 동시에 방 1개다.
    // 게임 클래스(Assembly-CSharp)를 참조하려고 EditMode 테스트(Editor 폴더)에서 EnterPlayMode로 들어간다.
    // 시작 씬은 playModeStartScene으로 메인 메뉴를 쓰므로 에디터에 열린 씬은 건드리지 않는다.
    [Category("NetworkSync")]
    public class TestNetworkSync
    {
        private const string MainMenuScenePath = "Assets/00. Scenes/MainMenu.unity";
        private const string PreviousStartSceneKey = "TestNetworkSync.PreviousStartScene";
        private const float TimeoutSeconds = 10f;
        private const int GameSceneBuildIndex = 1;

        // ItemData.tsv 1 = ClownFish
        private const int ClownFishItemId = 1;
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

            if (Application.isPlaying)
                yield return new ExitPlayMode();

            RestoreStartScene();
        }

        // 실제 게임의 나가기(QuitGame)와 같은 길로 끊는다.
        // 연결된 채로 플레이 모드를 끄면 RoomClient.RunAsync의 finally가 이미 파괴된 RoomClient의
        // destroyCancellationToken을 읽어 MissingReferenceException 로그를 남기고, 테스트가 그 로그로 실패한다.
        private static IEnumerator LeaveRoom()
        {
            bool isPlaying = Application.isPlaying;
            bool hasRoomClient = RoomClient.IsInitialized;
            if (isPlaying == false || hasRoomClient == false) yield break;
            if (RoomClient.Instance.IsBusy == false) yield break;

            RoomClient.Instance.QuitGame().Forget();
            yield return WaitUntil(() => RoomClient.Instance.IsBusy == false, "RoomClient 나가기");
        }

        // ── A. 에디터 = 게스트 ──

        // A1: 호스트 물고기 상태 Idle → Runaway → Idle 이 게스트 도망 연출(파티클·애니 속도)로 그대로 보인다.
        [UnityTest]
        public IEnumerator A1_GuestFollowsHostRunawayVisual()
        {
            UseMainMenuAsStartScene();
            yield return new EnterPlayMode();
            yield return PrepareRoomClient();

            string roomCode = NewRoomCode();
            Task<FakeRoomPeer> joinHost = FakeRoomPeer.JoinAsync(serverUrl, roomCode, "가짜 호스트");
            yield return WaitForTask(joinHost, $"가짜 호스트 입장 ({serverUrl}가 열려 있는지 확인)");
            peer = joinHost.Result;
            Assert.IsTrue(peer.Me.IsHost, "먼저 들어간 가짜 클라이언트가 호스트가 아니다");

            RoomClient.Instance.Join(roomCode, "에디터 게스트", Color.white);
            yield return WaitUntil(IsInGameScene, "에디터 게스트가 게임 씬에 들어감");
            Assert.IsFalse(RoomClient.Instance.Me.IsHost, "에디터가 게스트가 아니다");

            Vector3 fishPosition = RoomClient.Instance.LocalPlayer.Body.transform.position + new Vector3(6f, 0f, 0f);
            FishState fish = new FishState
            {
                WorldItemId = TestFishWorldItemId,
                ItemId = ClownFishItemId,
                X = fishPosition.x,
                Y = fishPosition.y,
                ScaleX = 1f,
                Angle = 0f,
                CurrentState = "Idle",
            };

            lastSnapshotSend = Task.CompletedTask;
            FishStateManager fishManager = null;
            yield return WaitUntil(() => TryGetGuestFish(out fishManager), "게스트에 물고기가 생김",
                () => SendGuestSnapshot(fish));
            Assert.IsNotNull(fishManager.RunawayParticle, "흰동가리 프리팹에 RunawayParticle이 없다");
            Assert.IsFalse(fishManager.RunawayParticle.activeSelf, "Idle인데 도망 파티클이 켜져 있다");

            fish.CurrentState = "Runaway";
            yield return WaitUntil(() => fishManager.RunawayParticle.activeSelf, "Runaway → 도망 파티클 켜짐",
                () => SendGuestSnapshot(fish));
            if (fishManager.Animator != null)
                Assert.AreEqual(20f, fishManager.Animator.speed, "Runaway 애니 속도");

            fish.CurrentState = "Idle";
            yield return WaitUntil(() => fishManager.RunawayParticle.activeSelf == false, "Idle → 도망 파티클 꺼짐",
                () => SendGuestSnapshot(fish));
            if (fishManager.Animator != null)
                Assert.AreEqual(1f, fishManager.Animator.speed, "Idle 애니 속도");
        }

        // ── B. 에디터 = 호스트 ──

        // B1: 게스트 리스폰 요청(guestEvent) → 호스트가 그 플레이어를 죽이고 respawnStarted를 한 번 알린다.
        [UnityTest]
        public IEnumerator B1_GuestRespawnRequestComesBackAsOneEvent()
        {
            UseMainMenuAsStartScene();
            yield return new EnterPlayMode();
            yield return PrepareRoomClient();

            string roomCode = NewRoomCode();
            RoomClient.Instance.Join(roomCode, "에디터 호스트", Color.white);
            yield return WaitUntil(IsInGameScene, "에디터 호스트가 게임 씬에 들어감");
            Assert.IsTrue(RoomClient.Instance.Me.IsHost, "에디터가 호스트가 아니다 (방 코드가 겹쳤는지 확인)");

            Task<FakeRoomPeer> joinGuest = FakeRoomPeer.JoinAsync(serverUrl, roomCode, "가짜 게스트");
            yield return WaitForTask(joinGuest, "가짜 게스트 입장");
            peer = joinGuest.Result;
            yield return WaitUntil(() => RoomClient.Instance.RemoteCount == 2, "호스트에 가짜 게스트 플레이어가 생김");

            yield return WaitForTask(peer.SendAsync(new GuestEventMessage { Kind = "respawn" }), "리스폰 요청 보내기");
            yield return WaitUntil(() => CountRespawnStarted(peer.Me.Id) > 0, "가짜 게스트가 respawnStarted를 받음");

            // 죽어 있는 동안 같은 알림이 또 오지 않는지 조금 더 듣는다.
            yield return new WaitForSecondsRealtime(1f);
            Assert.AreEqual(1, CountRespawnStarted(peer.Me.Id), "respawnStarted는 한 번만 와야 한다");
        }

        // ── 준비 ──

        private static void UseMainMenuAsStartScene()
        {
            SceneAsset previous = EditorSceneManager.playModeStartScene;
            string previousPath = previous != null ? AssetDatabase.GetAssetPath(previous) : "";
            SessionState.SetString(PreviousStartSceneKey, previousPath);
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(MainMenuScenePath);
        }

        private static void RestoreStartScene()
        {
            string previousPath = SessionState.GetString(PreviousStartSceneKey, "");
            EditorSceneManager.playModeStartScene = previousPath == ""
                ? null
                : AssetDatabase.LoadAssetAtPath<SceneAsset>(previousPath);
        }

        private IEnumerator PrepareRoomClient()
        {
            yield return WaitUntil(() => RoomClient.IsInitialized, "RoomClient 준비");

            serverUrl = new SerializedObject(RoomClient.Instance).FindProperty("url").stringValue;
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

        // ── A 도우미 ──

        // 초기값을 여기서 주지 않는다. EnterPlayMode의 도메인 다시 읽기 뒤 테스트 객체가 생성자 없이 복원되면
        // 필드 초기값이 빠져 null이 된다(첫 실행 A1 NullReferenceException). A1이 플레이 모드 안에서 채운다.
        private Task lastSnapshotSend;

        // 실제 호스트처럼 스냅샷을 계속 보낸다. 앞의 전송이 끝나야 다음 것을 보낸다.
        private void SendGuestSnapshot(FishState fish)
        {
            if (lastSnapshotSend.IsCompleted == false) return;

            SnapshotMessage snapshot = new SnapshotMessage
            {
                Players = Array.Empty<PlayerState>(),
                Fishes = new[] { fish },
                Planks = Array.Empty<PlankState>(),
                InventoryEntries = Array.Empty<InventoryEntryState>(),
                // 0이면 게스트가 게임 오버로 판정한다.
                ActivePlayerCount = 2,
                IsDay = true,
            };
            lastSnapshotSend = peer.SendAsync(snapshot);
        }

        private static bool TryGetGuestFish(out FishStateManager fishManager)
        {
            fishManager = null;
            if (WorldItemRegistry.Instance.TryGetWorldItem(TestFishWorldItemId, out WorldItem worldItem) == false)
                return false;

            fishManager = worldItem.GetComponent<FishStateManager>();
            return fishManager != null;
        }

        // ── B 도우미 ──

        private int CountRespawnStarted(string playerId)
        {
            int count = 0;
            foreach (string json in peer.ReceivedOfType("event"))
            {
                foreach (GameEvent gameEvent in JsonConvert.DeserializeObject<EventMessage>(json).Events)
                {
                    bool isRespawnStarted = gameEvent.Kind == "respawnStarted";
                    bool isForPlayer = gameEvent.PlayerId == playerId;
                    if (isRespawnStarted && isForPlayer)
                        count++;
                }
            }

            return count;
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
