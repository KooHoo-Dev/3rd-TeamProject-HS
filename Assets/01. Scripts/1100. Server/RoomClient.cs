using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.WebSockets;
using System.Text;
#if UNITY_WEBGL && !UNITY_EDITOR
// 웹 빌드에서는 .NET 소켓이 동작하지 않아 브라우저 WebSocket을 쓰는 대역으로 바꿔 끼운다. (WebGLClientWebSocket.cs)
using ClientWebSocket = HelloServer.WebGLClientWebSocket;
#endif
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using TMPro;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using WeGotOne;
using WeGotOne.Fish_Interface;

namespace HelloServer
{
    // RoomClient가 서버와의 네트워크 작업을 담당한다.
    // 송신, 수신 등을 모두 처리하는 객체
    // 씬에 종속적이지 않음
    public class RoomClient : SingletonBase<RoomClient>
    {
        [Header("서버")]
        // 웹소켓 주소. http 가 아니라 ws로 시작.
        [SerializeField]
        private string url = "ws://localhost:5000/room";

        // 서버에 알릴 내 이름.
        [SerializeField] private string nickName = "이름없음";

        // 들어갈 방.
        [SerializeField] private string roomCode = "ABCD";
        
        [SerializeField] private Color playerColor = Color.white;

        [Header("장면")]
        // 내가 조종하는 캐릭터. 씬에 미리 놓아 둔다.
        // 8/28 수정 : 예시 플레이어인 LocalPlayer를 제거하고 프로젝트에서 사용하는 플레이어 컨트롤러로 변경
        // 남이 들어올 때마다 이걸로 하나씩 만든다.
        [SerializeField] private PlayerController remotePrefab;
        private PlayerController localPlayer;
        private Image staminaGauge;
        private GameObject up;
        private GameObject down;

        [Header("보내기")]
        // 초당 몇 번 내 위치를 보낼지.
        // 서버가 뿌리는 횟수와는 별개. (그쪽은 appsettings.json)
        // 보내는 쪽이 더 자주 보내도 되지만, 받는 쪽이 그만큼 자주 보게 되지는 않는다.
        [SerializeField]
        private float sendPerSecond = 20f;

        // 보내는 float를 소수 몇 자리까지 남길지. 위치 0.001 단위, 회전 쿼터니언 0.001(약 0.1도)이면 화면에서 차이가 안 보인다.
        // 기본 출력(-12.345678)보다 글자 수가 줄어 스냅샷 크기가 준다.
        private const int SentFloatDecimals = 3;

        private static readonly JsonSerializerSettings sendSettings = new()
        {
            Converters = { new RoundedFloatConverter(SentFloatDecimals) }
        };

        [SerializeField] private Transform spawnPoint;

        // 서버가 정해 준 내 정보. welcome 을 받기 전에는 비어 있다.
        public User Me { get; private set; }

        // 화면에 그리는 일은 RoomLobby 가 한다. 여기는 선을 타는 일만 한다.
        public int RemoteCount => remotes.Count;

        public Dictionary<string, PlayerController> Remotes => remotes;

        public PlayerController Local => localPlayer;

        // 이름표에 표시하는 번호와 같은 입장 순서로 조회합니다 (1부터 시작).
        public PlayerController GetPlayerByNumber(int playerNumber)
        {
            return remotes[$"u{cameraIdList[playerNumber - 1]}"];
        }

        public GuestInputGroupMessage GuestInputGroupMessage { get; private set; }
        public GuestInputMessage GuestInputMessage { get; private set; }
        public SnapshotMessage SnapshotMessage { get; private set; }

        private ClientWebSocket socket;
        // 연결 하나에 토큰 하나. 연결이 끝나면 취소해 그 연결의 SendLoop를 끝낸다.
        // destroyCancellationToken만 쓰면 DontDestroyOnLoad라 나가도 취소되지 않아 재입장 때 SendLoop가 겹친다.
        private CancellationTokenSource connectionCancellation;
        // 한 소켓에 동시에 두 번 보내면 안 된다. SendLoop와 따로 보내는 것(종료 통보·채팅 등)도 이 lock을 쓴다.
        private readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);

        // 남들. 번호로 찾는다.
        // private readonly Dictionary<string, RemotePlayer> remotes = new Dictionary<string, RemotePlayer>();

        // SSG 커스텀 : 플레이어 맞춰서 편집
        private readonly Dictionary<string, PlayerController> remotes = new Dictionary<string, PlayerController>();
        private readonly HashSet<string> arrivedPlayerIds = new HashSet<string>();
        // 호스트가 만든 "한 번만 일어나는 일". 다음 스냅샷 직전에 묶어 보낸다.
        private readonly List<GameEvent> pendingEvents = new List<GameEvent>();
        private readonly List<string> cameraIdList = new List<string>();

        // 오간 말. 너무 쌓이지 않게 앞에서부터 버린다.
        private readonly List<string> chatLog = new List<string>();

        // 채팅 정보 필드 폐기
        // private const int ChatKeep = 12;

        private WorldItemSnapshotSynchronizer worldItemSynchronizer;

        #region unity method

        protected override void OnInitialize()
        {
            base.OnInitialize();
            // true로 해둬야 백그라운드에서도 데이터 수신 가능
            Application.runInBackground = true;
        }

        protected override void OnDestroy()
        {
            connectionCancellation?.Cancel();
            socket?.Dispose();
            base.OnDestroy();
        }

        #endregion

        public void Join(string code, string who, Color color)
        {
            if (IsBusy) return;
            
            roomCode = code;
            nickName = who;
            playerColor = color;
            serverCloseTime = -1f;

            RunAsync().Forget();
        }
        
        public bool IsBusy { get; private set; }

        // ── 서버 입장 대기·종료 예고 ──
        // 서버 동시 접속이 꽉 차서 기다리는 순번. 0이면 기다리는 중이 아니다. 메인 메뉴가 그린다.
        public int QueuePosition { get; private set; }
        // 서버가 꺼지는 시각(Time.realtimeSinceStartup 기준). 예고를 받기 전에는 -1.
        private float serverCloseTime = -1f;
        // 서버가 꺼질 때까지 남은 초. 예고를 받기 전에는 -1.
        public float SecondsUntilServerClose =>
            serverCloseTime < 0f ? -1f : Mathf.Max(0f, serverCloseTime - Time.realtimeSinceStartup);

        // 서버가 다듬어 알려 준 방 코드. abcd 로 쳐도 ABCD 가 옴.
        public string RoomCode { get; private set; }

        // 방에서 오간 말. 로비가 그대로 그린다.
        public IReadOnlyList<string> ChatLog => chatLog;
        public PlayerController LocalPlayer => localPlayer;

        // 옵션 창의 리스폰 버튼. 호스트는 바로 죽고, 게스트는 호스트에게 요청만 보낸다.
        public void RequestRespawn()
        {
            if (Me == null) return;

            if (Me.IsHost)
            {
                if (localPlayer != null) localPlayer.StartRespawn();
                return;
            }

            SendAsync(new GuestEventMessage { Kind = "respawn" }).Forget();
        }

        // 호스트에서 일어난 일을 게스트에게 알린다. 호스트가 아니면 무시한다.
        public void SendEvent(GameEvent gameEvent)
        {
            if (Me == null || Me.IsHost == false) return;

            pendingEvents.Add(gameEvent);
        }

        // 접속하고, 이름을 알리고, 끊길 때까지 듣는다.
        // 어느 쪽이 먼저 끊든 연결 종료는 수신 루프가 알아채고, 정리는 아래 finally 한 곳에서 한다.
        private async UniTaskVoid RunAsync()
        {
            IsBusy = true;
            socket = new ClientWebSocket();
            // finally는 RoomClient가 파괴된 뒤에도 돈다. 파괴된 뒤 destroyCancellationToken을 읽으면 MissingReferenceException이 나므로 살아 있을 때 받아 둔다.
            CancellationToken destroyToken = destroyCancellationToken;
            connectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(destroyToken);
            CancellationToken token = connectionCancellation.Token;
            UniTask sendLoop = UniTask.CompletedTask;

            // 방 코드는 주소에 실어 보낸다.  ws://localhost:5000/room?code=ABCD
            string full = $"{url}?code={UnityWebRequest.EscapeURL(roomCode)}";
            try
            {
                try
                {
                    await socket.ConnectAsync(new Uri(full), token).AsUniTask();
                }
                catch (WebSocketException e)
                {
                    // 서버가 안 켜져 있는 것은 오류가 아니라 흔한 일이다.
                    Debug.LogWarning($"[방] 접속하지 못했다. 서버가 켜져 있는지, 방 코드가 맞는지 확인 : {e.Message}");
                    return;
                }

                Debug.Log($"[방] {full} 에 접속.  : {nickName}");
                // 첫 마디는 반드시 hello 다. 서버가 이걸 받아야 번호를 줌.
                // 서버가 꽉 찼으면 자리가 날 때까지 hello는 서버에 쌓여 있다.
                await SendAsync(new HelloMessage { NickName = nickName, R = playerColor.r, G = playerColor.g, B = playerColor.b });
                // 대기열에 섰으면 메인 메뉴에서 기다린다. welcome을 받아야 게임 씬으로 간다.
                string welcomeJson = await WaitForWelcomeAsync(token);
                if (welcomeJson == null) return;

                await SceneManager.LoadSceneAsync(1).ToUniTask(cancellationToken: token);
                // 게임 씬 오브젝트의 Start가 끝난 뒤에 welcome을 처리한다.
                // 바로 처리하면 OnWelcome의 StartTutorial 뒤에 TutorialManager.Start가 튜토리얼 화면을 다시 끈다.
                // 다음 프레임의 LastUpdate는 그 프레임 Update 단계의 Start 호출보다 늦다.
                await UniTask.NextFrame(PlayerLoopTiming.LastUpdate, token);
                Handle(welcomeJson);
                // 보내기는 따로 돈다. 듣는 동안에도 계속 보내야함.
                sendLoop = SendLoop(token);
                await ReceiveLoopAsync(token);
            }
            catch (Exception e) when (e is OperationCanceledException || e is ObjectDisposedException || e is WebSocketException)
            {
                // QuitGame의 Dispose, 앱 종료, 서버 쪽 끊김(Abort·TCP 끊김)이 모두 여기로 온다.
                Debug.Log($"[방] 연결 종료 : {e.GetType().Name}");
            }
            finally
            {
                // 1. 이 연결의 SendLoop를 끝낸다.  2. 소켓 정리.  3. 상태 정리.  4. 메인 메뉴로.
                connectionCancellation.Cancel();
                socket.Dispose();
                await sendLoop;
                connectionCancellation.Dispose();
                connectionCancellation = null;
                socket = null;

                ClearInfo();
                Me = null;
                QueuePosition = 0;
                IsBusy = false;

                if (destroyToken.IsCancellationRequested == false &&
                    SceneManager.GetActiveScene().buildIndex != 0)
                {
                    SceneManager.LoadScene(0);
                }
            }
        }

        #region 듣기

        // welcome이 올 때까지 듣는다. 그 전에 오는 것은 대기 순번(queued)과 종료 예고(serverClosing)뿐이다.
        // 서버가 들이지 않고 닫으면(종료 중·방 정원 초과) null.
        private async UniTask<string> WaitForWelcomeAsync(CancellationToken token)
        {
            while (true)
            {
                string json = await socket.ReceiveTextAsync(token).AsUniTask();
                if (json == null)
                {
                    Debug.LogWarning($"[방] 서버가 입장 전에 연결을 닫았다 : {socket.CloseStatusDescription}");
                    return null;
                }

                await UniTask.Yield(PlayerLoopTiming.Update, token);
                string type = JsonConvert.DeserializeObject<TypeOnly>(json).Type;
                if (type == "welcome")
                {
                    QueuePosition = 0;
                    return json;
                }

                Handle(json);
            }
        }

        // 끊길 때까지 계속 듣는다. 끊김은 예외(RunAsync에서 처리) 또는 Close 프레임(null)으로 온다.
        private async UniTask ReceiveLoopAsync(CancellationToken token)
        {
            // 첫 바퀴는 LastUpdate에서 들어온다. Handle 뒤로는 늘 Update 안이다.
            bool isInsideUpdate = false;
            while (true)
            {
                Task<string> receiving = socket.ReceiveTextAsync(token);
                // 이미 도착해 있던 메시지는 기다리지 않고 이번 Update에서 이어서 처리한다.
                // 메시지마다 한 프레임씩 기다리면 이벤트 뒤 스냅샷이 한 프레임 늦고, 프레임당 하나만 처리해 쌓인다.
                bool canHandleThisFrame = isInsideUpdate && receiving.IsCompleted;
                string json = await receiving.AsUniTask();
                if (json == null)
                {
                    Debug.Log("[방] 서버가 연결을 닫았다");
                    return;
                }

                // 호스트가 게스트 입력 받아오거나, 게스트가 호스트 스냅샷 받아오는 시점을 Update 이전으로 고정.
                // 본 스레드로 돌아온 뒤 유니티 오브젝트를 만진다.
                if (canHandleThisFrame == false)
                    await UniTask.Yield(PlayerLoopTiming.Update, token);
                Handle(json);
                isInsideUpdate = true;
            }
        }

        // 클라이언트 쪽 퇴장 통보. Close 프레임을 보내고 소켓을 닫아 수신 루프를 끝낸다.
        // 상태 정리와 씬 이동은 RunAsync의 finally가 한다.
        public async UniTask QuitGame()
        {
            ClientWebSocket currentSocket = socket;
            if (currentSocket == null) return;

            try
            {
                await currentSocket.CloseRoomAsync(sendLock, destroyCancellationToken).AsUniTask();
            }
            catch (Exception e) when (e is WebSocketException || e is ObjectDisposedException || e is OperationCanceledException)
            {
                // 이미 끊긴 연결이다.
            }
            finally
            {
                // 서버 응답을 기다리지 않고 수신 루프를 바로 끝낸다.
                currentSocket.Dispose();
            }
        }

        // 받은 글자 하나를 종류에 따라 나눠 준다.
        private void Handle(string json)
        {
            // JsonUtility => Newtonsfot.Json의 Json Utility로 변경됨.

            string type = JsonConvert.DeserializeObject<TypeOnly>(json).Type;

            switch (type)
            {
                case "welcome": OnWelcome(JsonConvert.DeserializeObject<WelcomeMessage>(json)); break;
                case "join": OnJoin(JsonConvert.DeserializeObject<JoinMessage>(json)); break;
                case "leave": OnLeave(JsonConvert.DeserializeObject<LeaveMessage>(json)); break;
                case "inputGroup":
                    OnGuestInputGroup(JsonConvert.DeserializeObject<GuestInputGroupMessage>(json)); break;
                case "snapshot": OnSnapshot(InflateSnapshot(json)); break;
                case "event": OnEvent(JsonConvert.DeserializeObject<EventMessage>(json)); break;
                case "guestEvent": OnGuestEvent(JsonConvert.DeserializeObject<GuestEventMessage>(json)); break;
                case "queued": OnQueued(JsonConvert.DeserializeObject<QueuedMessage>(json)); break;
                case "serverClosing": OnServerClosing(JsonConvert.DeserializeObject<ServerClosingMessage>(json)); break;
                default: Debug.Log($"[방] 등록되지 않은 종류(type) : {type}"); break;
            }
        }

        private void OnSnapshot(SnapshotMessage message)
        {
            if (Me.IsHost)
            {
                SnapshotMessage = message;
                return;
            }

            foreach (PlayerState state in message.Players)
            {
                if (remotes.TryGetValue(state.Id, out PlayerController remote))
                {
                    remote.ApplySnapshot(state, state.IsLeftGrab, state.IsRightGrab);
                }
            }
            
            // 스냅샷의 다리 개수만큼 게스트의 다리 오브젝트 활성화
            // BridgeManager.Instance.BuildBridgeWithoutCost(message.CurrentBridgeCount);
            BridgeManager.Instance.ApplySnapshot(message.CurrentBridgeCount);
            if (worldItemSynchronizer == null)
            {
                worldItemSynchronizer = WorldItemSnapshotSynchronizer.Instance;
            }
            worldItemSynchronizer.ApplySnapshot(message);
            
            GameManager.Instance.ApplySnapshot(message.ActivePlayerCount, message.ArrivedPlayerCount);
            InventoryItemDB.Instance.ApplySnapshot(message.InventoryEntries);
            if (DayLoop.Instance != null)
            {
                // 앞서 작성한 DayApplyFromNetwork 메서드를 호출해 상태가 다를 때만 연출을 깨웁니다.
                DayLoop.Instance.DayApplyFromNetwork(message.IsDay);
            }
            
            if (TutorialManager.Instance != null)
                TutorialManager.Instance.UpdateReadyState(message.TutorialReadyCount, message.TutorialTotalCount, message.IsStartButtonPressed, message.IsTutorialEnd);
            SnapshotMessage = message;
        }

        private void OnGuestInputGroup(GuestInputGroupMessage message)
        {
            if (Me.IsHost == false)
            {
                Debug.LogWarning("[방] 게스트가 게스트 입력 모음을 받았다. 서버 코드 문제");
                return;
            }

            List<GuestInputMessage> inputs = message.Inputs;
            for (int i = 0; i < inputs.Count; i++)
            {
                GuestInputMessage input = inputs[i];
                if (input == null)
                {
                    continue;
                }
                
                if (remotes.TryGetValue(input.Id, out PlayerController remote) == false) continue;
                remote.ApplyInput(new Vector2(input.X, input.Y), input.IsLeftShiftHold, input.IsRightShiftHold, input.IsBuildKeyHold);
            }

            GuestInputGroupMessage = message;
        }

        // 게스트: 호스트에서 한 번 일어난 일을 같은 순간에 재생한다.
        private void OnEvent(EventMessage message)
        {
            if (Me.IsHost || message.Events == null) return;

            foreach (GameEvent gameEvent in message.Events)
            {
                switch (gameEvent.Kind)
                {
                    case "respawnStarted":
                        if (remotes.TryGetValue(gameEvent.PlayerId, out PlayerController player))
                            player.StartRespawn();
                        break;
                    case "itemPickedUp":
                        AudioManager.Instance.PlaySfx(AudioManager.Sfx.GetItem);
                        break;
                    case "fishSmashed":
                    case "fishSmashSound":
                        if (WorldItemRegistry.Instance.TryGetWorldItem(gameEvent.WorldItemId, out WorldItem worldItem) &&
                            worldItem.TryGetComponent(out FishStateManager fish))
                            fish.PlaySmashEffect(gameEvent.Pitch, withParticle: gameEvent.Kind == "fishSmashed");
                        break;
                    case "fishPunched":
                        PlayFishPunch(gameEvent);
                        break;
                    case "octopusShot":
                        PlayOctopusShot(gameEvent);
                        break;
                    default: Debug.Log($"[방] 등록되지 않은 이벤트(kind) : {gameEvent.Kind}"); break;
                }
            }
        }

        // 게스트: 호스트 새우가 펀치했다. 펀치 판정·넉백은 호스트 몫이고 여기서는 파티클만 보여 준다.
        // 그 사이 물고기가 사라졌으면(풀 반환) 보여 줄 것이 없다.
        private void PlayFishPunch(GameEvent gameEvent)
        {
            if (WorldItemRegistry.Instance.TryGetWorldItem(gameEvent.WorldItemId, out WorldItem shrimpItem) == false)
                return;

            shrimpItem.GetComponentInChildren<ShrimpPunch>().PlayPunchEffect();
        }

        // 게스트: 호스트 문어가 그 플레이어에게 먹물 탄을 쐈다. 같은 탄을 내 화면의 그 플레이어 쪽으로 쏜다.
        private void PlayOctopusShot(GameEvent gameEvent)
        {
            if (WorldItemRegistry.Instance.TryGetWorldItem(gameEvent.WorldItemId, out WorldItem octopusItem) == false)
                return;
            if (remotes.TryGetValue(gameEvent.PlayerId, out PlayerController targetPlayer) == false)
                return;

            FishOctopusState.FireBullet(octopusItem.GetComponent<FishStateManager>(), targetPlayer.Body.transform.position);
        }

        // 호스트: 게스트가 보낸 요청. Id는 서버가 넣어 준 보낸 사람이다.
        private void OnGuestEvent(GuestEventMessage message)
        {
            if (Me.IsHost == false) return;

            if (message.Kind == "respawn" && remotes.TryGetValue(message.Id, out PlayerController player))
                player.StartRespawn();
        }
        
        private void ClearInfo()
        {
            for (int i = 0; i < cameraIdList.Count; i++)
            {
                string id = $"u{cameraIdList[i]}";

                if (remotes.TryGetValue(id, out PlayerController player))
                {
                    if (player != null)
                    {
                        Destroy(player.gameObject);
                    }
                }
            }

            remotes.Clear();
            cameraIdList.Clear();
            arrivedPlayerIds.Clear();
            pendingEvents.Clear();

            localPlayer = null;
        }

        private void OnQueued(QueuedMessage message)
        {
            QueuePosition = message.Position;
            Debug.Log($"[방] 서버가 꽉 차서 기다린다. 대기 {message.Position}번");
        }

        // 남은 시간이 0이 되면 서버가 연결을 끊고, RunAsync가 메인 메뉴로 보낸다.
        private void OnServerClosing(ServerClosingMessage message)
        {
            serverCloseTime = Time.realtimeSinceStartup + message.SecondsLeft;
            Debug.LogWarning($"[방] 서버 종료 예고. {message.SecondsLeft}초 뒤 꺼진다");
        }

        private void OnWelcome(WelcomeMessage message)
        {
            ClearInfo();
            
            Me = message.User;
            RoomCode = message.RoomCode;
            
            GameManager.Instance.ResetNetworkPlayerCounts();
            arrivedPlayerIds.Clear();

            // 자기 자신 포함 모두 스폰
            // 자기 자신은 입력값을 전달해줘야함
            // 입력값 전달은 호스트 여부에 따라 달라짐
            // 호스트이면 즉시 반영
            // 게스트이면 호스트 스냅샷만 반영 (입력값 비활성화)
            if (Spawn(message.User)) GameManager.Instance.AddPlayer();
            UpdateUserText(true, message.User.Id);
            foreach (User user in message.Users)
            {
                if (Spawn(user)) GameManager.Instance.AddPlayer();
                UpdateUserText(true, user.Id);
            }

            remotes.TryGetValue(Me.Id, out PlayerController localPlayer);

            if (staminaGauge == null)
            {
                staminaGauge = GameObject.Find("Stamina Fill").GetComponent<Image>();
            }
            if (up == null)
            {
                up = GameObject.Find("Stamina Up");
            }
            if (down == null)
            {
                down = GameObject.Find("Stamina Down");
            }
            localPlayer.Body.StaminaGauge = staminaGauge;
            localPlayer.Body.up = up;
            localPlayer.Body.down = down;
            this.localPlayer = localPlayer;

            localPlayer.Setup(Me);
            TutorialManager.Instance.StartTutorial();
        }

        private void OnJoin(JoinMessage message)
        {
            if (Spawn(message.User))
            {
                GameManager.Instance.AddPlayer();
                // 중간 입장자도 현재 체크포인트를 스폰 위치로 받는다. (호스트만 적용)
                GameManager.Instance.UpdateSpawnPoint();
            }
            UpdateUserText(true, message.User.Id);
            Debug.Log($"[방] {message.User.NickName}({message.User.Id}) 이(가) 들어왔다");
        }

        private void OnLeave(LeaveMessage message)
        {
            if (remotes.TryGetValue(message.Id, out PlayerController remote) == false) return;

            if (Me.IsHost)
            {
                bool wasArrived = arrivedPlayerIds.Remove(message.Id);
                GameManager.Instance?.RemovePlayer(message.Id, remote.Body.IsStarved, wasArrived);
            }
            else
            {
                GameManager.Instance?.RemovePlayer();
            }

            remotes.Remove(message.Id);
            Destroy(remote.gameObject);
            UpdateUserText(false, message.Id);

            Debug.Log($"[방] {message.Id} 이(가) 나갔다");
        }

        // Spawn, Leave시 플레이어 텍스트 업데이트
        // 상당히 난잡함 (추후 리팩토링 필요)
        private void UpdateUserText(bool isAdd, string userId)
        {
            string id = userId.Substring(1);
            if (isAdd)
            {
                // Spawn될때
                // OnWelcome이나 OnJoin시 스폰되면 Id에 추가
                cameraIdList.Add(id);
            }
            else
            {
                // OnLeave시 플레이어가 나가면 Id에 없애기
                cameraIdList.Remove(id);
            }
            cameraIdList.Sort((a, b) => int.Parse(a).CompareTo(int.Parse(b)));
            for (int i = 0; i < cameraIdList.Count; i++)
            {
                string currentUserId = $"u{cameraIdList[i]}";
                PlayerController player = remotes[currentUserId];
                TMP_Text playerText = player.GetComponentInChildren<TMP_Text>();
                playerText.SetText($"{i+1}. {player.User.NickName}");
            }
        }

        public void SetPlayerArrived(string playerId, bool isArrived)
        {
            if (Me == null || Me.IsHost == false) return;

            if (isArrived)
            {
                arrivedPlayerIds.Add(playerId);
            }
            else
            {
                arrivedPlayerIds.Remove(playerId);
            }
        }
        
        public void AllRelease()
        {
            localPlayer.LeftBottomArm.Release();
            localPlayer.RightBottomArm.Release();

            foreach (var player in remotes)
            {
                player.Value.LeftBottomArm.Release();
                player.Value.RightBottomArm.Release();
            }
        }

        private bool Spawn(User user)
        {
            // 이미 있으면 만들지 않는다. welcome 과 join 이 겹칠 수 있다.
            // 호스트 O / Me O
            // InputBranch O
            // 호스트 O / Me X
            // InputBranch X
            // 호스트 X / Me O
            // InputBranch X
            // 호스트 X / Me X
            // InputBranch X
            // if (spawnPoint == null)
            // {
            //     spawnPoint = GameObject.FindGameObjectWithTag("Player Spawn Point").transform;
            // }
            Debug.Log($"[방] {user.NickName}({user.Id}) 이(가) 스폰한다");
            if (remotes.ContainsKey(user.Id)) return false;

            PlayerController remote = Instantiate(remotePrefab, spawnPoint.position, Quaternion.identity);
            if (Me.IsHost == false || (user.IsHost == false && Me.IsHost))
            {
                remote.GetComponentInChildren<PlayerInputBranch>().enabled = false;
            }
            //---몸체랑 리지드바디랑 따로라서 그거 다 긁어오는 코드임
            Rigidbody2D[] rigid = remote.GetComponentsInChildren<Rigidbody2D>();
            for (int i = 0; i < rigid.Length; i++)
            {
                if (Me.IsHost == false)
                {
                    rigid[i].bodyType = RigidbodyType2D.Kinematic;
                }
            }
            //---

            remote.Setup(user);

            remotes[user.Id] = remote;
            return true;
        }

        #endregion

        #region 보내기

        private async UniTask SendLoop(CancellationToken token)
        {
            int delay = (int)(1000f / sendPerSecond);
            try
            {
                while (true)
                {
                    // Update, FixedUpdate 이후 (게임 로직 처리 이후)
                    // 호스트는 스냅샷, 게스트는 게스트 인풋 전송
                    // WhenAll로하면 Delay가 나중에 완료되어서 PostLateUpdate 시점에 실행될거라 보장할 수 없음
                    await UniTask.Delay(delay, cancellationToken: token);
                    await UniTask.Yield(PlayerLoopTiming.LastUpdate, token);

                    // 아직 번호를 못 받았으면 보낼 것이 없다.
                    if (Me == null) continue;
                    await SendSnapshotOrInputMessage();
                }
            }
            catch (OperationCanceledException)
            {
                // 연결이 끝나 RunAsync가 토큰을 취소했다.
            }
            catch (Exception e)
            {
                // 게임 상태 계산 오류. 송신만 멈추고 연결 정리는 수신 루프 쪽에 맡긴다.
                Debug.LogException(e);
            }
        }

        private async UniTask SendSnapshotOrInputMessage()
        {
            if (Me.IsHost)
            {
                // 1. 스냅샷 객체 생성
                var snapshot = new SnapshotMessage();

                // 2. 월드 아이템은 Registry 기준으로 활성 객체만 패킹한다.
                if (worldItemSynchronizer == null)
                {
                    worldItemSynchronizer = WorldItemSnapshotSynchronizer.Instance;
                }
                worldItemSynchronizer.PackActiveWorldItems(snapshot);

                // 3. [플레이어 상태 연동]: 나와 다른 게스트 플레이어들의 상태 채우기
                var playerStates = new List<PlayerState>();
        
                // remotes에 자기 자신도 있어서 제거
                // AddPlayerState(playerStates, Me.Id);

                // 접속한 다른 원격 유저(게스트)들의 현재 씬 위치 추가
                foreach (var pair in remotes)
                {
                    if (pair.Value != null)
                    {
                        AddPlayerState(playerStates, pair.Key);
                    }
                }
                
                snapshot.Players = playerStates.ToArray();

                // bool hostHolding = localPlayer.IsBuild;
                // int guestHoldingCount = 0;
                // if (GuestInputGroupMessage != null)
                // {
                //     foreach (var input in GuestInputGroupMessage.Inputs)
                //     {
                //         if (input != null && input.IsBuildKeyHold) guestHoldingCount++;
                //     }
                // }
                // snapshot.TutorialReadyCount = (hostHolding ? 1 : 0) + guestHoldingCount;
                snapshot.TutorialReadyCount = TutorialManager.Instance.ReadyCount;
                snapshot.TutorialTotalCount = RemoteCount;
                snapshot.IsStartButtonPressed = TutorialManager.Instance.IsStartButtonPressed;
                snapshot.IsTutorialEnd = TutorialManager.Instance.IsTutorialEnd;

                snapshot.Players = playerStates.ToArray();
                if (DayLoop.Instance != null)
                {
                    snapshot.IsDay = (DayLoop.Instance.CurrentDayType == DayLoop.DayType.Day);
                }

                List<InventoryEntryState> inventoryEntries = new();
                foreach (KeyValuePair<int, int> pair in InventoryItemDB.Instance.EnumerateCounts())
                {
                    inventoryEntries.Add(new InventoryEntryState
                    {
                        ItemId = pair.Key,
                        Count = pair.Value,
                    });
                }

                snapshot.InventoryEntries = inventoryEntries.ToArray();

                snapshot.CurrentBridgeCount = BridgeManager.Instance.CurrentBridgeCount;
                snapshot.ActivePlayerCount = GameManager.Instance.ActivePlayerCount;
                snapshot.ArrivedPlayerCount = GameManager.Instance.ArrivedPlayerCount;

                // 5. 서버로 패킷 전송. 이번 틱에 쌓인 이벤트를 스냅샷보다 먼저 보낸다.
                if (pendingEvents.Count > 0)
                {
                    EventMessage eventMessage = new EventMessage { Events = pendingEvents.ToArray() };
                    pendingEvents.Clear();
                    await SendAsync(eventMessage);
                }

                SnapshotMessage = snapshot;
                await SendAsync(DeflateSnapshot(snapshot));
            }
            else
            {
                // 게스트는 자신의 키보드 입력을 전송
                Vector2 input = SimpleInput.GetMoveAxisRaw();
                Keyboard keyboard = Keyboard.current;
                Mouse mouse = Mouse.current;
                await SendInputMessages(input, mouse.leftButton.isPressed, mouse.rightButton.isPressed,
                    keyboard.fKey.isPressed);
            }
        }


        private async UniTask SendInputMessages(Vector2 input, bool leftGrab, bool rightGrab, bool buildKey)
        {
            // 플레이어 스스로의 입력 넣기
            GuestInputMessage = new GuestInputMessage
            {
                Id = Me.Id,
                X = input.x,
                Y = input.y,
                IsLeftShiftHold = leftGrab,
                IsRightShiftHold = rightGrab,
                IsBuildKeyHold = buildKey,
            };
            await SendAsync(GuestInputMessage);
        }

        public void Say(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            SendAsync(new ChatMessage { Text = text.Trim() }).Forget();
        }

        // 모든 송신은 여기 한 곳을 지난다. sendLock을 넘기는 곳도 여기뿐이다.
        // 송신 실패는 연결 종료 판단이 아니다. 끊김은 수신 루프가 알아채고 RunAsync가 정리한다.
        private async UniTask SendAsync(object message)
        {
            ClientWebSocket currentSocket = socket;
            CancellationTokenSource cancellation = connectionCancellation;
            if (currentSocket == null || cancellation == null) return;

            string json = JsonConvert.SerializeObject(message, sendSettings);
            try
            {
                await currentSocket.SendTextAsync(sendLock, json, cancellation.Token).AsUniTask();
            }
            catch (Exception e) when (e is WebSocketException || e is ObjectDisposedException || e is OperationCanceledException)
            {
                // 보내는 순간 끊겼다. 듣는 쪽 루프가 알아서 빠져나온다.
            }
        }

        // 스냅샷은 전송량 대부분을 차지해서 Deflate로 줄여 보낸다. WebGL·PC 빌드 모두 같은 방법이다.
        // 압축 결과는 바이트라 base64 글자로 담아 다른 메시지처럼 텍스트로 보낸다.
        public static DeflatedSnapshotMessage DeflateSnapshot(SnapshotMessage snapshot)
        {
            byte[] json = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(snapshot, sendSettings));
            using var compressed = new MemoryStream();
            using (var deflate = new DeflateStream(compressed, System.IO.Compression.CompressionLevel.Optimal))
            {
                deflate.Write(json, 0, json.Length);
            }
            return new DeflatedSnapshotMessage { Deflated = Convert.ToBase64String(compressed.ToArray()) };
        }

        public static SnapshotMessage InflateSnapshot(string json)
        {
            string deflated = JsonConvert.DeserializeObject<DeflatedSnapshotMessage>(json).Deflated;
            using var compressed = new MemoryStream(Convert.FromBase64String(deflated));
            using var deflate = new DeflateStream(compressed, CompressionMode.Decompress);
            using var reader = new StreamReader(deflate, Encoding.UTF8);
            return JsonConvert.DeserializeObject<SnapshotMessage>(reader.ReadToEnd());
        }

        #endregion

        private static Color ColorOf(string id)
        {
            int hash = 0;

            foreach (char c in id) hash = hash * 31 + c;

            return Color.HSVToRGB(Mathf.Abs(hash % 360) / 360f, 0.65f, 0.95f);
        }

        private void AddPlayerState(List<PlayerState> playerStates, string playerId)
        {
            // 내(호스트) 위치 정보 추가
            playerStates.Add(new PlayerState
            {
                Id = playerId,
                CurrentHunger = remotes[playerId].Body.CurrentStamina,
                Body = new PartState
                {
                    X = remotes[playerId].Body.transform.position.x,
                    Y = remotes[playerId].Body.transform.position.y,
                    Rotation = new Rotation()
                    {
                        X = remotes[playerId].Body.transform.rotation.x,
                        Y = remotes[playerId].Body.transform.rotation.y,
                        Z = remotes[playerId].Body.transform.rotation.z,
                        W = remotes[playerId].Body.transform.rotation.w,
                    }
                },
                LeftArmTop = new PartState
                {
                    X = remotes[playerId].LeftUpperArm.transform.position.x,
                    Y = remotes[playerId].LeftUpperArm.transform.position.y,
                    Rotation = new Rotation()
                    {
                        X = remotes[playerId].LeftUpperArm.transform.rotation.x,
                        Y = remotes[playerId].LeftUpperArm.transform.rotation.y,
                        Z = remotes[playerId].LeftUpperArm.transform.rotation.z,
                        W = remotes[playerId].LeftUpperArm.transform.rotation.w,
                    }
                },
                RightArmTop = new PartState
                {
                    X = remotes[playerId].RightUpperArm.transform.position.x,
                    Y = remotes[playerId].RightUpperArm.transform.position.y,
                    Rotation = new Rotation()
                    {
                        X = remotes[playerId].RightUpperArm.transform.rotation.x,
                        Y = remotes[playerId].RightUpperArm.transform.rotation.y,
                        Z = remotes[playerId].RightUpperArm.transform.rotation.z,
                        W = remotes[playerId].RightUpperArm.transform.rotation.w,
                    }
                },
                LeftArmBottom = new PartState
                {
                    X = remotes[playerId].LeftBottomArm.transform.position.x,
                    Y = remotes[playerId].LeftBottomArm.transform.position.y,
                    Rotation = new Rotation()
                    {
                        X = remotes[playerId].LeftBottomArm.transform.rotation.x,
                        Y = remotes[playerId].LeftBottomArm.transform.rotation.y,
                        Z = remotes[playerId].LeftBottomArm.transform.rotation.z,
                        W = remotes[playerId].LeftBottomArm.transform.rotation.w,
                    }
                },
                RightArmBottom = new PartState
                {
                    X = remotes[playerId].RightBottomArm.transform.position.x,
                    Y = remotes[playerId].RightBottomArm.transform.position.y,
                    Rotation = new Rotation()
                    {
                        X = remotes[playerId].RightBottomArm.transform.rotation.x,
                        Y = remotes[playerId].RightBottomArm.transform.rotation.y,
                        Z = remotes[playerId].RightBottomArm.transform.rotation.z,
                        W = remotes[playerId].RightBottomArm.transform.rotation.w,
                    }
                },
                IsLeftGrab = remotes[playerId].IsLeftGrab,
                IsRightGrab = remotes[playerId].IsRightGrab,
            });
        }

        private string GetJson(object message)
        {
            return JsonConvert.SerializeObject(message, Formatting.Indented);
        }
        
        [ContextMenu("Debug Snapshot")]
        private void DebugSnapshot()
        {
            Debug.Log(
                JsonConvert.SerializeObject(SnapshotMessage, Formatting.Indented)
            );
        }

        [ContextMenu("Debug InputGroup")]
        private void DebugInputGroup()
        {
            Debug.Log(
                JsonConvert.SerializeObject(GuestInputGroupMessage, Formatting.Indented));
        }

        [ContextMenu("Debug GuestInput")]
        private void DebugGuestInput()
        {
            Debug.Log(
                JsonConvert.SerializeObject(GuestInputMessage, Formatting.Indented)
            );
        }

        // 보내는 메시지의 float를 정해진 자리수로 반올림해 쓴다. 받을 때는 기본 읽기를 그대로 쓴다.
        private sealed class RoundedFloatConverter : JsonConverter<float>
        {
            private readonly int decimals;

            public RoundedFloatConverter(int decimals)
            {
                this.decimals = decimals;
            }

            public override bool CanRead => false;

            public override void WriteJson(JsonWriter writer, float value, JsonSerializer serializer)
            {
                writer.WriteValue(Math.Round((double)value, decimals));
            }

            public override float ReadJson(JsonReader reader, Type objectType, float existingValue, bool hasExistingValue,
                JsonSerializer serializer)
            {
                throw new NotSupportedException();
            }
        }
    }
}
