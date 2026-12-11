// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Security.Cryptography;
using System.Text;

namespace App1.Services;

/// <summary>Criptografia de senha/chaves com DPAPI (vinculada ao usuário do Windows).</summary>
internal static class Secret
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("EvolucaoIA.v1");

    public static string? Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return null;
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(bytes);
    }

    public static string Unprotect(string? protectedText)
    {
        if (string.IsNullOrEmpty(protectedText)) return "";
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (CryptographicException) { return ""; } // config copiada de outro usuário/PC
        catch (FormatException) { return ""; }
    }
}
