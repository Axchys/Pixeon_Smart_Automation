// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using App1.Services;
using App1.Services.Ai;

namespace App1.Models;

/// <summary>
/// Configurações do app. Senha do banco e chaves de API ficam criptografadas
/// com DPAPI (só o mesmo usuário do Windows, no mesmo PC, consegue ler).
/// </summary>
public sealed class AppSettings
{
    // ---------- Banco (SMART / SQL Server) ----------
    public string Server { get; set; } = "";
    public string Database { get; set; } = "";
    public bool WindowsAuth { get; set; } = true;
    public string User { get; set; } = "";
    public string? PasswordProtected { get; set; }
    public bool RequireEncryption { get; set; }
    public bool TrustServerCertificate { get; set; } = true;
    /// <summary>Lê sem esperar bloqueios do SMART (READ UNCOMMITTED).</summary>
    public bool ReadWithoutLocks { get; set; } = true;
    public int CommandTimeoutSeconds { get; set; } = 90;

    // ---------- Inteligência artificial ----------
    public string Provider { get; set; } = AiProviderIds.OpenAI;
    public Dictionary<string, string> ApiKeysProtected { get; set; } = new();
    public Dictionary<string, string> Models { get; set; } = new();
    public string CustomBaseUrl { get; set; } = "http://localhost:11434/v1";
    public int MaxOutputTokens { get; set; } = 8000;

    // ---------- O que é enviado ----------
    public bool Anonymize { get; set; } = true;
    public bool IncludeConfidentialExams { get; set; }
    public int MaxCharsToAi { get; set; } = 150_000;
    public int MaxCharsPerItem { get; set; } = 8_000;
    public int MaxRtfBytes { get; set; } = 3_000_000;
    // O antigo "Período dos dados" (DefaultPeriod) saiu: "Gerar relatório" usa sempre o último
    // atendimento e "Histórico completo" usa tudo. Um config.json antigo com o campo continua abrindo.
    public bool IncludePrescriptions { get; set; } = true;
    /// <summary>
    /// (Avançado) SELECT que devolve o PDF do laudo quando ele não fica na tabela rcl.
    /// Parâmetros: @pac_reg, @dthr, @osm_serie, @osm, @smm, @cod. Vazio = descoberta automática.
    /// </summary>
    public string? PdfQuery { get; set; }

    // ---------- Aparência / prompt ----------
    public string Theme { get; set; } = "Light";
    public string? CustomPrompt { get; set; }
    /// <summary>Prompt do botão "Histórico completo" (null = padrão).</summary>
    public string? CustomHistoryPrompt { get; set; }

    // ---------- Exames sugeridos (null = padrão) ----------
    /// <summary>SELECT da lista fechada: coluna 1 = código, coluna 2 = nome, coluna "grupo" opcional.</summary>
    public string? ExamQuery { get; set; }
    public string? ExamNotes { get; set; }
    public string? ExamPrompt { get; set; }

    [JsonIgnore]
    public string EffectiveExamQuery =>
        string.IsNullOrWhiteSpace(ExamQuery) ? DefaultExamPrompt.Query : ExamQuery!;

    [JsonIgnore]
    public string EffectiveExamNotes => ExamNotes ?? DefaultExamPrompt.Notes;

    [JsonIgnore]
    public string EffectiveExamPrompt =>
        string.IsNullOrWhiteSpace(ExamPrompt) ? DefaultExamPrompt.Text : ExamPrompt!;

    [JsonIgnore]
    public string Password
    {
        get => Secret.Unprotect(PasswordProtected);
        set => PasswordProtected = Secret.Protect(value);
    }

    public string GetApiKey(string provider) =>
        ApiKeysProtected.TryGetValue(provider, out var v) ? Secret.Unprotect(v) : "";

    public void SetApiKey(string provider, string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) ApiKeysProtected.Remove(provider);
        else ApiKeysProtected[provider] = Secret.Protect(key.Trim())!;
    }

    public string GetModel(string provider) =>
        Models.TryGetValue(provider, out var m) ? m : "";

    [JsonIgnore]
    public bool DatabaseConfigured =>
        !string.IsNullOrWhiteSpace(Server) && !string.IsNullOrWhiteSpace(Database);

    [JsonIgnore]
    public string EffectivePrompt =>
        string.IsNullOrWhiteSpace(CustomPrompt) ? DefaultPrompt.Text : CustomPrompt!;

    [JsonIgnore]
    public string EffectiveHistoryPrompt =>
        string.IsNullOrWhiteSpace(CustomHistoryPrompt) ? DefaultHistoryPrompt.Text : CustomHistoryPrompt!;

    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this)) ?? new AppSettings();
}
