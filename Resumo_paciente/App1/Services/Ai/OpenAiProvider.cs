// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace App1.Services.Ai;

/// <summary>OpenAI e qualquer API compatível (DeepSeek, Groq, OpenRouter, Ollama, LM Studio...).</summary>
public sealed class OpenAiProvider : IAiProvider
{
    private readonly string _base;
    private readonly string _key;
    private readonly bool _official;

    private static readonly string[] NotChat =
    {
        "embedding", "whisper", "tts", "dall-e", "davinci", "babbage", "moderation", "audio",
        "realtime", "transcribe", "image", "search", "sora", "computer-use",
    };

    public OpenAiProvider(string baseUrl, string apiKey, bool official)
    {
        _base = baseUrl.Trim().TrimEnd('/');
        _key = (apiKey ?? "").Trim();
        _official = official;
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var req = new HttpRequestMessage(method, _base + path);
        if (_key.Length > 0) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        return req;
    }

    public async Task<List<AiModel>> ListModelsAsync(CancellationToken ct)
    {
        var json = await AiHttp.SendAsync(Request(HttpMethod.Get, "/models"), ct);
        var data = json["data"] as JsonArray ?? new JsonArray();

        var models = new List<(string Id, long Created)>();
        foreach (var n in data)
        {
            var id = AiHttp.Str(n?["id"]);
            if (string.IsNullOrWhiteSpace(id)) continue;
            long created = n?["created"] is JsonValue cv && cv.TryGetValue<long>(out var c) ? c : 0;
            models.Add((id, created));
        }

        if (_official)
        {
            models = models.Where(m =>
            {
                var id = m.Id.ToLowerInvariant();
                bool chat = id.StartsWith("gpt-") || id.StartsWith("chatgpt") || (id.Length > 1 && id[0] == 'o' && char.IsDigit(id[1]));
                return chat && !NotChat.Any(id.Contains);
            }).ToList();
        }

        return models
            .OrderByDescending(m => m.Created)
            .ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .Select(m => new AiModel(m.Id, m.Id))
            .ToList();
    }

    public async Task<AiResult> GenerateAsync(string model, string system, string user, int maxTokens, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user }),
        };
        // Na OpenAI oficial não mandamos limite: modelos de raciocínio gastam tokens
        // "pensando" e um limite baixo cortaria a resposta. Nos compatíveis, max_tokens.
        if (!_official && maxTokens > 0) body["max_tokens"] = maxTokens;

        var req = Request(HttpMethod.Post, "/chat/completions");
        req.Content = AiHttp.Json(body);
        var json = await AiHttp.SendAsync(req, ct);

        var choice = (json["choices"] as JsonArray)?.FirstOrDefault();
        var text = AiHttp.Str(choice?["message"]?["content"]);
        if (string.IsNullOrWhiteSpace(text))
        {
            var refusal = AiHttp.Str(choice?["message"]?["refusal"]);
            throw new AiException(refusal != null ? "A IA recusou: " + refusal : "A IA não devolveu texto.");
        }
        return new AiResult(text, AiHttp.Str(choice?["finish_reason"]) == "length");
    }
}
