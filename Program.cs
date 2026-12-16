using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using XiaomiOcr.Web;

var builder = WebApplication.CreateBuilder(args);

// 大文件上传时 ASP.NET 会把 multipart 缓冲到 %TEMP%，某些受限环境（TEMP 不可写）
// 会在这里抛 UnauthorizedAccessException。把缓冲阈值设到整型上限后，常用大小的
// 上传都留在内存，不再落盘到临时目录。同时放宽请求体上限到 50 MB。
builder.WebHost.ConfigureKestrel(o =>
{
    o.Limits.MaxRequestBodySize = 50 * 1024 * 1024;   // 50 MB
});
builder.Services.Configure<FormOptions>(o =>
{
    o.MemoryBufferThreshold = int.MaxValue;            // 整型上限：尽量不落临时文件
    o.MultipartBodyLengthLimit = 50 * 1024 * 1024;
});

builder.Services.Configure<XiaomiOcrOptions>(builder.Configuration.GetSection("XiaomiOcr"));
builder.Services.AddHttpClient<IXiaomiOcrClient, XiaomiOcrClient>();
builder.Services.ConfigureHttpJsonOptions(o =>
{
    // 中文不转义成 \uXXXX，前端直接可读。
    o.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
});
builder.Services.AddEndpointsApiExplorer();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

// 健康检查：先看配置，再看推理服务 /models 里有没有声明该模型。
app.MapGet("/api/health", async (IOptions<XiaomiOcrOptions> opt, IHttpClientFactory factory, CancellationToken ct) =>
{
    var o = opt.Value;
    var http = factory.CreateClient();
    var payload = new JsonObject
    {
        ["modelUrl"] = o.ModelUrl,
        ["model"] = o.Model,
        ["mock"] = o.Mock,
        ["maxTokens"] = o.MaxTokens
    };

    if (o.Mock)
    {
        payload["inferenceReady"] = true;
        payload["note"] = "mock 模式：不调用推理服务";
        return Results.Json(payload);
    }

    try
    {
        var url = o.ModelUrl.TrimEnd('/') + "/models";
        using var resp = await http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode)
        {
            payload["inferenceReady"] = false;
            payload["error"] = $"推理服务返回 HTTP {(int)resp.StatusCode}";
            return Results.Json(payload);
        }
        var body = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        var ids = new List<string>();
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in data.EnumerateArray())
                if (m.TryGetProperty("id", out var id)) ids.Add(id.GetString() ?? "");
        }
        payload["inferenceReady"] = ids.Contains(o.Model);
        payload["servedModels"] = new JsonArray(ids.Select(x => (JsonNode)x!).ToArray());
    }
    catch (Exception ex)
    {
        payload["inferenceReady"] = false;
        payload["error"] = ex.Message;
    }
    return Results.Json(payload);
});

// 上传图片 → 调用模型 → 返回 JSON（KIE 模式）。
app.MapPost("/api/ocr", async (HttpRequest request, IXiaomiOcrClient client, CancellationToken ct) =>
{
    if (!request.HasFormContentType)
        return Results.Json(new { error = "请使用 multipart/form-data 上传图片" }, statusCode: 400);

    var form = await request.ReadFormAsync(ct);
    var file = form.Files.GetFile("image");
    if (file is null || file.Length == 0)
        return Results.Json(new { error = "缺少 image 文件字段" }, statusCode: 400);

    var mode = form["mode"].ToString().Trim().ToLowerInvariant();
    if (mode is not ("kie" or "document" or "vqa"))
        return Results.Json(new { error = "mode 只能是 kie、document 或 vqa" }, statusCode: 400);

    int? maxTokens = int.TryParse(form["maxTokens"], out var mt) ? mt : null;

    var ocrRequest = new OcrRequest
    {
        Image = file,
        Mode = mode,
        Fields = form["fields"].ToString(),
        Question = form["question"].ToString(),
        MaxTokens = maxTokens
    };

    try
    {
        var result = await client.RecognizeAsync(ocrRequest, ct);
        return Results.Json(new
        {
            ok = true,
            mode,
            file = new { name = file.FileName, length = file.Length, contentType = file.ContentType },
            json = result.Json,
            raw = result.Raw,
            markdown = result.Markdown,
            answer = result.Answer,
            warning = result.Warning,
            mock = result.Mock,
            latencyMs = result.LatencyMs
        });
    }
    catch (ArgumentException ex)
    {
        return Results.Json(new { ok = false, error = ex.Message }, statusCode: 400);
    }
    catch (InvalidOperationException ex)
    {
        return Results.Json(new { ok = false, error = ex.Message }, statusCode: 502);
    }
});

// 简单连通性测试：不传图片，确认推理服务是否在。
app.MapGet("/api/ping", async (IOptions<XiaomiOcrOptions> opt, IHttpClientFactory factory, CancellationToken ct) =>
{
    var o = opt.Value;
    if (o.Mock) return Results.Text("mock mode: inference skipped");
    var http = factory.CreateClient();
    var url = o.ModelUrl.TrimEnd('/') + "/models";
    using var resp = await http.GetAsync(url, ct);
    return Results.Text($"{(int)resp.StatusCode} {resp.ReasonPhrase}");
});

app.Run();
