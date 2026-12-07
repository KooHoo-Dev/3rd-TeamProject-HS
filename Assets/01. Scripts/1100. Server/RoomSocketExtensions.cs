using System;
using System.IO;
using System.Net.WebSockets;
#if UNITY_WEBGL && !UNITY_EDITOR
// 웹 빌드에서는 .NET 소켓이 동작하지 않아 브라우저 WebSocket을 쓰는 대역으로 바꿔 끼운다. (WebGLClientWebSocket.cs)
using ClientWebSocket = HelloServer.WebGLClientWebSocket;
#endif
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HelloServer
{
    // 방 소켓 공통 작업. 상태(소켓·sendLock·토큰)는 호출하는 쪽(RoomClient)이 가진다.
    public static class RoomSocketExtensions
    {
        // 같은 소켓의 송신(메시지·종료 통보)은 모두 같은 sendLock을 넘겨야 한다.
        // ClientWebSocket은 송신을 한 번에 하나만 허용한다.
        public static async Task SendTextAsync(this ClientWebSocket socket, SemaphoreSlim sendLock,
                                               string json, CancellationToken token)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            await sendLock.WaitAsync(token);
            try
            {
                await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token);
            }
            finally
            {
                sendLock.Release();
            }
        }

        // 클라이언트 쪽 퇴장 통보. 진행 중인 송신이 끝난 뒤 Close 프레임을 보낸다.
        public static async Task CloseRoomAsync(this ClientWebSocket socket, SemaphoreSlim sendLock,
                                                CancellationToken token)
        {
            await sendLock.WaitAsync(token);
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Leave Room", token);
            }
            finally
            {
                sendLock.Release();
            }
        }

        // 수신은 루프 하나만 돌아서 lock이 없다. null = 상대가 Close 프레임을 보냄.
        // 긴 글자는 여러 조각으로 온다. UTF-8 글자가 조각 경계에서 나뉠 수 있어 바이트를 다 모은 뒤 한 번에 바꾼다.
        public static async Task<string> ReceiveTextAsync(this ClientWebSocket socket, CancellationToken token)
        {
            byte[] buffer = new byte[4096];
            using (var message = new MemoryStream())
            {
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                    if (result.MessageType == WebSocketMessageType.Close)
                        return null;

                    message.Write(buffer, 0, result.Count);
                }
                while (result.EndOfMessage == false);

                return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            }
        }
    }
}
