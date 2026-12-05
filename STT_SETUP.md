# VTR 服务端实时语音转文字（Sherpa-ONNX）部署指南

VTR 服务端采用 **Sherpa-ONNX** 在纯 CPU 服务器（推荐 4 核 8G 及以上）上运行流式语音识别，全局内存中仅加载 **1 份共享模型权重**，默认硬性并发上限为 **单频道 4 路 / 全服 8 路**（可在客户端「权限」页或 `/admin` 后台实时调整）。

> **无模型优雅降级**：若未安装 `sherpa-onnx` 或未放置模型文件，服务端**绝不会崩溃**，会自动打印提示日志并将字幕功能置为未就绪/关闭状态，语音通联与头像系统 100% 正常运行。

---

## 一、安装服务端依赖

在服务端 Python 虚拟环境中安装：

```bash
pip install fastapi uvicorn websockets sherpa-onnx
```

---

## 二、模型放置路径（默认 `models/stt/`）

服务端启动时按以下优先级自动查找流式模型目录：
1. 环境变量 `VTR_STT_MODEL_DIR`
2. 仓库根目录下的 `models/stt/`
3. 系统默认路径 `/var/lib/vtr/models/stt/`

### 推荐模型（Int8 量化中文流式，4 核 8G CPU 实测低延迟）

| 模型 | 类型 | 特点 | 所需文件 |
| --- | --- | --- | --- |
| **Streaming Paraformer 中文/双语 Int8**（推荐） | Paraformer | 识别准确率高、CPU 占用低、支持中英混合呼号 | `tokens.txt`、`encoder.int8.onnx`、`decoder.int8.onnx` |
| **Streaming Zipformer 中文 14M Int8** | Transducer | 体积更小、支持原生热词加权 | `tokens.txt`、`encoder*.int8.onnx`、`decoder*.int8.onnx`、`joiner*.int8.onnx` |

### 一键下载脚本

仓库内置了跨平台下载脚本，自动下载并解压到 `models/stt/`：

```bash
# 方式 1（推荐）：下载 Streaming Paraformer 中英双语 Int8 模型
python scripts/download_stt_model.py --model paraformer

# 方式 2：下载更轻量的 Streaming Zipformer 中文 14M Int8 模型
python scripts/download_stt_model.py --model zipformer
```

手动下载后，请确保目录结构如下（以 Paraformer 为例）：

```text
models/
└── stt/
    ├── tokens.txt
    ├── encoder.int8.onnx
    └── decoder.int8.onnx
```

---

## 三、热词与战术术语配置

外置热词表默认路径：`server/stt_hotwords.txt`（可通过环境变量 `VTR_STT_HOTWORDS` 覆写）。

- **纠偏映射**（Paraformer 与 Zipformer 均生效）：`错词 => 正确术语`
- **热词加权**（Zipformer Transducer 生效）：`呼号 :2.0`

修改后重启服务端即可加载生效。

---

## 四、可选环境变量

| 环境变量 | 默认值 | 说明 |
| --- | --- | --- |
| `VTR_STT_MODEL_DIR` | `./models/stt` | Sherpa-ONNX 流式模型目录 |
| `VTR_STT_HOTWORDS` | `server/stt_hotwords.txt` | 外置热词与纠偏表路径 |
| `VTR_STT_THREADS` | `2` | ONNX 推理线程数（4 核机器建议 `2`） |
| `VTR_STT_ENABLED` | `1` | 首次建库时的字幕开关默认值（`1`/`0`） |
| `VTR_STT_MAX_CHANNEL` | `4` | 首次建库时的单频道并发上限默认值 |
| `VTR_STT_MAX_GLOBAL` | `8` | 首次建库时的全服并发上限默认值 |
| `VTR_AVATAR_ENABLED` | `1` | 首次建库时的头像系统开关默认值 |
| `VTR_AVATAR_DIR` | `<DB目录>/avatars` | 自定义头像持久化存储目录 |
