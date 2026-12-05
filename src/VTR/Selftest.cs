using VTR.Services;

namespace VTR;

/// <summary>--selftest：无界面回归，供验收与巡检。匿名 join → 拉频道 → 进公开 voice → 拉配方 → 连 Room → 1 s 静音帧 → 核对上行帧 → 清理。</summary>
public static class Selftest
{
    public static async Task<int> RunAsync(string controlUrl, string callsign)
    {
        ControlClient? client = null;
        RoomVoice? voice = null;
        string step = "usage";
        try
        {
            step = "join";
            client = new ControlClient { BaseUrl = controlUrl.TrimEnd('/') };
            var session = await client.JoinAnonAsync(callsign);
            Pass(step);

            step = "channels";
            var channels = await client.ChannelsAsync();
            if (channels.Count == 0) throw new IOException("频道列表为空");
            Pass(step);

            step = "select";
            var target = channels.FirstOrDefault(c => c.Kind == "voice" && c.Access == "public" && c.CanEnter && c.CanTransmit);
            if (target == null) throw new IOException("没有可发射的公开 voice 频道");
            var recipe = await client.SelectChannelAsync(target.Id);
            Pass(step);

            step = "recipe";
            if (recipe.Talk is not { TalkAllowed: true }) throw new IOException("配方未授予发射");
            Pass(step);

            step = "room";
            voice = new RoomVoice();
            await voice.ApplyRecipeAsync(recipe.MediaRooms(), session.Identity, session.ServerWs);
            var deadline = DateTime.UtcNow.AddSeconds(12);
            while (!voice.PublisherReady && DateTime.UtcNow < deadline) await Task.Delay(100);
            if (!voice.PublisherReady) throw new IOException("发射房间未就绪");
            Pass(step);

            step = "frames";
            long before = voice.FramesSent;
            voice.SetTalking(true);
            var silence = new short[MicFrames.FrameSamples];
            for (int i = 0; i < 50; i++) { voice.PushMicFrame(silence); await Task.Delay(20); }
            voice.SetTalking(false);
            Pass(step);

            step = "upframes";
            long sent = voice.FramesSent - before;
            if (sent < 10) throw new IOException($"上行帧未增长（{sent} 帧）");
            Pass(step);

            step = "cleanup";
            await voice.LeaveAllAsync();
            await client.LeaveAsync();
            Pass(step);
            Console.WriteLine("SELFTEST PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("SELFTEST FAIL " + step + (ex.Message.Length > 0 ? " · " + ex.Message : ""));
            return 1;
        }
        finally
        {
            try { if (voice != null) await voice.DisposeAsync(); } catch { }
            client?.Dispose();
        }
    }

    static void Pass(string step) => Console.WriteLine("SELFTEST PASS " + step);
}
