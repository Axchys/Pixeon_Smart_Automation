// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace App1.Services.Ai;

public sealed class GeminiProvider : IAiProvider
{
    private const string Base = "https://generativelanguage.googleapis.com/v1beta";
    private readonly string _key;

    private static readonly string[] NotText = { "embedding", "aqa", "imagen", "veo", "tts", "image", "audio", "live" };

    public GeminiProvider(string apiKey) => _key = (apiKey ?? "").Trim();

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var req = new HttpRequestMessage(method, Base + path);
        req.Headers.Add("x-goog-api-key", _key); // no cabeçalho, não na URL
        return req;
    }

    public async Task<List<AiModel>> ListModelsAsync(CancellationToken ct)
    {
        var result = new List<AiModel>();
        string? token = null;
        for (int page = 0; page < 20; page++)
        {
            var path = "/models?pageSize=1000" + (token != null ? "&pageToken=" + System.Uri.EscapeDataString(token) : "");
            var json = await AiHttp.SendAsync(Request(HttpMethod.Get, path), ct);
            foreach (var n in json["models"] as JsonArray ?? new JsonArray())
            {
                var name = AiHttp.Str(n?["name"]) ?? "";
                var id = name.StartsWith("models/") ? name[7..] : name;
                var methods = (n?["supportedGenerationMethods"] as JsonArray)?.Select(AiHttp.Str).ToList() ?? new List<string?>();
                if (id.Length == 0 || !methods.Contains("generateContent")) continue;
                if (NotText.Any(x => id.Contains(x, System.StringComparison.OrdinalIgnoreCase))) continue;
                result.Add(new AiModel(id, AiHttp.Str(n?["displayName"]) ?? id));
            }
            token = AiHttp.Str(json["nextPageToken"]);
            if (string.IsNullOrEmpty(token)) break;
        }
        return result;
    }

    public async Task<AiResult> GenerateAsync(string model, string system, string user, int maxTokens, CancellationToken ct)
    {
        // Sem maxOutputTokens: nos modelos que "pensam", o limite inclui o raciocínio e cortaria a resposta.
        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = system }) },
            ["contents"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray(new JsonObject { ["text"] = user }),
            }),
        };
        var req = Request(HttpMethod.Post, $"/models/{model}:generateContent");
        req.Content = AiHttp.Json(body);
        var json = await AiHttp.SendAsync(req, ct);

        var cand = (json["candidates"] as JsonArray)?.FirstOrDefault();
        if (cand == null)
        {
            var block = AiHttp.Str(json["promptFeedback"]?["blockReason"]);
            throw new AiException("O Gemini não devolveu resposta" + (block != null ? " (bloqueado: " + block + ")" : "") + ".");
        }

        var sb = new StringBuilder();
        foreach (var part in cand["content"]?["parts"] as JsonArray ?? new JsonArray())
        {
            bool thought = part?["thought"] is JsonValue tv && tv.TryGetValue<bool>(out var t) && t;
            if (!thought) sb.Append(AiHttp.Str(part?["text"]));
        }
        var finish = AiHttp.Str(cand["finishReason"]);
        if (sb.Length == 0) throw new AiException("O Gemini não devolveu texto (motivo: " + (finish ?? "?") + ").");
        return new AiResult(sb.ToString(), finish == "MAX_TOKENS");
    }
}
