# 零上下文测试：文档修复清单（只改文档）

依据：docs/ 零上下文测试报告（16 条矛盾、4 条断链、12 条缺失）。按下列逐条修，不要改代码。

## 必须修（阻断零上下文）

1. `README.md` 第 4 步“运行与部署”指向 `docs/archive/history/server/README.md`（归档）。改为指向现行的 `server/README.md`；归档链接移到末尾“历史证据”一段。README 中另一处“部署说明”同样改指 `server/README.md`。
2. 端口口径：README 写 49060、server/README 写 49061、测试默认 49061。在 `server/README.md` 与 README 各加一句：“生产 49060，隔离测试 49061，测试脚本默认打 49061”，并说明二者 DB/音频目录不同。
3. `docs/STATUS.md` 删除过时说明“工作区文件已移动但仓库真实索引未写入”（索引已正常）。
4. `server/vtr_control.py` 文件头注释引用不存在的 `docs/design/VTR-Design-v1.2.1.md`，改为 `docs/design/VTR-Design-v1.3.1.md`；同时删除同处“BGM 播放控制继承频道权限（listen/manage 即可控制）”的旧注释，改为一句“播放控制见设计 §6：必须是当前主动广播成员”。（这是注释，不算业务代码改动。）
5. 设计 §3 内部矛盾：表格写“双击普通频道 = 加入并设为唯一发射目标”，下文又写“只有 listen 的普通频道双击拒绝并提示无发射权限”。统一为后者：**双击必须是“加入 + 设为主频道”的原子动作；若无 transmit 权限，则不改变任何成员关系，提示“无发射权限”，不静默降级为加入**。
6. `A01–A16`、`R01–R10` 编号在现行文档中被引用但定义在归档里。在 `docs/STATUS.md` 增加一张最小定义表（一行一条，A01–A16 一句话含义、R01–R10 一句话含义），让零上下文读者能解析。
7. `docs/NEXT-WORK-PLAN.md` 未从 README 链接。在 README 的“阅读顺序”后补一行“下一步代码工作：[计划](docs/NEXT-WORK-PLAN.md)”。
8. 广播默认值现状澄清：设计写“新建 broadcast 默认 restricted”，但代码 `ChannelIn.access` 默认 public、WebUI 首项 public、种子“全体广播”也是 public。在设计 §3 该段后补一句现状说明：“截至 v1.3.1 冻结时，服务端默认值与 WebUI 初值仍为 public，属待改代码（STATUS P2），本节为规范要求。”避免读者把规范当现状。

## 建议修（补最小 runbook，不写实现）

9. 新增 `docs/RUNBOOK.md`（不超过 120 行），只写现成事实与命令：
   - 首个管理员初始化：现状“尚无可运行命令”（server/README 已说明），给出设计的初始化要求与待实现标记，不编造命令
   - 客户端文件位置：`vtr.cfg`（exe 同目录）、DPAPI 凭据 `%LOCALAPPDATA%\VTR\credentials`、BGM 缓存 `%LOCALAPPDATA%\VTR\audio`
   - 服务端环境变量清单与启动命令（生产/测试两套）
   - 测试运行方式：五套脚本、需要 `VTR_ADMIN_PASSWORD`、只打 49061
   - LiveKit 部署现状：标“实际版本与配置待取得”，只列必需项（API Key/Secret、WSS、媒体端口、TURN）
10. BGM 合同补三处定义：`durationMs` 的取得方式标“待定（上传时解析或客户端给出）”；HTTP 响应补字段名 `serverTime`；`revision` 初值定义为“每频道从 0 起，服务重启后保持单调不减（从库中最大值继续）”。

## 不要做

- 不改任何业务代码逻辑（除第 4 条的注释）
- 不重写设计正文结构
- 不删除归档
- 不把“待实现”写成“已完成”
