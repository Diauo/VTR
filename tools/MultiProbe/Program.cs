// 多客户端共存探针：把一批 token 同时连进同一个房间，确认身份不冲突、互不踢人。
// 用法: MultiProbe <ws-url> <tokens.json>
using System.Text.Json;
using LiveKit.Rtc;

if (args.Length < 2)
{
    Console.WriteLine("usage: MultiProbe <ws-url> <tokens.json>");
    return 2;
}

var url = args[0];
var tokens = JsonSerializer.Deserialize<string[]>(File.ReadAllText(args[1]))!;
var rooms = new List<(string Identity, Room Room)>();

for (int i = 0; i < tokens.Length; i++)
{
    var identity = "token-" + i;
    try
    {
        var room = new Room();
        room.ParticipantDisconnected += (_, p) => Console.WriteLine($"[{identity}] 有人离开: {p.Identity}");
        await room.ConnectAsync(url, tokens[i], new RoomOptions { AutoSubscribe = true });
        rooms.Add((identity, room));
        Console.WriteLine($"[{identity}] connected");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[{identity}] FAILED: {ex.Message}");
    }
}

await Task.Delay(2500);

Console.WriteLine("---- 共存检查 ----");
int ok = 0;
foreach (var (identity, room) in rooms)
{
    int remotes = room.RemoteParticipants.Count;
    var ids = string.Join(",", room.RemoteParticipants.Select(p => p.Key));
    Console.WriteLine($"{identity}: remotes={remotes} [{ids}]");
    if (remotes == rooms.Count - 1) ok++;
}
Console.WriteLine(ok == rooms.Count ? $"RESULT=PASS ({rooms.Count} 人共存)" : $"RESULT=FAIL (ok={ok}/{rooms.Count})");

foreach (var (_, room) in rooms)
{
    try { await room.DisconnectAsync(); } catch { }
}
return ok == rooms.Count ? 0 : 1;
