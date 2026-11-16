using System.Globalization;
using Valve.VR;
using VTR.UI;
using VTR.Services;
namespace VTR;
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--configcheck")
        {
            var cfg = VTR.Config.AppConfig.Load();
            cfg.Save();
            Console.WriteLine("CFGCHECK " + Path.Combine(AppContext.BaseDirectory, "data", "vtr.cfg"));
            Console.WriteLine("CFGCHECK callsign=" + (cfg.Callsign.Length == 0 ? "<empty>" : cfg.Callsign));
            return;
        }
        if (args.Length > 0 && args[0] == "--vrcheck")
        {
            try
            {
                VrInputService.PreloadNative();
                Console.WriteLine("VRCHECK base=" + AppContext.BaseDirectory);
                Console.WriteLine($"VRCHECK runtime={OpenVR.IsRuntimeInstalled()} hmd={OpenVR.IsHmdPresent()}");
            }
            catch (Exception ex) { Console.WriteLine("VRCHECK FAIL " + ex.GetType().Name + ": " + ex.Message); }
            return;
        }
        if (args.Length > 0 && args[0] == "--vrinputcheck")
        {
            // 现场诊断：动作清单在不在、SteamVR 认不认、按键能不能读出来。
            // 这是「手柄按键没反应」时唯一能远程取证的手段。
            int rc = VrInputCheck.Run(verbose: true);
            Environment.ExitCode = rc;
            return;
        }
        if (args.Length > 0 && args[0] == "--selftest")
        {
            if (args.Length != 3)
            {
                Console.WriteLine("用法: VTR.exe --selftest <control-url> <callsign>");
                Console.WriteLine("SELFTEST FAIL usage");
                Environment.ExitCode = 1;
            }
            else Environment.ExitCode = Selftest.RunAsync(args[1], args[2]).GetAwaiter().GetResult();
            return;
        }
        ApplicationConfiguration.Initialize();
        if (args.Length > 0)
        {
            try
            {
                var request = RenderRequest.Parse(args);
                using var client = request.Source == "api" ? new ControlClient { BaseUrl = Environment.GetEnvironmentVariable("VTR_CONTROL_URL") ?? "http://127.0.0.1:49061" } : null;
                var state = request.Source == "demo" ? DemoState.Fixture(request.Screen) : ApiStateAsync(client!, request.Screen).GetAwaiter().GetResult();
                using var bitmap = new Bitmap(request.Width, request.Height);
                using (var graphics = Graphics.FromImage(bitmap))
                using (var canvas = new GdiCanvas(graphics))
                using (var scene = new Scene(canvas, bitmap.Size, request.Scale, state)) PrototypeScene.Draw(scene, state);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(request.Output))!);
                bitmap.Save(request.Output, System.Drawing.Imaging.ImageFormat.Png);
                Console.WriteLine($"RENDER_OK {request.Output} {request.Width}x{request.Height} scale={request.Scale.ToString(CultureInfo.InvariantCulture)} screen={request.Screen}");
            }
            catch (Exception ex) { Console.Error.WriteLine("RENDER_FAIL " + ex.Message); Environment.ExitCode = 1; }
            return;
        }
        Application.ThreadException += (_, e) => { Log.Crash(e.Exception); MessageBox.Show("发生错误，请查看 vtr-client.log", "VTR"); };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Crash(e.ExceptionObject as Exception);
        Application.Run(new MainForm());
    }
    static async Task<ShellState> ApiStateAsync(ControlClient client, string screen)
    {
        string callsign = Environment.GetEnvironmentVariable("VTR_CALLSIGN") ?? "VTR";
        string? token = Environment.GetEnvironmentVariable("VTR_TOKEN"), username = Environment.GetEnvironmentVariable("VTR_USERNAME");
        var session = token != null ? await client.JoinTokenAsync(token, callsign) : username != null
            ? await client.JoinAccountAsync(username, Environment.GetEnvironmentVariable("VTR_PASSWORD") ?? "", callsign) : await client.JoinAnonAsync(callsign);
        try
        {
            var relations = await client.SessionChannelsAsync();
            var app = new AppState { Session = session, Channels = await client.ChannelsAsync(), Members = await client.MembersAsync(),
                Presence = await client.PresenceAsync(),
                Roles = session.User?.IsAdmin == true ? (await client.RolesAsync()).ToList() : (session.User?.Roles ?? []).ToList(),
                Administration = session.User?.IsAdmin == true ? await client.AdminSnapshotAsync() : null, Connected = true, Status = "已连接", Listening = relations.Channels.Select(c => c.Id).ToHashSet(), TxChannelId = relations.TxChannelId };
            var state = new ShellState { Live = app, Page = screen, ErrorText = "" };
            state.Fields["address"] = client.BaseUrl; state.Fields["callsign"] = session.Callsign;
            LiveShell.Sync(state, app);
            if (screen is "login" or "error" or "disconnect" or "confirm" or "upload" or "roles-delete") state.Open(screen);
            return state;
        }
        finally { await client.LeaveAsync(); }
    }

}
