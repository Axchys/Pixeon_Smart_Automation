// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using App1.Models;

namespace App1.Services;

public static class SettingsStore
{
    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EvolucaoIA");

    private static string FilePath => Path.Combine(Folder, "config.json");
    public static string FieldLabelsPath => Path.Combine(Folder, "campos_formulario.json");

    private static readonly JsonSerializerOptions WriteOpt = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions ReadOpt = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), ReadOpt) ?? new AppSettings();
        }
        catch (Exception ex) { AppLog.Write("Falha ao ler config.json", ex); }
        return new AppSettings();
    }

    public static void Save(AppSettings s)
    {
        Directory.CreateDirectory(Folder);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, WriteOpt));
        File.Move(tmp, FilePath, overwrite: true);
    }

    /// <summary>
    /// Rótulos dos campos de ficha do SMART ("@#7529@9O" etc.).
    /// Chave = "ficha@campo". O arquivo pode ser editado para dar nome aos campos novos.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultFieldLabels = new Dictionary<string, string>
    {
        ["7529@1"] = "TEMP",
        ["7529@2"] = "PA SIST",
        ["7529@3"] = "PA DIAST",
        ["7529@6"] = "FC",
        ["7529@7"] = "SPO2",
        ["7529@9"] = "QUEIXA PRINCIPAL",
        ["7529@10"] = "EVOLUÇÃO",
        ["7529@18"] = "HIPÓTESE DIAGNÓSTICA",
        ["7529@20"] = "CONDUTA",
        ["7529@21"] = "CID",
        ["7529@22"] = "ALERGIA",
        ["7529@23"] = "CLASSIFICAÇÃO DE RISCO",
        ["7529@25"] = "EXAME FÍSICO",
        // 64000 numa queda de patinete: quase certamente o peso. Confirme na ficha do SMART.
        ["7529@28"] = "PROVÁVEL PESO EM KG (CONFERIR)",
        ["7526@1"] = "ANAMNESE / EXAME",
        ["7526@4"] = "CONDUTA",
    };

    public static void EnsureFieldLabelsFile()
    {
        if (File.Exists(FieldLabelsPath)) return;
        Directory.CreateDirectory(Folder);
        var lines = new List<string>
        {
            "// Nomes dos campos das fichas do SMART.",
            "// Formato: \"FICHA@CAMPO\": \"NOME QUE A IA VAI VER\".",
            "// Quando o app avisar de campos sem nome (ex.: 7531@4), acrescente aqui.",
            "{",
        };
        var items = DefaultFieldLabels.Select(kv => $"  \"{kv.Key}\": \"{kv.Value}\"").ToList();
        lines.Add(string.Join(",\n", items));
        lines.Add("}");
        File.WriteAllText(FieldLabelsPath, string.Join("\n", lines));
    }

    public static Dictionary<string, string> LoadFieldLabels()
    {
        var result = new Dictionary<string, string>(DefaultFieldLabels, StringComparer.OrdinalIgnoreCase);
        try
        {
            EnsureFieldLabelsFile();
            var custom = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FieldLabelsPath), ReadOpt);
            if (custom != null)
                foreach (var kv in custom)
                    if (!string.IsNullOrWhiteSpace(kv.Value))
                        result[kv.Key.Trim()] = kv.Value.Trim().ToUpperInvariant();
        }
        catch (Exception ex) { AppLog.Write("campos_formulario.json inválido; usando o padrão", ex); }
        return result;
    }
}
