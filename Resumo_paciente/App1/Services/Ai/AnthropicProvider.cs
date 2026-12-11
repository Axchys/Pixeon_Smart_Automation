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

public sealed class AnthropicProvider : IAiProvider
{
    private const string Base = "https://api.anthropic.com/v1";
    private readonly string _key;

    public AnthropicProvider(string apiKey) => _key = (apiKey ?? "").Trim();

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var req = new HttpRequestMessage(method, Base + path);
        req.Headers.Add("x-api-key", _key);
        req.Headers.Add("anthropic-version", "2023-06-01");
        return req;
    }

    public async Task<List<AiModel>> ListModelsAsync(CancellationToken ct)
    {
        var result = new List<AiModel>();
        string? after = null;
        for (int page = 0; page < 20; page++)
        {
            var path = "/models?limit=100" + (after != null ? "&after_id=" + System.Uri.EscapeDataString(after) : "");
            var json = await AiHttp.SendAsync(Request(HttpMethod.Get, path), ct);
            foreach (var n in json["data"] as JsonArray ?? new JsonArray())
            {
                var id = AiHttp.Str(n?["id"]);
                if (!string.IsNullOrWhiteSpace(id))
                    result.Add(new AiModel(id, AiHttp.Str(n?["display_name"]) ?? id));
            }
            bool more = json["has_more"] is JsonValue hv && hv.TryGetValue<bool>(out var b) && b;
            after = AiHttp.Str(json["last_id"]);
            if (!more || after == null) break;
        }
        return result; // a API já devolve do mais novo para o mais antigo
    }

    public async Task<AiResult> GenerateAsync(string model, string system, string user, int maxTokens, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = maxTokens > 0 ? maxTokens : 8000,
            ["system"] = system,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = user }),
        };
        var req = Request(HttpMethod.Post, "/messages");
        req.Content = AiHttp.Json(body);
        var json = await AiHttp.SendAsync(req, ct);

        var sb = new StringBuilder();
        foreach (var block in json["content"] as JsonArray ?? new JsonArray())
            if (AiHttp.Str(block?["type"]) == "text") sb.Append(AiHttp.Str(block?["text"]));

        if (sb.Length == 0) throw new AiException("A IA não devolveu texto (motivo: " + (AiHttp.Str(json["stop_reason"]) ?? "?") + ").");
        return new AiResult(sb.ToString(), AiHttp.Str(json["stop_reason"]) == "max_tokens");
    }
}
