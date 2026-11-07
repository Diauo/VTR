> 历史资料，已失效，仅用于回溯；实施遵循 [v1.3.1](../../../design/VTR-Design-v1.3.1.md)。

# 服务端已支持多频道（本次改造完成，请以此为准）

上面 Prompt 里“监听频道与发射频道分离”已由服务端落地，不要自行发明接口。

## 现状

- `POST /api/session/join-channel   {sid, channel_id}` 加入收听，不改变发射频道
- `POST /api/session/leave-channel  {sid, channel_id}` 退出收听；若退出的是发射频道，发射频道清空
- `POST /api/session/select-channel {sid, channel_id, replace?}` 加入并设为发射频道；`replace:true` 为旧版“排他切换”
- `GET  /api/session/channels?sid=` 当前已加入频道（不含 token）

## 配方（select-channel / join-channel 返回）

```
{
  "talk":     { room, token, url },      // 发射频道，canPublish=true
  "bindings": [ { room, token, url, channelId, name } ],   // 所有已加入频道绑定的广播，已去重、已排除发射房
  "listen":   [ { room, token, url, channelId, name } ],   // 其余已加入频道，canPublish=false
  "txChannelId": "...",
  "channels": [...]
}
```

客户端要连的房间 = `talk` + `listen` + `bindings`，全部按 token 连接；只在 `talk` 里 Unmute 发布。

## 注意

- 同一会话重复 join 是幂等的（返回 `already: true`）
- 禁言是 `(session, channel)` 粒度且持久：被禁言的频道拿不到可发布的 token，重新 select-channel 也绕不过去
- 踢出会清空该会话所有频道关系

## 其余

视觉与交互一律以 `VTR-Codex-Prompt.md` 和 `UI-Dev/*.png` 草图为准。
