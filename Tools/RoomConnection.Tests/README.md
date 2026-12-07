# Room connection harness

Run from `Unity repo` with .NET 10 after Unity has imported `com.unity.nuget.newtonsoft-json` into `Library/PackageCache`:

```powershell
dotnet restore Tools/RoomConnection.Tests/RoomConnection.Tests.csproj --source Tools/RoomConnection.Tests -p:NuGetAudit=false
dotnet run --project Tools/RoomConnection.Tests/RoomConnection.Tests.csproj --no-restore
```

If Unity gives the package cache a different suffix, pass its actual DLL path as `-p:NewtonsoftJsonPath=<path>` to both commands. The harness compiles the real Unity `RoomSocketExtensions.cs` and `Protocol.cs`. Loopback TCP access is required for its WebSocket checks. It does not execute `RoomClient` as a Unity component or verify scenes and prefabs.
