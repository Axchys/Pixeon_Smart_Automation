// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System.Reflection;

namespace App1.Services;

/// <summary>Identidade do aplicativo (autoria: axchys).</summary>
public static class AppInfo
{
    public const string Name = "Evolução IA";
    public const string Author = "axchys";
    public const string Credit = "by " + Author;
    public const string FullName = Name + " " + Credit;
    public const string Copyright = "© 2026 Gustavo Soares Bitencourt (axchys)";
    public const string LicenseSummary = "Uso livre e não comercial: pode usar, copiar e modificar sem pagar nada. "
        + "Vender, cobrar pelo software ou incluí-lo em produto pago é proibido sem autorização escrita do autor. Veja o arquivo LICENSE.";

    public static string Version =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
}
