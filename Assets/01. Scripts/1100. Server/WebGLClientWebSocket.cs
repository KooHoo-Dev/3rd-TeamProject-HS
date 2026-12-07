#if UNITY_WEBGL && !UNITY_EDITOR
using System;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;

namespace HelloServer
{
    // 웹(WebGL) 빌드 전용 ClientWebSocket 대역.
    // 브라우저 안에서는 System.Net.WebSockets.ClientWebSocket 이 동작하지 않는다.
    // RoomClient·RoomSocketExtensions 가 쓰는 멤버(State, CloseStatusDescription, ConnectAsync, ReceiveAsync, SendAsync, CloseOutputAsync, Dispose)만
    // 같은 이름·같은 모양으로 만들고, 안쪽은 Assets/Plugins/WebGL/WebGLWebSocket.jslib 의 브라우저 WebSocket을 쓴다.
    // RoomClient.cs·RoomSocketExtensions.cs 맨 위의 using 별칭으로 웹 빌드에서만 ClientWebSocket 대신 이 클래스가 쓰인다.
    public sealed class WebGLClientWebSocket : IDisposable
    {
        [DllImport("__Internal")] private static extern int WS_Connect(string url);
        [DllImport("__Internal")] private static extern int WS_State(int id);
        [DllImport("__Internal")] private static extern int WS_WasClean(int id);
        [DllImport("__Internal")] private static extern string WS_CloseReason(int id);
        [DllImport("__Internal")] private static extern int WS_Receive(int id, IntPtr ptr, int cap);
        [DllImport("__Internal")] private static extern int WS_LastEnd(int id);
        [DllImport("__Internal")] private static extern int WS_Send(int id, string text);
        [DllImport("__Internal")] private static extern void WS_Close(int id, int code, string reason);
        [DllImport("__Internal")] private static extern void WS_Free(int id);

        // 0이면 아직 접속 전이거나 이미 지운 소켓
        private int id;

        // Dispose 뒤 받기·보내기는 ClientWebSocket처럼 ObjectDisposedException.
        // RoomClient.QuitGame 은 Dispose 로 수신 루프를 끝내고, 그 예외를 RunAsync 가 받는다.
        private bool disposed;

        // 서버가 닫으며 보낸 이유. 닫히기 전이면 null (ClientWebSocket과 같음).
        public string CloseStatusDescription { get; private set; }

        public WebSocketState State
        {
            get
            {
                if (id == 0) return WebSocketState.Closed;

                switch (WS_State(id))
                {
                    case 0: return WebSocketState.Connecting;
                    case 1: return WebSocketState.Open;
                    case 2: return WebSocketState.CloseSent;
                    default: return WebSocketState.Closed;
                }
            }
        }

        // 브라우저가 열림 또는 닫힘을 알려 줄 때까지 매 프레임 확인한다.
        public async Task ConnectAsync(Uri uri, CancellationToken cancellationToken)
        {
            id = WS_Connect(uri.ToString());

            while (WS_State(id) == 0)
            {
                await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
            }

            if (WS_State(id) != 1)
            {
                throw new WebSocketException($"접속하지 못했다: {uri}");
            }
        }

        // 받은 메시지가 올 때까지 매 프레임 확인한다.
        // 버퍼보다 긴 메시지는 조각으로 나눠 EndOfMessage=false 로 돌려준다(ClientWebSocket과 같음).
        public async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            while (true)
            {
                ThrowIfDisposed();

                int count = ReadInto(buffer);
                if (count >= 0)
                {
                    return new WebSocketReceiveResult(count, WebSocketMessageType.Text, WS_LastEnd(id) == 1);
                }

                if (State == WebSocketState.Closed)
                {
                    CloseStatusDescription = WS_CloseReason(id);

                    // 서버가 정상 종료하면 Close, 갑자기 끊기면 ClientWebSocket처럼 예외.
                    if (id != 0 && WS_WasClean(id) == 0)
                    {
                        throw new WebSocketException("연결이 끊겼다");
                    }
                    return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true);
                }

                await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
            }
        }

        // 브라우저 메시지 조각을 buffer 에 복사한다. 받은 게 없으면 -1.
        private int ReadInto(ArraySegment<byte> buffer)
        {
            if (id == 0) return -1;

            GCHandle handle = GCHandle.Alloc(buffer.Array, GCHandleType.Pinned);
            try
            {
                IntPtr ptr = handle.AddrOfPinnedObject() + buffer.Offset;
                return WS_Receive(id, ptr, buffer.Count);
            }
            finally
            {
                handle.Free();
            }
        }

        // RoomClient 는 텍스트(JSON)만 보낸다. 브라우저 WebSocket도 문자열로 보낸다.
        public Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            string text = Encoding.UTF8.GetString(buffer.Array, buffer.Offset, buffer.Count);
            if (id == 0 || WS_Send(id, text) == 0)
            {
                throw new WebSocketException("보내지 못했다: 연결이 열려 있지 않다");
            }
            return Task.CompletedTask;
        }

        public Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string statusDescription, CancellationToken cancellationToken)
        {
            if (id != 0)
            {
                WS_Close(id, (int)closeStatus, statusDescription ?? string.Empty);
            }
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            disposed = true;
            if (id == 0) return;

            WS_Free(id);
            id = 0;
        }

        private void ThrowIfDisposed()
        {
            if (disposed) throw new ObjectDisposedException(nameof(WebGLClientWebSocket));
        }
    }
}
#endif
