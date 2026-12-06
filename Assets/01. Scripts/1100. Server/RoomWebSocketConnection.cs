using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HelloServer
{
    public sealed class RoomWebSocketConnection : IDisposable
    {
        private readonly ClientWebSocket socket = new ClientWebSocket();
        private readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);

        public bool IsClosing { get; private set; }

        public Task ConnectAsync(Uri uri, CancellationToken token)
        {
            return socket.ConnectAsync(uri, token);
        }

        public async Task SendTextAsync(string json, CancellationToken token)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            await sendLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                if (socket.State != WebSocketState.Open)
                    throw new InvalidOperationException($"Cannot send a room message while the socket is {socket.State}.");
                await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token)
                    .ConfigureAwait(false);
            }
            finally
            {
                sendLock.Release();
            }
        }

        // null means the peer sent a Close frame. Decode only after the complete UTF-8 message arrives.
        public async Task<string> ReceiveTextAsync(CancellationToken token)
        {
            byte[] buffer = new byte[4096];
            using (var message = new MemoryStream())
            {
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                        return null;

                    if (result.MessageType != WebSocketMessageType.Text)
                        throw new InvalidDataException("Room messages must use WebSocket text frames.");

                    message.Write(buffer, 0, result.Count);
                }
                while (result.EndOfMessage == false);

                return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            }
        }

        public async Task CloseOutputAsync(CancellationToken token)
        {
            IsClosing = true;
            await sendLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Leave Room", token)
                        .ConfigureAwait(false);
            }
            finally
            {
                sendLock.Release();
            }
        }

        public void Dispose()
        {
            socket.Dispose();
        }
    }
}
