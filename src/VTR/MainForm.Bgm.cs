using VTR.Services;
using VTR.UI;

namespace VTR;

internal sealed partial class MainForm
{
    int? localBgmCacheLimit;
    bool bgmSuspended, bgmWasConnected;
    DateTime lastBgmHttp;
    readonly HashSet<string> receivedBgms = [];

    BgmService? SelectedBgm
    {
        get
        {
            if (bgms.TryGetValue(state.Selected, out var direct)) return direct;
            var activeBcast = app.Channels.FirstOrDefault(c => c.Kind == "broadcast" && app.Listening.Contains(c.Id));
            if (activeBcast != null && bgms.TryGetValue(activeBcast.Id, out var active)) return active;
            return bgms.Values.FirstOrDefault();
        }
    }
    static string BgmTime(double seconds) => $"{(int)Math.Max(0, seconds) / 60:00}:{(int)Math.Max(0, seconds) % 60:00}";
    static string BgmSize(long bytes) => $"{bytes / (1024.0 * 1024):0.##}MB";
    BgmService CreateBgm(string id)
    {
        var bgm = new BgmService { ApiBase = client.BaseUrl, Sid = app.Session!.Sid, ChannelId = id,
            OutputDeviceNumber = audio.OutputDeviceNumber, DuckGain = config.DuckGain };
        bgm.ConfigureCacheLimit(app.Session.CacheLimitMb, localBgmCacheLimit);
        bgm.SetLocalPlaybackEnabled(false);
        bgm.Log += message => OnUi(() => { Log.Info(message); });
        bgm.Changed += () => OnUi(() => { SyncBgmView(); Invalidate(); });
        bgm.Subscribe(voice); bgms[id] = bgm;
        return bgm;
    }
    void StopBgms()
    {
        bgmSuspended = true;
        foreach (var bgm in bgms.Values) bgm.Dispose();
        bgms.Clear(); receivedBgms.Clear(); localBgmCacheLimit = null;
        state.BgmChannel = state.SelectedTrack = ""; SyncBgmView();
    }
    void SyncBgms(Recipe recipe)
    {
        bgmSuspended = false;
        receivedBgms.Clear();
        receivedBgms.UnionWith(recipe.Bindings.Select(b => b.ChannelId).Concat(recipe.Rooms().Select(r => r.ChannelId))
            .Where(id => app.Channels.Any(c => c.Id == id && c.Kind == "broadcast")));
        ReconcileBgmServices();
        lastBgmHttp = DateTime.MinValue;
        _ = RefreshBgmsAsync();
    }
    void ReconcileBgmServices()
    {
        if (app.Session == null || shuttingDown || bgmSuspended) return;
        var desired = receivedBgms.ToHashSet();
        if (state.IsBroadcast && (state.CanEnter || receivedBgms.Contains(state.Selected))) desired.Add(state.Selected);
        if (state.Page == "broadcast")
        {
            var firstBcast = app.Channels.FirstOrDefault(c => c.Kind == "broadcast" && (c.CanEnter || receivedBgms.Contains(c.Id)));
            if (firstBcast != null) desired.Add(firstBcast.Id);
        }
        foreach (var id in bgms.Keys.Where(id => !desired.Contains(id)).ToArray())
        { bgms[id].Dispose(); bgms.Remove(id); }
        foreach (var id in desired)
        {
            var bgm = bgms.GetValueOrDefault(id) ?? CreateBgm(id);
            bgm.Sid = app.Session.Sid; bgm.ApiBase = client.BaseUrl;
            bgm.SetLocalPlaybackEnabled(receivedBgms.Contains(id) && state.Switches.GetValueOrDefault("bgm-local", true));
        }
    }
    async Task RefreshBgmsAsync()
    {
        if (refreshingBgms || shuttingDown) return;
        refreshingBgms = true;
        try
        {
            ReconcileBgmServices();
            bool refresh = app.Connected && DateTime.UtcNow - lastBgmHttp >= TimeSpan.FromSeconds(2);
            if (refresh) lastBgmHttp = DateTime.UtcNow;
            foreach (var bgm in bgms.Values.ToArray())
            {
                if (refresh) await bgm.LoadAsync(bgm.ChannelId);
                await bgm.SyncPlaybackAsync();
            }
            SyncBgmView();
        }
        catch (Exception ex) { if (!shuttingDown) Log.Info("BGM 同步：" + ex.Message); }
        finally { refreshingBgms = false; }
    }
    void ApplyBgmCacheLimit()
    {
        localBgmCacheLimit = Math.Max(1, (int)state.Sliders["cache"]);
        foreach (var bgm in bgms.Values) bgm.ConfigureCacheLimit(bgm.ServerCacheLimitMb, localBgmCacheLimit);
        SyncBgmView();
    }
    string PlaybackStatus(BgmService? bgm)
    {
        var pb = bgm?.Playback;
        return pb == null ? "无曲目" : pb.Status == "stopped" ? "已停止" : pb.Status == "paused" ? "已暂停" :
            $"BGM 播放中 {BgmTime(bgm!.PositionSeconds)}/{(bgm.DurationSeconds > 0 ? BgmTime(bgm.DurationSeconds) : "—")}";
    }
    void SyncBgmView()
    {
        if (app.Connected && !bgmWasConnected) lastBgmHttp = DateTime.MinValue;
        bgmWasConnected = app.Connected;
        if (!shuttingDown) ReconcileBgmServices();
        var bgm = SelectedBgm;
        if (state.BgmChannel != state.Selected)
        { state.BgmChannel = state.Selected; state.SelectedTrack = ""; state.BgmScroll = 0; }
        if (bgm != null && state.SelectedTrack.Length > 0 && !bgm.Assets.Any(a => a.Id == state.SelectedTrack)) state.SelectedTrack = "";
        state.BgmTracks = bgm?.Assets.Select(a => new BgmTrackRow(a.Id, a.Name,
            a.DurationMs is > 0 ? BgmTime(a.DurationMs.Value / 1000.0) : "—", BgmSize(a.Size), bgm.IsCached(a))).ToList() ?? [];
        var selected = bgm?.Assets.FirstOrDefault(a => a.Id == state.SelectedTrack)
            ?? bgm?.Assets.FirstOrDefault(a => a.Id == bgm.Playback?.AssetId);
        state.BgmTrackName = selected?.Name ?? "—";
        state.BgmRevision = bgm?.Playback?.Revision ?? 0;
        var by = bgm?.Playback?.By;
        state.BgmBy = bgm?.Playback?.ByCallsign ?? app.Members.FirstOrDefault(m => m.Identity == by)?.Name
            ?? app.Administration?.Online.FirstOrDefault(s => s.Identity == by || s.UserId == by)?.Callsign ?? by ?? "—";
        state.BgmDurationMs = (float)(bgm?.Playback?.DurationMs ?? (bgm?.DurationSeconds is > 0 ? bgm.DurationSeconds * 1000.0 : 0));
        // 拖动进度条期间不要让 500ms 轮询把指针位置拽回去。
        if (!state.Seeking)
        {
            state.BgmProgress = bgm?.DurationSeconds > 0 ? (float)Math.Clamp(bgm.PositionSeconds / bgm.DurationSeconds, 0, 1) : 0;
            state.BgmClock = BgmTime(bgm?.PositionSeconds ?? 0) + " / " + BgmTime(bgm?.DurationSeconds ?? 0);
        }
        else state.BgmClock = BgmTime(state.BgmProgress * (bgm?.DurationSeconds ?? 0)) + " / " + BgmTime(bgm?.DurationSeconds ?? 0);
        var heard = bgms.Values.FirstOrDefault(b => receivedBgms.Contains(b.ChannelId) && b.Playback?.Status == "playing")
            ?? bgms.Values.FirstOrDefault(b => receivedBgms.Contains(b.ChannelId));
        state.BgmStatus = PlaybackStatus(state.Page == "broadcast" ? bgm : heard);
        state.BgmOffline = bgms.Values.Any(b => receivedBgms.Contains(b.ChannelId) && b.Playing && (!app.Connected || b.Offline));
        state.BgmCacheStatus = bgm == null ? "缓存占用 —" : $"缓存 {BgmSize(bgm.CacheBytes)}/{bgm.CacheLimitMb}MB" + (bgm.CacheLimitReason != null ? "（受保护）" : "");
        if (localBgmCacheLimit == null && bgm != null) state.Sliders["cache"] = bgm.ServerCacheLimitMb;
        if (!state.BgmBusy && bgm?.Playback?.AssetId != null) state.Switches["loop"] = bgm.Playback.Loop;
    }
    async Task RunBgmAsync(string action, string? assetId = null)
    {
        if (!state.CanControlBgm || SelectedBgm is not { } bgm)
        { ShowToast("需先进入广播频道"); return; }
        state.BgmBusy = true; Invalidate();
        try
        {
            var asset = bgm.Assets.FirstOrDefault(a => a.Id == (assetId ?? state.SelectedTrack))
                ?? bgm.Assets.FirstOrDefault(a => a.Id == bgm.Playback?.AssetId);
            switch (action)
            {
                case "play":
                    if (asset == null) { ShowToast("请先选择曲目"); return; }
                    await bgm.PlayAsync(asset, state.Switches.GetValueOrDefault("loop")); break;
                case "pause": await bgm.PauseAsync(); break;
                case "resume": await bgm.ResumeAsync(); break;
                case "stop": await bgm.StopPlaybackAsync(); break;
                case "loop": await bgm.SetLoopAsync(state.Switches.GetValueOrDefault("loop")); break;
                case "previous": case "next":
                    if (bgm.Assets.Count == 0) return;
                    int index = asset == null ? -1 : bgm.Assets.IndexOf(asset);
                    int nextIdx = index < 0 ? (action == "next" ? 0 : bgm.Assets.Count - 1)
                        : (index + (action == "next" ? 1 : bgm.Assets.Count - 1)) % bgm.Assets.Count;
                    asset = bgm.Assets[nextIdx];
                    state.SelectedTrack = asset.Id; await bgm.PlayAsync(asset, state.Switches.GetValueOrDefault("loop")); break;
            }
        }
        catch (Exception ex) { if (!shuttingDown) ShowToast(ex.Message); }
        finally { state.BgmBusy = false; if (!shuttingDown) SyncState(); }
    }
    async Task UploadBgmAsync()
    {
        if (!state.CanManageBgm || SelectedBgm is not { } bgm) { ShowToast("无权限，需要 BGM 管理员"); return; }
        using var dialog = new OpenFileDialog { Title = "上传 BGM", Filter = "音频文件|*.mp3;*.wav;*.ogg;*.flac;*.m4a", CheckFileExists = true, Multiselect = false };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (!state.CanManageBgm || SelectedBgm != bgm) return;
        state.BgmBusy = state.BgmUploading = true; state.BgmUploadPercent = 0; Invalidate();
        try
        {
            await using var stream = File.OpenRead(dialog.FileName);
            var progress = new Progress<int>(value => { if (!shuttingDown) { state.BgmUploadPercent = value; Invalidate(); } });
            var asset = await bgm.UploadAsync(stream, Path.GetFileName(dialog.FileName), progress);
            if (shuttingDown || SelectedBgm != bgm) return;
            if (asset != null)
            {
                state.SelectedTrack = asset.Id;
                state.BgmScroll = Math.Clamp(bgm.Assets.IndexOf(asset) - 2, 0, Math.Max(0, bgm.Assets.Count - 3));
            }
            ShowToast("上传成功");
        }
        catch (Exception ex) { if (!shuttingDown) ShowToast(ex.Message); }
        finally { state.BgmBusy = state.BgmUploading = false; if (!shuttingDown) SyncState(); }
    }
    async Task DeleteBgmAsync()
    {
        if (!state.CanManageBgm || SelectedBgm is not { } bgm) { ShowToast("无权限，需要 BGM 管理员"); return; }
        var asset = bgm.Assets.FirstOrDefault(a => a.Id == state.SelectedTrack);
        if (asset == null) { ShowToast("请先选择曲目"); return; }
        if (MessageBox.Show(this, $"删除曲目「{asset.Name}」？", "删除 BGM", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (!state.CanManageBgm || SelectedBgm != bgm) return;
        state.BgmBusy = true; Invalidate();
        try { await bgm.DeleteAsync(asset.Id); ShowToast("曲目已删除"); }
        catch (Exception ex) { if (!shuttingDown) ShowToast(ex.Message); }
        finally { state.BgmBusy = false; if (!shuttingDown) SyncState(); }
    }
    async Task<bool> ActivateBgmAsync(Hit hit)
    {
        switch (hit.Action)
        {
            case "bgm": await RunBgmAsync(hit.Value); return true;
            case "play-track": state.SelectedTrack = hit.Value; await RunBgmAsync("play", hit.Value); return true;
            case "delete-track-id": state.SelectedTrack = hit.Value; await DeleteBgmAsync(); return true;
            case "track": state.SelectedTrack = hit.Value; return true;
            case "broadcast-busy":
                if (!state.IsBroadcast) return true;
                ptt.ReleaseForRouteChange("广播频道变更，请释放 PTT");
                await control.ChangeChannelAsync(state.Listening ? "leave" : "join", state.Selected);
                lastBgmHttp = DateTime.MinValue; await RefreshBgmsAsync(); return true;
            case "modal" when hit.Value == "upload": await UploadBgmAsync(); return true;
            case "click" when hit.Value == "delete-track": await DeleteBgmAsync(); return true;
            case "click" when hit.Value is "clear-unused" or "clear-cache":
                BgmService.ClearUnusedCache(); foreach (var bgm in bgms.Values) bgm.TrimCache();
                ShowToast("已清理未使用缓存；当前曲库与播放中的文件保留"); return true;
            case "click" when hit.Value is "previous-track" or "next-track":
                await RunBgmAsync(hit.Value == "previous-track" ? "previous" : "next"); return true;
            case "toggle" when hit.Value == "bgm-local":
                state.Switches["bgm-local"] = !state.Switches.GetValueOrDefault("bgm-local", true);
                config.BgmLocal = state.Switches.GetValueOrDefault("bgm-local");
                try { config.Save(); }
                catch (Exception ex) { ShowToast("设置未能保存：" + ex.GetType().Name); Log.Error("保存配置失败：" + ex.Message); }
                ReconcileBgmServices(); await RefreshBgmsAsync(); return true;
            case "toggle" when hit.Value == "loop":
                if (!state.CanControlBgm) { ShowToast("需先进入广播频道"); return true; }
                state.Switches["loop"] = !state.Switches.GetValueOrDefault("loop");
                if (SelectedBgm?.Playback?.AssetId != null) await RunBgmAsync("loop"); return true;
        }
        return false;
    }
}
