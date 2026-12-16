# Xiaomi-OCR-0 模型文件直链（hf-mirror 镜像）

模型仓库：`xiaomi-research/Xiaomi-OCR-0`
镜像基址：`https://hf-mirror.com/xiaomi-research/Xiaomi-OCR-0/resolve/main/`
（Hugging Face 官方 `huggingface.co` 从这台机器直连不通，hf-mirror 可通，且会 302 到缓存。）

## 必须下载的 6 个文件

| 文件 | 大小 | 直链 |
|---|---:|---|
| `model.safetensors` | 1,746,937,856 (1.63 GB) | https://hf-mirror.com/xiaomi-research/Xiaomi-OCR-0/resolve/main/model.safetensors |
| `tokenizer.json` | 19,989,325 (19 MB) | https://hf-mirror.com/xiaomi-research/Xiaomi-OCR-0/resolve/main/tokenizer.json |
| `chat_template.jinja` | 7,755 | https://hf-mirror.com/xiaomi-research/Xiaomi-OCR-0/resolve/main/chat_template.jinja |
| `config.json` | 2,747 | https://hf-mirror.com/xiaomi-research/Xiaomi-OCR-0/resolve/main/config.json |
| `processor_config.json` | 1,191 | https://hf-mirror.com/xiaomi-research/Xiaomi-OCR-0/resolve/main/processor_config.json |
| `tokenizer_config.json` | 1,165 | https://hf-mirror.com/xiaomi-research/Xiaomi-OCR-0/resolve/main/tokenizer_config.json |

合计约 1.77 GB。

## 下载后放成的目录结构

vLLM 的 `--model-path` 指向这个目录，目录里必须平铺这 6 个文件：

```
Xiaomi-OCR-0/
├── model.safetensors
├── tokenizer.json
├── chat_template.jinja
├── config.json
├── processor_config.json
└── tokenizer_config.json
```

## 校验（可选，按需）

下载完可以对一下大小。`model.safetensors` 的 LFS oid（sha256）：
`d4551e9f6127ac9e35cff7b4f7a72a90410e03e6c8676a36f0e2b7eaeb5d5348`

```powershell
Get-ChildItem . | Select-Object Name, Length
```

## 备选：用 hf-mirror 的 CLI 下载

如果直接点链接慢或断，有两种更稳的方式：

```bash
# 方式 A：huggingface_hub 的 CLI，指定镜像
pip install huggingface_hub
set HF_ENDPOINT=https://hf-mirror.com
huggingface-cli download xiaomi-research/Xiaomi-OCR-0 --local-dir ./Xiaomi-OCR-0
```

```powershell
# 方式 B：curl 逐个下（支持断点续传）
$base = "https://hf-mirror.com/xiaomi-research/Xiaomi-OCR-0/resolve/main"
foreach ($f in "config.json","processor_config.json","tokenizer.json","tokenizer_config.json","chat_template.jinja","model.safetensors") {
  curl.exe -L -C - -o "Xiaomi-OCR-0\$f" "$base/$f"
}
```
