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
        if (args.Length > 0 && args[0] == "--d3d11check")
        {
            bool ok = VrD3D11OverlaySurface.SelfTest(out string detail);
            Console.WriteLine(detail);
            Environment.ExitCode = ok ? 0 : 1;
            return;
        }
        if (args.Length >= 2 && args[0] == "--render-hud")
        {
            try
            {
                var cfg = new VTR.Config.VrOverlayConfig.HudOverlaySettings();
                int demoSpeakers = 3;
                string mode = "active"; // active | ambient
                bool visorComposite = false;

                for (int i = 2; i < args.Length; i++)
                {
                    string a = args[i];
                    if (a == "--mode" && i + 1 < args.Length)
                    {
                        mode = args[++i].ToLowerInvariant();
                    }
                    else if (a == "--layout" && i + 1 < args.Length)
                    {
                        string lay = args[++i].ToLowerInvariant();
                        cfg.ActiveAvatarLayout = lay == "vertical" ? "vertical" : "horizontal";
                    }
                    else if (a == "--visor")
                    {
                        visorComposite = true;
                    }
                    else if (a.Contains('x', StringComparison.OrdinalIgnoreCase))
                    {
                        var wh = a.ToLowerInvariant().Split('x');
                        if (wh.Length == 2 && int.TryParse(wh[0], out int w) && int.TryParse(wh[1], out int h))
                        {
                            cfg.TextureWidth = Math.Clamp(w, 512, 1280);
                            cfg.TextureHeight = Math.Clamp(h, 320, 768);
                        }
                    }
                    else if (int.TryParse(a, out int sc))
                    {
                        demoSpeakers = Math.Clamp(sc, 0, 30);
                    }
                }

                bool activeMode = mode != "ambient";
                using var renderer = new VrHudRenderer();
                var demo = VrHudState.DemoFixture(demoSpeakers);
                if (visorComposite)
                {
                    renderer.RenderVisorPreviewToPng(demo, cfg, activeMode, args[1]);
                    Console.WriteLine($"RENDER_HUD_VISOR_OK {args[1]} mode={mode} layout={cfg.ActiveAvatarLayout} speakers={demoSpeakers}");
                }
                else
                {
                    renderer.RenderToPng(demo, cfg, args[1], activeMode ? 1f : 0f);
                    Console.WriteLine($"RENDER_HUD_OK {args[1]} {renderer.Width}x{renderer.Height} mode={mode} layout={cfg.ActiveAvatarLayout} speakers={demoSpeakers}");
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("RENDER_HUD_FAIL " + ex.Message); Environment.ExitCode = 1; }
            return;
        }
        ApplicationConfiguration.Initialize();
        if (args.Length > 0 && args[0] == "--render")
        {
            try
            {
                var request = RenderRequest.Parse(args);
                using var client = request.Source == "api" ? new ControlClient { BaseUrl = Environment.GetEnvironmentVariable("VTR_CONTROL_URL") ?? "http://127.0.0.1:49061" } : null;
                var state = request.Source == "demo" ? DemoState.Fixture(request.Screen) : ApiStateAsync(client!, request.Screen).GetAwaiter().GetResult();
                using var bitmap = new Bitmap(request.Width, request.Height);
                using (var graphics = Graphics.FromImage(bitmap))
                using (var pool = new VtrGdiPool())
                {
                    var draw = new VtrDraw(graphics, pool, bitmap.Size, request.Scale, state, vrMode: false);
                    VtrShellRenderer.Draw(draw);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(request.Output))!);
                bitmap.Save(request.Output, System.Drawing.Imaging.ImageFormat.Png);
                Console.WriteLine($"RENDER_OK {request.Output} {request.Width}x{request.Height} scale={request.Scale.ToString(CultureInfo.InvariantCulture)} screen={request.Screen}");
            }
            catch (Exception ex) { Console.Error.WriteLine("RENDER_FAIL " + ex.Message); Environment.ExitCode = 1; }
            return;
        }
        bool elevatedRestart = args.Any(a => a == "--elevated-restart");
        using var singleInstance = SingleInstanceGuard.TryAcquire(waitForHandover: elevatedRestart);
        if (singleInstance == null) return;

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Log.Info($"VTR 启动 ver={VtrAboutPage.AppVersion} elevated={Elevation.IsElevated} base={AppContext.BaseDirectory}");
        Application.ThreadException += (_, e) => { Log.Crash(e.Exception); MessageBox.Show("发生错误，请查看 logs\\vtr-client.log", "VTR"); };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Crash(e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "Unknown"));
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("UNOBSERVED " + e.Exception); e.SetObserved(); };
        var form = new MainForm();
        Application.ApplicationExit += (_, _) => Log.Info($"VTR ApplicationExit closing={form.IsShuttingDown} cleanedUp={form.IsCleanedUp} exitCode={Environment.ExitCode}");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Log.Info($"VTR ProcessExit closing={form.IsShuttingDown} cleanedUp={form.IsCleanedUp} exitCode={Environment.ExitCode}");
        singleInstance.StartWakeListener(() => form.WakeFromAnotherInstance());
        Application.Run(form);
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
