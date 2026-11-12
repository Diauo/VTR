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

**指纹只负责临时身份**：转正后本机绑定从 `user_devices` 退役到 `device_history`
（`fp_hash + user_id + first_seen + last_seen + retired_at`），同一台机器再走匿名会得到一个**全新的临时用户**，
不会继承正式账号；管理员仍可按账号查到这台机器用过的指纹。

`POST /api/account/promote {sid|token, username, password}`

- 同一个 `user_id` 原地转正（`kind` 改 permanent），**保留全部角色与历史**。
- token 去掉有效期，同时写入 password 凭据，之后可用账号密码登录。
- 用户名允许重名：后端只用 `users.id` 做关联，显示层不做唯一性约束。
- 临时用户可以拥有普通角色，**不能拥有管理角色**（服务端硬拒，提示先转正）。

## 二·四、三种登录方式互不借用凭据

客户端严格按用户选择的入口执行，不做任何「自动挑一条能登上的路」：

| 入口 | 发送什么 | 身份来源 |
|------|----------|----------|
| 匿名 | 设备指纹（MAC + MachineGuid） | 服务端按指纹延续/新建临时用户 |
| 令牌 | 用户填/记住的令牌 | 令牌所属账号 |
| 账号 | 用户名 + 密码 | 账号 |

「记住的令牌」不会被匿名入口读取，匿名领取的临时 token 也不覆盖令牌槽位。
因此三种方式可以分别登录三个不同账号，互不污染。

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
