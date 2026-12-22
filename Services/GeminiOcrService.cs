using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DreamNotes.Services;

public static class GeminiOcrService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };

    public static async Task<(bool Success, string Text, string? Error)> RecognizeImageBytesAsync(
        byte[] imageBytes,
        string apiKey,
        string model = "gemini-2.5-flash")
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return (false, string.Empty, "尚未設定 Gemini API Key。");
        }

        try
        {
            var mimeType = DetectMimeType(imageBytes);
            var base64 = Convert.ToBase64String(imageBytes);

            var payload = new JsonObject
            {
                ["contents"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["parts"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["text"] = "請精準辨識這張圖片中的所有文字（包含手寫筆記、印刷字、待辦清單、表格與中英文）。請直接輸出辨識出的純文字內容，保留原本的換行與條列結構，不要加上任何前言、結語或 Markdown 程式碼區塊符號。"
                            },
                            new JsonObject
                            {
                                ["inline_data"] = new JsonObject
                                {
                                    ["mime_type"] = mimeType,
                                    ["data"] = base64
                                }
                            }
                        }
                    }
                },
                ["generationConfig"] = new JsonObject
                {
                    ["temperature"] = 0.1
                }
            };

            var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey)}";
            using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await Http.PostAsync(url, content);
            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                return (false, string.Empty, $"AI 辨識失敗 (HTTP {(int)response.StatusCode})");
            }

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("candidates", out var candidates)
                && candidates.ValueKind == JsonValueKind.Array
                && candidates.GetArrayLength() > 0)
            {
                var first = candidates[0];
                if (first.TryGetProperty("content", out var contentEl)
                    && contentEl.TryGetProperty("parts", out var parts)
                    && parts.ValueKind == JsonValueKind.Array)
                {
                    var sb = new StringBuilder();
                    foreach (var part in parts.EnumerateArray())
                    {
                        if (part.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                        {
                            sb.Append(textEl.GetString());
                        }
                    }

                    return (true, sb.ToString().Trim(), null);
                }
            }

            return (true, string.Empty, "未在圖片中偵測到文字。");
        }
        catch (Exception ex)
        {
            return (false, string.Empty, $"AI 辨識連線失敗：{ex.Message}");
        }
    }

    private static string DetectMimeType(byte[] b)
    {
        if (b.Length >= 4 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length >= 4 && b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x38) return "image/gif";
        if (b.Length >= 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 && b[8] == 0x57 && b[9] == 0x45) return "image/webp";
        return "image/png";
    }
}
