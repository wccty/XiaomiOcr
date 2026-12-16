# Xiaomi-OCR-0 · .NET 上传图片 → JSON 测试项目

.NET 8 最小 Web 项目：浏览器上传图片 → 后端转发到本地 Xiaomi-OCR-0 的
OpenAI 兼容接口（`/v1/chat/completions`）→ 返回 JSON（KIE 模式）。

## 请求链

```
浏览器  ──multipart──▶  POST /api/ocr
                            │
                       XiaomiOcrClient
                            │  POST {ModelUrl}/chat/completions
                            ▼
                    本地 SGLang / vLLM  (:8000)
                    model = SeerRay-Lab/Xiaomi-OCR-0
```

## 三种模式

| mode | 用途 | 提示词来源 | 返回字段 |
|---|---|---|---|
| `kie`（默认） | 按字段抽取 | 官方 `_schema_prompt` | `json` 对象 |
| `document` | 整页 → Markdown | 官方 `PROMPTS["document"]` | `markdown` |
| `vqa` | 视觉问答 | 问题 + 官方尾句 | `answer` |

KIE 的 JSON 提取逻辑与上游 `kie_image()` 一致：用 `\{[\s\S]*\}` 正则抓第一个
`{...}` 再解析；失败时给出 `warning`，同时保留 `raw` 原文。

## 运行

### 1. 先起推理服务（二选一）

```bash
python -m sglang.launch_server --model-path SeerRay-Lab/Xiaomi-OCR-0 \
  --host 127.0.0.1 --port 8000 --context-length 16384
```

```bash
vllm serve SeerRay-Lab/Xiaomi-OCR-0 --host 127.0.0.1 --port 8000 --max-model-len 16384
```

### 2. 起本项目

```bash
cd xiaomi-ocr-dotnet
dotnet run -c Release --urls http://127.0.0.1:5087
```

浏览器打开 <http://127.0.0.1:5087>。顶部健康条显示推理服务是否就绪。

### 无 GPU 时先冒烟

项目自带 `Mock` 开关，不调推理服务也能走通上传 + 响应链路：

```powershell
$env:XiaomiOcr__Mock = "true"
dotnet run --no-build -c Release --urls http://127.0.0.1:5087
```

想验证**真实 HTTP 调用链**（图片 base64、prompt 拼装、响应解析），再起一个
测试替身：

```powershell
dotnet run --project mock-inference --urls http://127.0.0.1:8000
```

它实现 `/v1/models` 和 `/v1/chat/completions`，会把收到的 prompt 里的
schema 字段原样抄成 JSON 返回。

## 配置（appsettings.json）

```json
"XiaomiOcr": {
  "ModelUrl": "http://127.0.0.1:8000/v1",
  "Model": "SeerRay-Lab/Xiaomi-OCR-0",
  "MaxTokens": 4096,
  "Temperature": 0.0,
  "RequestTimeoutSeconds": 300,
  "Mock": false
}
```

可用环境变量覆盖，例如 `XiaomiOcr__ModelUrl`、`XiaomiOcr__Mock`。

推理请求体对齐官方 `mcp_ocr_server.py` 的 `_chat()`：`temperature=0`、`top_p=0.8`、
`presence_penalty=0.0`、`repetition_penalty=1.0`、`chat_template_kwargs.enable_thinking=false`。

## 接口

### `POST /api/ocr`

`multipart/form-data`：

| 字段 | 必填 | 说明 |
|---|---|---|
| `image` | 是 | 图片文件 |
| `mode` | 否 | `kie` / `document` / `vqa`，默认 `kie` |
| `fields` | 否 | KIE 字段名，逗号或换行分隔 |
| `question` | vqa 时必填 | 问题 |
| `maxTokens` | 否 | 输出上限，默认 4096 |

返回样例（kie）：

```json
{
  "ok": true,
  "mode": "kie",
  "file": { "name": "invoice.png", "length": 12345, "contentType": "image/png" },
  "json": { "发票号码": "12345678", "开票日期": "2026-01-01" },
  "raw": "{...}",
  "warning": null,
  "mock": false,
  "latencyMs": 1870
}
```

### `GET /api/health`

返回模型配置与推理服务是否就绪（会探测 `{ModelUrl}/models`）。
`GET /api/ping` 只是连通性探针。

## 已知边界

- 图片以完整 base64 内联，未做缩放；大图会多占上下文。官方建议图片加提示词
  加请求输出不要超过模型上下文（默认 16384）。
- 只支持单张图片、非分块；PDF 与区域检测（PP-DocLayoutV3）未实现。
- 单请求串行，没做并发限制（官方 MCP 有并发信号量，这里没有）。
- 这是测试项目，未加鉴权，不要直接暴露到公网。

## 文件

| 文件 | 作用 |
|---|---|
| `Program.cs` | 路由与 DI |
| `XiaomiOcrClient.cs` | HTTP 调用 + 三种 prompt + JSON 提取 |
| `wwwroot/index.html` | 单文件页面上传/展示 |
| `mock-inference/` | 无 GPU 时的 OpenAI 兼容测试替身 |
| `test-data/invoice-test.png` | 发票类文档（1240×1700），测 KIE 抽字段 |
| `test-data/document-test.png` | 含表格与公式的说明页（1240×1754），测 document → Markdown |
| `test-data/big-test.png` | 约 824 KB 的噪点大图，测大文件上传 |
| `test-data/sample.png` | 最初的冒烟小图（866 B） |

### 测试文档

`invoice-test.png` 是照着电子发票版式做的**假发票**（页眉写明 NOT A REAL INVOICE）：
购买方/销售方名称与税号、发票号码 `0012345678`、开票日期 `2026-01-15`、
3 行明细表、合计与价税合计、备注。适合用下面这组字段测 KIE：

```
发票号码, 开票日期, 购买方名称, 销售方名称, 税号, 价税合计
```

`document-test.png` 有标题、编号段落、项目符号列表、两条公式（`E = mc²`、
`∫₀¹ x² dx = 1/3`）和一个 4 列 4 行的表格，适合看 document 模式有没有把
表格转成 HTML、公式转成 LaTeX。

这两张图是脚本用 `System.Drawing` 画的（GDI+ 默认渲染，非手写），文字为
ClearType 抗锯齿；如果模型对手写体或低质量扫描的鲁棒性更要紧，得另找真实样本。
