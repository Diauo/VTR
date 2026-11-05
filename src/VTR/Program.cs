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

        // --shot <png>：截一张主窗口图（用于远程核对 UI）
        if (args.Length >= 2 && args[0] == "--shot")
        {
            var f = new MainForm();
            if (args.Length >= 3) _ = f.AutoConnectAsync(args[2]);
            var t = new System.Windows.Forms.Timer { Interval = args.Length >= 3 ? 4200 : 1200 };
            t.Tick += (_, _) =>
            {
                t.Stop();
                try
                {
                    using var bmp = new Bitmap(f.Width, f.Height);
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                    Console.WriteLine("SHOT_OK " + args[1]);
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
