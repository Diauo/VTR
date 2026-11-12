# 第十二批：收尾与交付

目标：把当前代码变成一份能直接给社团装的完整版。不再新增功能。

## 1 首次运行与身份

- 首次启动：弹呼号设置对话框（中文、符号、空格允许，长度 2–16；重名由服务端后缀处理）
- 呼号写 `vtr.cfg`，之后匿名登录自动带上；已有时不再弹
- 登录页「呼号」为空时用配置值；配置也为空时默认 `指挥官`

## 2 配置持久化核对

`vtr.cfg` 必须覆盖：地址、登录方式（不存密码/令牌明文）、呼号、输入/输出设备、PTT 键、
VR 四功能映射与临时频道、BGM 音量与本地收听开关、缓存上限、窗口尺寸。
令牌与密码只进 `CredentialStore`（DPAPI），不得出现在 `vtr.cfg`。

## 3 --selftest

新增无界面自检（供验收与回归）：

```
VTR.exe --selftest <control-url> <callsign>
```

流程：匿名 join → 拉频道 → 进公开 voice → 拉配方 → 连 Room → 推 1 s 静音帧 →
检查上行帧数增长 → 断开清理。输出 `SELFTEST PASS/FAIL <步骤>`，退出码 0/1。

## 4 打包

- 版本号统一 `1.4.0`（`VTR.csproj` 的 `Version`/`FileVersion`/`AssemblyVersion`）
- 产物 `dist/release/VTR-1.4.0-win-x64.7z`（LZMA2 最高压缩），附 SHA256
- 包内只含运行必需文件；不带 `*.pdb`、不带测试工具
- 体积目标 ≤55 MB

## 5 文档

- `docs/STATUS.md` 按四分类重写（已实现且验证 / 代码存在但待验证 / 未实现 / 明确延后）
- `docs/RUNBOOK.md`：首个管理员、端口、测试跑法、备份与回滚、常见故障（VR 121、UDP 端口、404）
- `README.md` 顶部一句话讲清这是什么 + 怎么跑起来
- `docs/FEATURE-MATRIX.md` 补一条「代码位置」列，指向真实文件
- `FRONTEND-HANDOFF.md` 更新为「客户端已由 99 接完真数据，UI 层可整体替换」

## 6 回归清单（全部要跑）

```
服务端 11 套测试（275 项）
UiLayoutCheck / ClientStateCheck / AdminWiringCheck / AudioWiringCheck / BgmWiringCheck / SessionWiringCheck
18 张 demo 渲染与 dist/batch9-renders 逐字节一致
dotnet publish 0 error 0 warning
```

## 7 交付物

```
VTR-1.4.0-win-x64.7z   客户端
VTR-交付说明-1.4.0.md   给社团：装什么、怎么进、管理员怎么初始化
SHA256.txt
```

## 8 禁止

- 不新增产品功能、不改布局、不引入新依赖（OpenVR/NAudio/LiveKit 之外）
- 不动服务端表结构
- 不重启生产服务
