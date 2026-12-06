using System.Net;
using System.Net.WebSockets;
using System.Text;
using HelloServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
await using var app = builder.Build();
app.UseWebSockets();
string payload = new string('a', 4095) + "한글🐟" + new string('나', 3000);
var sent = new TaskCompletionSource<List<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
app.Run(async context =>
{
    using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
    switch (context.Request.Path.Value)
    {
        case "/fragments":
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            // Split the first Korean code point after its first byte and exceed the client buffer size.
            await socket.SendAsync(new ArraySegment<byte>(bytes, 0, 4096), WebSocketMessageType.Text, false, CancellationToken.None);
            await socket.SendAsync(new ArraySegment<byte>(bytes, 4096, bytes.Length - 4096), WebSocketMessageType.Text, true, CancellationToken.None);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
            break;
        case "/send":
            var received = new List<string>();
            byte[] buffer = new byte[4096];
            for (int i = 0; i < 20; i++)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);
                received.Add(Encoding.UTF8.GetString(message.ToArray()));
            }
            sent.SetResult(received);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
            break;
        case "/close":
            var closeResult = await socket.ReceiveAsync(new ArraySegment<byte>(new byte[16]), CancellationToken.None);
            if (closeResult.MessageType == WebSocketMessageType.Close)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "ack", CancellationToken.None);
            break;
        case "/cancel":
            try { await socket.ReceiveAsync(new ArraySegment<byte>(new byte[16]), CancellationToken.None); }
            catch (WebSocketException) { } // The client deliberately aborts an outstanding receive.
            break;
    }
});
await app.StartAsync();
string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>().Addresses.Single();
Uri Endpoint(string path) => new Uri(address.Replace("http:", "ws:") + path);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
CancellationToken token = deadline.Token;
int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    checks++;
    Console.WriteLine("PASS: " + name);
}
try
{
    using (var unopened = new RoomWebSocketConnection())
    {
        bool failed = false;
        try { await unopened.SendTextAsync("required", token); }
        catch (InvalidOperationException) { failed = true; }
        Check(failed, "required send on unopened connection fails visibly");
    }
    using (var blockedClose = new RoomWebSocketConnection())
    using (var closeDeadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(50)))
    {
        var sendLock = (SemaphoreSlim)typeof(RoomWebSocketConnection)
            .GetField("sendLock", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .GetValue(blockedClose);
        await sendLock.WaitAsync(token);
        bool timedOut = false;
        try { await blockedClose.CloseOutputAsync(closeDeadline.Token); }
        catch (OperationCanceledException) { timedOut = true; }
        finally { sendLock.Release(); }
        Check(timedOut && blockedClose.IsClosing, "close deadline cancels a blocked send lock");
    }
    using (var connection = new RoomWebSocketConnection())
    {
        await connection.ConnectAsync(Endpoint("/fragments"), token);
        Check(await connection.ReceiveTextAsync(token) == payload, "large fragmented UTF-8 message");
        Check(await connection.ReceiveTextAsync(token) == null, "peer Close returns null");
    }
    using (var connection = new RoomWebSocketConnection())
    {
        await connection.ConnectAsync(Endpoint("/send"), token);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => connection.SendTextAsync(
            RoomMessageJson.Serialize(new HelloMessage { NickName = "손님" + i }), token)));
        List<string> messages = await sent.Task.WaitAsync(token);
        Check(messages.Select(json => RoomMessageJson.Deserialize<HelloMessage>(json).NickName).Distinct().Count() == 20,
            "concurrent sends preserve twenty distinct JSON messages");
        Check(messages.All(json => RoomMessageJson.Deserialize<TypeOnly>(json).Type == "hello"), "hello wire discriminator");
    }
    using (var connection = new RoomWebSocketConnection())
    {
        await connection.ConnectAsync(Endpoint("/close"), token);
        await connection.CloseOutputAsync(token);
        Check(await connection.ReceiveTextAsync(token) == null, "client close output and peer acknowledgement");
    }
    using (var connection = new RoomWebSocketConnection())
    using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(token))
    {
        await connection.ConnectAsync(Endpoint("/cancel"), token);
        Task<string> receive = connection.ReceiveTextAsync(cancel.Token);
        cancel.Cancel();
        bool canceled = false;
        try { await receive; }
        catch (OperationCanceledException) { canceled = true; }
        Check(canceled, "pending receive cancellation");
    }
    using (var reconnected = new RoomWebSocketConnection())
    {
        await reconnected.ConnectAsync(Endpoint("/fragments"), token);
        Check(await reconnected.ReceiveTextAsync(token) == payload, "new connection works after prior connection cancellation");
    }
    var snapshot = new SnapshotMessage { Players = new[] { new PlayerState { Id = "u1", IsRespawnPressed = true } } };
    var copy = RoomMessageJson.Deserialize<SnapshotMessage>(RoomMessageJson.Serialize(snapshot));
    Check(copy.Players.Single().IsRespawnPressed, "snapshot respawn JSON round trip");
    Check(RoomMessageJson.SerializeIndented(snapshot).Contains(Environment.NewLine), "indented debug JSON");
    Console.WriteLine($"PASS: {checks} checks");
}
finally
{
    await app.StopAsync(token);
}
