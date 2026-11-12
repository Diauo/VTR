# VTR 设计增补 v1.3.4 — 临时用户、转正与软件层在线信息

日期：2026-11-12　状态：已由指挥官确认并实施

## 一、没有「匿名用户」，只有「临时用户」

客户端首次接入时上报设备指纹（网卡 MAC + Windows `MachineGuid`），服务端据此建立**临时用户**：

```
users.kind = temp | permanent
user_devices(fp_hash → user_id)      一个指纹只对应一个用户
credentials(kind=token, expires_at)  临时 token 30 天滚动有效
```

- 同一指纹重复接入：复用同一用户，签发新 token 并把有效期滚到 30 天后。
- 连续 30 天没有心跳（按 `sessions.last_seen` / `user_devices.last_seen` 取最大）：回收任务删除临时用户，
  连同 token、设备绑定、角色关系一起清掉。
- 缺一项指纹（只有 MAC 或只有 hwid）时退化为弱指纹，仍可建立临时身份；两项都缺则拒绝接入。
- 指纹不是凭据：同指纹直接补发 token；机器坏了由管理员重新授权即可，旧角色可以自然抛弃。

## 二、转正

```
POST /api/account/promote { token, username, password }
```

- 同一个 `user_id` 原地转正（`kind` 改 permanent），**保留全部角色与历史**。
- token 去掉有效期，同时写入 password 凭据，之后可用账号密码登录。
- 用户名允许重名：后端只用 `users.id` 做关联，显示层不做唯一性约束。
- 临时用户可以拥有普通角色，**不能拥有管理角色**（服务端硬拒，提示先转正）。

## 二·五、客户端「账号」窗口（转正 / 改密码）

设置页新增「账号」入口，同一窗口两个形态：

- **临时账号**：用户名 + 密码 + 确认密码 → 「转正」。
  窗口内写明：连续 30 天不登录会被自动注销，角色与记录一并清除；
  转正后保留账号 ID 与全部角色，之后可用账号密码登录。
- **正式账号**：当前密码 + 新密码 + 确认 → 「保存」。
  改密成功后旧密码立即失效，已登录的设备不受影响。

接口：转正 `POST /api/account/promote {sid|token, username, password}`（客户端走 sid，外部脚本可继续用 token）；
改密 `POST /api/account/password {sid, old_password, new_password}`（临时账号 409、旧密码错 403、新密码不足 6 位 400）。

## 三、广播准入 = 角色

- 广播频道**必须至少有一个准入角色**；新建/改为广播时未指定则自动挂到管理角色。
- 进入者自己也必须有角色：`can_enter(broadcast) = 我有角色 ∧ 我的角色 ∩ 频道准入角色 ≠ ∅`。
- 临时用户拿到角色后即可进广播并操作播放列表——这正是「隔壁社团来客串」的路径。
- 普通频道不变：无角色限制时人人可进（含临时用户）。

## 四、在线信息由软件层提供

```
GET /api/presence?sid=
[{ userId, name, kind, online, sessions, channels[], txChannelId,
   identities[], state, roles[] }]
```

- 数据源只有 `sessions` × `session_channels`，**不读 LiveKit 参与者**。
- `state`：`offline` / `idle` / `listening` / `transmitting` / `muted` / `broadcasting`。
- 一个账号一行，多开时 `sessions > 1` 并在展示层合并。
- 客户端成员列表改为消费该接口；`/api/session/members`（媒体房视角）不再用于展示。

## 五、管理后台

`/admin` 用户表增加：类型（临时/正式）、角色、设备指纹（悬停看全值）、最后心跳；
顶部搜索框按呼号或指纹前缀过滤，用于「换机器后找回临时用户」。
