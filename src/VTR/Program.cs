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
        if (args.Length >= 2 && args[0] == "--selftest")
        {
            Environment.ExitCode = SelfTest.RunAsync(args[1], args.Length > 2 ? args[2] : "自检").GetAwaiter().GetResult();
            return;
        }
        if (args.Length > 0 && args[0] == "--render")
        {
            try
            {
                if (args.Length < 4) throw new ArgumentException("Usage: --render <png> <WxH> <scale> [demo|api] [--screen login|lobby|broadcast|vr|members|bgm|settings|admin]");
                var wh=args[2].Split('x');
                if(wh.Length!=2) throw new ArgumentException("Canvas must be WxH");
                int width=int.Parse(wh[0]),height=int.Parse(wh[1]);
                float scale=float.Parse(args[3],System.Globalization.CultureInfo.InvariantCulture);
                if(width<1||height<1||width>8192||height>8192||!float.IsFinite(scale)||scale<.5f||scale>4||width/scale<960||height/scale<760)
                    throw new ArgumentException("Canvas must provide at least 960×760 logical units; scale .5–4");
                int screenIndex=Array.IndexOf(args,"--screen");
                if(screenIndex>=0&&(screenIndex+1>=args.Length||!new[]{"login","lobby","broadcast","vr","members","bgm","settings","admin"}.Contains(args[screenIndex+1]))) throw new ArgumentException("Invalid --screen");
                string fixture=screenIndex>=0?"demo:"+args[screenIndex+1]:args.Length>4?args[4]:"demo";
                ViewState state;
                RadioSession? session=null;
                try
                {
                    if(fixture=="api")
                    {
                        session=new RadioSession();
                        session.ConnectAsync().GetAwaiter().GetResult();
                        state=session.View;
                    }
                    else
                    {
                        string page=fixture=="demo"?"lobby":fixture.StartsWith("demo:")?fixture[5..]:throw new ArgumentException("Unknown fixture: "+fixture);
                        if(!new[]{"overview","login","lobby","broadcast","vr","members","bgm","settings","admin","manage"}.Contains(page)) throw new ArgumentException("Unknown page: "+page);
                        state=ViewState.Fixture(page);
                    }
                    using var bitmap=new Bitmap(width,height);
                    using(var graphics=Graphics.FromImage(bitmap)) using(var canvas=new GdiCanvas(graphics)) using(var scene=new Scene(canvas,bitmap.Size,scale)) ConsoleScene.Draw(scene,state);
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
                    bitmap.Save(args[1],System.Drawing.Imaging.ImageFormat.Png);
                    Console.WriteLine($"RENDER_OK {args[1]} {width}x{height} scale={scale} fixture={fixture}");
                }
                finally { session?.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            }
            catch(Exception ex) { Console.Error.WriteLine("RENDER_FAIL "+ex.Message); Environment.ExitCode=1; }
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
            Check("配方含通话房间", recipe.Talk!.Token.Length > 0);
            Check("通话权限正确", recipe.Talk!.TalkAllowed);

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
