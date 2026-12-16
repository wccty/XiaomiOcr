using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace XiaomiOcr.Web;

/// <summary>可选的请求参数。</summary>
public sealed class OcrRequest
{
    public IFormFile? Image { get; set; }
    public string Mode { get; set; } = "kie";          // kie | document | vqa
    public string? Fields { get; set; }                 // 逗号/换行分隔的字段名
    public string? Question { get; set; }
    public int? MaxTokens { get; set; }
}

/// <summary>识别结果。</summary>
public sealed class OcrResult
{
    /// <summary>结构化结果：KIE 为对象，document 为 null。</summary>
    public JsonObject? Json { get; set; }
    /// <summary>模型原始文本。</summary>
    public string Raw { get; set; } = string.Empty;
    /// <summary>document 模式的 Markdown。</summary>
    public string? Markdown { get; set; }
    /// <summary>vqa 模式的答案。</summary>
    public string? Answer { get; set; }
    public string? Warning { get; set; }
    public bool Mock { get; set; }
    public int LatencyMs { get; set; }
}

public sealed class XiaomiOcrOptions
{
    public string ModelUrl { get; set; } = "http://127.0.0.1:8000/v1";
    public string Model { get; set; } = "SeerRay-Lab/Xiaomi-OCR-0";
    public int MaxTokens { get; set; } = 4096;
    public double Temperature { get; set; } = 0.0;
    public int RequestTimeoutSeconds { get; set; } = 300;
    /// <summary>不调用真实推理服务，返回固定样本，便于在没有 GPU 的机器上冒烟测试。</summary>
    public bool Mock { get; set; }
}

public interface IXiaomiOcrClient
{
    Task<OcrResult> RecognizeAsync(OcrRequest request, CancellationToken ct);
}

/// <summary>
/// Xiaomi-OCR-0 的最小调用封装：OpenAI 兼容的 /chat/completions 接口，
/// 图片以 data URL 的内联 base64 传入。
/// </summary>
public sealed class XiaomiOcrClient : IXiaomiOcrClient
{
    // 官方 skills/xiaomi-ocr/mcp_ocr_server.py 中的 PROMPTS / _schema_prompt 原文。
    private const string DocumentPrompt =
        "Extract all information from the main body of the document image and represent it " +
        "in markdown format, ignoring headers and footers. Tables should be expressed in OTSL " +
        "format, formulas in the document should be represented using LATEX format, and the " +
        "parsing should be organized according to the reading order.";

    private const string DefaultKiePrompt =
        "Extract the key information from the document image as a JSON object. Use concise field names. Return JSON only; use an empty string for missing values.";

    private readonly HttpClient _http;
    private readonly XiaomiOcrOptions _options;
    private static readonly Regex JsonObjectRegex = new(@"\{[\s\S]*\}", RegexOptions.Compiled);

    public XiaomiOcrClient(HttpClient http, IOptions<XiaomiOcrOptions> options)
    {
        _http = http;
        _options = options.Value;
        _http.Timeout = TimeSpan.FromSeconds(_options.RequestTimeoutSeconds);
    }

    public async Task<OcrResult> RecognizeAsync(OcrRequest request, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();

        if (_options.Mock)
        {
            return BuildMock(request, sw);
        }

        if (request.Image is null || request.Image.Length == 0)
            throw new ArgumentException("image is required");

        var mime = string.IsNullOrWhiteSpace(request.Image.ContentType)
            ? "image/png"
            : request.Image.ContentType;

        await using var ms = new MemoryStream();
        await request.Image.CopyToAsync(ms, ct);
        var b64 = Convert.ToBase64String(ms.ToArray());
        var dataUrl = $"data:{mime};base64,{b64}";

        var mode = (request.Mode ?? "kie").Trim().ToLowerInvariant();
        var (prompt, maxTokens) = BuildPrompt(request, mode);

        var payload = new JsonObject
        {
            ["model"] = _options.Model,
            ["messages"] = new JsonArray(
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray(
                        new JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JsonObject { ["url"] = dataUrl }
                        },
                        new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = prompt
                        })
                }),
            ["max_tokens"] = maxTokens,
            ["temperature"] = _options.Temperature,
            ["top_p"] = 0.8,
            ["presence_penalty"] = 0.0,
            ["repetition_penalty"] = 1.0,
            ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false }
        };

        var url = _options.ModelUrl.TrimEnd('/') + "/chat/completions";
        using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        string body;
        try
        {
            using var resp = await _http.PostAsync(url, content, ct);
            body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                var hint = body.Contains("maximum context length", StringComparison.OrdinalIgnoreCase)
                    ? " 图片/提示词加上请求的输出超出了模型上下文，请减小 max_tokens 或压缩图片。"
                    : string.Empty;
                throw new InvalidOperationException(
                    $"推理服务返回 HTTP {(int)resp.StatusCode}：{Truncate(body, 400)}{hint}");
            }
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException(
                $"连接不到本地推理服务 {_options.ModelUrl}：{ex.Message}。请先启动 SGLang 或 vLLM。", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException(
                $"推理服务请求超时（{_options.RequestTimeoutSeconds}s）。", ex);
        }

        string text;
        string? finishReason;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var choice = doc.RootElement.GetProperty("choices")[0];
            finishReason = choice.TryGetProperty("finish_reason", out var fr) ? fr.GetString() : null;
            var message = choice.GetProperty("message").GetProperty("content");
            text = message.ValueKind == JsonValueKind.String
                ? message.GetString() ?? string.Empty
                : ConcatContentParts(message);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            throw new InvalidOperationException($"无法解析推理服务响应：{Truncate(body, 300)}", ex);
        }

        text = text.Trim();
        if (text.Length == 0)
            throw new InvalidOperationException("模型返回了空响应。");

        if (finishReason == "length")
            throw new InvalidOperationException(
                $"模型输出被截断（max_tokens={maxTokens}）。请增大 max_tokens 或缩小输入图片。");

        sw.Stop();
        var result = new OcrResult
        {
            Raw = text,
            LatencyMs = (int)sw.ElapsedMilliseconds,
            Mock = false
        };

        switch (mode)
        {
            case "document":
                result.Markdown = text;
                break;
            case "vqa":
                result.Answer = text;
                break;
            default:
                // 官方 kie_image 的逻辑：正则抓第一个 {...} 再 json.loads。
                var m = JsonObjectRegex.Match(text);
                if (!m.Success)
                {
                    result.Warning = "模型输出中没有找到 JSON 对象。";
                    break;
                }
                try
                {
                    var parsed = JsonNode.Parse(m.Value) as JsonObject;
                    if (parsed is null)
                    {
                        result.Warning = "模型输出了一段 JSON，但不是对象。";
                        break;
                    }
                    result.Json = parsed;
                }
                catch (JsonException)
                {
                    result.Warning = "模型输出中包含 JSON，但解析失败。";
                }
                break;
        }

        return result;
    }

    private (string Prompt, int MaxTokens) BuildPrompt(OcrRequest request, string mode)
    {
        var maxTokens = request.MaxTokens is > 0 and <= 16384
            ? request.MaxTokens.Value
            : _options.MaxTokens;

        if (mode == "document")
            return (DocumentPrompt, maxTokens);

        if (mode == "vqa")
        {
            var q = (request.Question ?? string.Empty).Trim();
            if (q.Length == 0) throw new ArgumentException("vqa 模式需要 question");
            return (q + "\nAnswer the question using a single word or phrase.", 1024);
        }

        // kie：构造 JSON schema 提示词，与上游 _schema_prompt 一致。
        var fields = (request.Fields ?? string.Empty)
            .Replace('，', ',')
            .Replace('\n', ',')
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct()
            .ToList();

        if (fields.Count == 0)
            return (DefaultKiePrompt, maxTokens);

        var schema = new JsonObject();
        foreach (var f in fields) schema[f] = string.Empty;
        var prompt = "Extract key information in the image\n\n" +
                     "Please output the key information in JSON format according to the following schema:\n" +
                     schema.ToJsonString(new JsonSerializerOptions
                     {
                         WriteIndented = true,
                         Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                     });
        return (prompt, maxTokens);
    }

    private static string ConcatContentParts(JsonElement message)
    {
        var sb = new StringBuilder();
        foreach (var part in message.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.Object &&
                part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
            {
                sb.Append(t.GetString());
            }
        }
        return sb.ToString();
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    private static OcrResult BuildMock(OcrRequest request, System.Diagnostics.Stopwatch sw)
    {
        sw.Stop();
        var mode = (request.Mode ?? "kie").ToLowerInvariant();
        var result = new OcrResult { Mock = true, LatencyMs = (int)sw.ElapsedMilliseconds, Raw = "{}" };

        if (mode == "document")
        {
            result.Markdown = "# 示例文档\n\n| 字段 | 值 |\n| --- | --- |\n| 姓名 | 张三 |\n\n这是 mock 模式的 Markdown 输出。";
            result.Raw = result.Markdown;
            return result;
        }
        if (mode == "vqa")
        {
            result.Answer = "张三";
            result.Raw = result.Answer;
            return result;
        }

        var fields = (request.Fields ?? string.Empty)
            .Replace('，', ',')
            .Replace('\n', ',')
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct()
            .ToList();

        var obj = new JsonObject();
        if (fields.Count == 0)
        {
            obj["name"] = "张三";
            obj["amount"] = "123.45";
            obj["date"] = "2026-01-01";
        }
        else
        {
            foreach (var f in fields) obj[f] = $"mock-{f}";
        }
        result.Json = obj;
        result.Raw = obj.ToJsonString(new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        return result;
    }
}
