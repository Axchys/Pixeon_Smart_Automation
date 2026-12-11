// Evolução IA - by axchys
// Copyright (c) 2026 Gustavo Soares Bitencourt (axchys). Uso livre e não comercial; venda proibida sem autorização do autor. Veja LICENSE.
using System;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace App1.Services;

internal static class Db
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string? ToText(object? v)
    {
        string? s = v switch
        {
            null or DBNull => null,
            string str => str,
            decimal d => d.ToString("0.###", PtBr),
            double db => db.ToString("0.###", PtBr),
            float f => f.ToString("0.###", PtBr),
            DateTime dt => dt.TimeOfDay == TimeSpan.Zero ? dt.ToString("dd/MM/yyyy") : dt.ToString("dd/MM/yyyy HH:mm"),
            byte[] => null,
            _ => Convert.ToString(v, CultureInfo.InvariantCulture),
        };
        s = s?.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    public static string? Str(SqlDataReader r, string col) => ToText(r[col]);

    public static DateTime? Date(SqlDataReader r, string col) =>
        r[col] is DateTime d ? d : null;

    public static decimal? Dec(SqlDataReader r, string col) =>
        r[col] switch
        {
            DBNull or null => null,
            decimal d => d,
            var o => decimal.TryParse(Convert.ToString(o, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out var x) ? x : null,
        };

    public static int? Int(SqlDataReader r, string col) =>
        r[col] is DBNull or null ? null : Convert.ToInt32(r[col], CultureInfo.InvariantCulture);

    public static bool Bool(SqlDataReader r, string col) =>
        r[col] is bool b ? b : r[col] is not DBNull && Convert.ToInt32(r[col], CultureInfo.InvariantCulture) != 0;
}
