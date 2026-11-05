using VTR.Services;
using VTR.UI;

namespace VTR;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Crash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Crash(e.ExceptionObject as Exception);

        // --selftest <apiBase> <呼号>：不开窗口，跑一遍"认证 → 配方 → 多 Room 连接"
        if (args.Length >= 2 && args[0] == "--selftest")
        {
            Environment.ExitCode = SelfTest.RunAsync(args[1], args.Length > 2 ? args[2] : "自检").GetAwaiter().GetResult();
            return;
        }

        // --render <png> <WxH> <scale> [api]：离屏渲染主界面（不依赖桌面分辨率）
        if (args.Length >= 4 && args[0] == "--render")
        {
            try
            {
                var wh = args[2].Split('x');
                int W = int.Parse(wh[0]), H = int.Parse(wh[1]);
                Theme.OverrideScale(float.Parse(args[3]));
                MainForm.RenderOnly = true;
                using var form = new MainForm();
                if (args.Length >= 5 && args[4] == "dialog")
                {
                    using var audio = new AudioService();
                    using var vr = new VrInputService();
                    var cfg = VTR.Config.AppConfig.Load();
                    using var dlg = new SettingsDialog(cfg, audio, new PttController(), vr, new BgmService());
                    using var db = new Bitmap(dlg.Width, dlg.Height);
                    dlg.DrawToBitmap(db, new Rectangle(0, 0, dlg.Width, dlg.Height));
                    db.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                    Console.WriteLine("DIALOG_OK " + args[1] + " " + dlg.Width + "x" + dlg.Height);
                    form.Dispose();
                    return;
                }
                if (args.Length >= 5 && args[4] == "demo") form.DemoPopulate();
                else if (args.Length >= 5) form.AutoConnectAsync(args[4]).GetAwaiter().GetResult();
                using var bmp = new Bitmap(W, H);
                using (var g = Graphics.FromImage(bmp)) form.PaintCore(g, new Size(W, H));
                bmp.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                Console.Out.Flush();
                Console.WriteLine($"RENDER_OK {args[1]} {W}x{H} S={Theme.S:0.00} font={Theme.Body.Height}");
            }
            catch (Exception ex) { Console.WriteLine("RENDER_FAIL " + ex); }
            return;
        }

        // --shot <png>：截一张主窗口图（用于远程核对 UI）
        if (args.Length >= 2 && args[0] == "--shot")
        {
            // 可选：--shot <png> <api> [scale] [workWxH]  用于模拟 125%/150% 缩放
            if (args.Length >= 4 && float.TryParse(args[3], out var sc) && sc > 0.1f && sc < 4f)
            {
                Theme.OverrideScale(sc);
                if (args.Length >= 5)
                {
                    var wh = args[4].Split('x');
                    if (wh.Length == 2 && int.TryParse(wh[0], out var ww) && int.TryParse(wh[1], out var hh))
                        MainForm.SimulatedWorkArea = new Size(ww, hh);
                }
            }
            var f = new MainForm { TopMost = true, StartPosition = FormStartPosition.Manual };
            f.Location = new Point(20, 20);
            if (args.Length >= 3) _ = f.AutoConnectAsync(args[2]);
            var t = new System.Windows.Forms.Timer { Interval = args.Length >= 3 ? 4500 : 1500 };
            t.Tick += (_, _) =>
            {
                t.Stop();
                try
                {
                    f.Activate();
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(180);
                    var r = f.Bounds;
                    using var bmp = new Bitmap(f.Width, f.Height);
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                    var wa = Screen.PrimaryScreen!.WorkingArea;
                    Console.WriteLine($"SHOT_OK {args[1]} dpi={f.DeviceDpi} S={Theme.S:0.00} " +
                                      $"client={f.ClientSize.Width}x{f.ClientSize.Height} bounds={r.Width}x{r.Height} " +
                                      $"work={wa.Width}x{wa.Height} font={Theme.Body.Height}");
                }
                catch (Exception ex) { Console.WriteLine("SHOT_FAIL " + ex.Message); }
                f.Close();
                Application.Exit();
            };
            f.Shown += (_, _) => t.Start();
            Application.Run(f);
            return;
        }

        Application.Run(new MainForm());
    }
}

/// <summary>无界面自检：验证客户端整条链路（无需 VR、无需人工操作）。</summary>
internal static class SelfTest
{
    public static async Task<int> RunAsync(string apiBase, string callsign)
    {
        int fail = 0;
        void Check(string name, bool ok, string detail = "")
        {
            Console.WriteLine((ok ? "PASS " : "FAIL ") + name + (ok ? "" : "  <- " + detail));
            if (!ok) fail++;
        }

        using var ctl = new ControlClient { BaseUrl = apiBase };
        await using var voice = new RoomVoice();
        var audio = new AudioService();
        var log = new List<string>();
        voice.Log += m => { lock (log) log.Add(m); Console.WriteLine("[voice] " + m); };
        int rxFrames = 0;
        voice.RemoteAudio += (_, pcm) => Interlocked.Increment(ref rxFrames);

        try
        {
            var join = await ctl.JoinAnonAsync(callsign);
            Check("匿名加入", join.Sid.Length > 0, join.ToString());
            Check("拿到媒体地址", !string.IsNullOrWhiteSpace(join.ServerWs), join.ServerWs ?? "");

            var voiceCh = join.Channels.FirstOrDefault(c => c.Kind == "voice");
            Check("存在可加入的通话频道", voiceCh is not null, string.Join(",", join.Channels.Select(c => c.Name)));
            if (voiceCh is null) return 1;

            var recipe = await ctl.SelectChannelAsync(voiceCh.Id);
            Check("配方含通话房间", recipe.Talk.Token.Length > 0);
            Check("通话权限正确", recipe.Talk.TalkAllowed);

            await voice.ApplyRecipeAsync(recipe.Rooms(), ctl.Identity ?? "", ctl.ServerWs ?? "");
            await Task.Delay(1500);
            Check("多 Room 连接成功", voice.RoomCount == recipe.Rooms().Count(),
                  $"rooms={voice.RoomCount} expected={recipe.Rooms().Count()}");
            Console.WriteLine($"INFO 房间：{string.Join("、", voice.ConnectedNames)}；订阅 {voice.SubscriptionCount}");
            Console.WriteLine($"INFO 内存：{Environment.WorkingSet / 1024 / 1024} MB");

            // PTT 打开 → 推 1 秒音频帧 → 校验上行计数增长
            voice.SetTalking(true);
            try { audio.StartCapture(); } catch (Exception ex) { Console.WriteLine("INFO 麦克风不可用（不影响上行测试）：" + ex.Message); }
            for (int i = 0; i < 100; i++)
            {
                var buf = new short[480];
                for (int k = 0; k < buf.Length; k++) buf[k] = (short)(Math.Sin(2 * Math.PI * 440 * k / 48000.0) * 6000);
                voice.PushMicFrame(buf);
                await Task.Delay(10);
            }
            voice.SetTalking(false);
            Check("上行帧有增长", voice.FramesSent > 0, voice.FramesSent.ToString());

            await voice.LeaveAllAsync();
            Check("离开后房间清空", voice.RoomCount == 0, voice.RoomCount.ToString());
            await ctl.LeaveAsync();
            audio.Dispose();
            return fail == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL 异常：" + ex.Message);
            return 1;
        }
    }
}
