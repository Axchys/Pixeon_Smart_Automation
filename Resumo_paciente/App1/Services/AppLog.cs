// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.IO;

namespace App1.Services;

/// <summary>Log de erros técnicos. Não grava dados de paciente.</summary>
public static class AppLog
{
    public static void Write(string context, Exception? ex = null)
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.Folder);
            File.AppendAllText(Path.Combine(SettingsStore.Folder, "erros.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}{(ex == null ? "" : ": " + ex.GetType().Name + " - " + ex.Message)}{Environment.NewLine}");
        }
        catch { /* log nunca derruba o app */ }
    }
}
