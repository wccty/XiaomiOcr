// 最小 OpenAI 兼容服务，用于在无 GPU 环境下验证 .NET 客户端的真实 HTTP 调用链。
// 启动：dotnet run --project mock-inference  (或直接看下面 run.ps1)
// 只是测试替身，不模拟模型能力。
using System.Text;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

string? lastPrompt = null;

app.MapGet("/v1/models", () => Results.Json(new
{
    data = new[] { new { id = "SeerRay-Lab/Xiaomi-OCR-0" } }
}));

app.MapPost("/v1/chat/completions", async (HttpRequest req) =>
{
    using var sr = new StreamReader(req.Body, Encoding.UTF8);
    var raw = await sr.ReadToEndAsync();
    using var doc = JsonDocument.Parse(raw);

    string prompt = "";
    string imagePart = "";
    var msg = doc.RootElement.GetProperty("messages")[0].GetProperty("content");
    foreach (var part in msg.EnumerateArray())
    {
        if (part.GetProperty("type").GetString() == "text")
            prompt = part.GetProperty("text").GetString() ?? "";
        else if (part.TryGetProperty("image_url", out var iu))
            imagePart = iu.GetProperty("url").GetString() ?? "";
    }
    lastPrompt = prompt;

    // 回显：KIE 模式把 prompt 里的 schema 字段抄回来；document 模式给一段 Markdown。
    string content;
    if (prompt.Contains("Please output the key information in JSON format", StringComparison.Ordinal))
    {
        var fields = JsonSerializer.Deserialize<Dictionary<string, string>>(
            prompt[prompt.IndexOf('{')..(prompt.LastIndexOf('}') + 1)]) ?? new();
        var obj = fields.Keys.ToDictionary(k => k, k => $"来自真实HTTP-{k}");
        content = JsonSerializer.Serialize(obj);
    }
    else
    {
        content = "# DOCUMENT\n\n| a | b |\n| - | - |\n| 1 | 2 |";
    }

    return Results.Json(new
    {
        id = "mock-1",
        model = "SeerRay-Lab/Xiaomi-OCR-0",
        choices = new[]
        {
            new
            {
                index = 0,
                message = new { role = "assistant", content },
                finish_reason = "stop"
            }
        },
        usage = new { prompt_tokens = 100, completion_tokens = 20, total_tokens = 120 },
        // 调试用
        echo = new { promptLen = prompt.Length, imageLen = imagePart.Length, promptHead = prompt.Length > 60 ? prompt[..60] : prompt }
    });
});

app.Run();
