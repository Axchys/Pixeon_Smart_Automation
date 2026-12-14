"""
Preenche o modelo "MODELO_VISITAS_PRONTO_SOCORRO" com as evolucoes medicas (EVOLMED)
do Smart (SQL Server), uma linha por evolucao.

Uso:
    python preencher_visitas.py                         -> mes anterior
    python preencher_visitas.py --inicio 2026-10-01 --fim 2026-10-31
    python preencher_visitas.py --modelo MODELO.xlsx --saida VISITAS_OUT_2026.xlsx

Requisitos:
    pip install pyodbc openpyxl
    + "ODBC Driver 17 for SQL Server" ou "ODBC Driver 18 for SQL Server" instalado no Windows
"""

import argparse
import os
import sys
from copy import copy
from datetime import date, datetime, timedelta

import openpyxl
import pyodbc

# ---------------------------------------------------------------- CONFIGURACAO
# Pode sobrescrever por variavel de ambiente (SMART_SERVER, SMART_DB, SMART_USER, SMART_PASS)
SERVIDOR = os.getenv("SMART_SERVER", "192.168.1.10")
BANCO    = os.getenv("SMART_DB",     "smart")
USUARIO  = os.getenv("SMART_USER",   "usr_smart")
SENHA    = os.getenv("SMART_PASS",   "Cot3F@px")

# Medicos: codigo do prestador (psv_cod) -> nome que vai na coluna MEDICO.
# None = usa o nome do cadastro (psv_nome). Se a lista suspensa da planilha
# usar outro nome (ex.: "DR. JULIO"), coloque aqui.
MEDICOS = {
    41348: None,   # JULIO CARLOS OLIVEIRA BATISTA JUNIOR
    #40323: None,    MATHEUS BARBOSA DE SOUSA
}

# Unidades (str_cod): Apartamento, Enfermarias, Sala Vermelha
UNIDADES = ["57", "APT", "3P", "21", "56", "3X"]

SERVICO_EVOLUCAO = "EVOLMED"

MODELO_PADRAO = r"C:\Users\userAdmin\Downloads\MODELO.xlsx"
LINHA_INICIAL = 5      # primeira linha de dados no modelo
LINHA_FINAL_MODELO = 59  # ultima linha formatada no modelo
COL = {"data": 1, "paciente": 2, "convenio": 3, "medico": 4, "qtd": 5, "repasse": 6}
# ------------------------------------------------------------------------------


SQL = f"""
SET NOCOUNT ON;
SELECT  rcl.rcl_dthr      AS data_evolucao,
        pac.pac_nome      AS paciente,
        cnv.cnv_nome      AS convenio,
        psv.psv_cod       AS medico_cod,
        psv.psv_nome      AS medico,
        lt.str_nome       AS unidade
FROM    rcl
JOIN    psv ON psv.psv_cod = rcl.rcl_med
JOIN    pac ON pac.pac_reg = rcl.rcl_pac
LEFT JOIN hsp ON hsp.hsp_pac = rcl.rcl_pac
             AND hsp.hsp_num = rcl.rcl_hsp
LEFT JOIN cnv ON cnv.cnv_cod = hsp.hsp_cnv
CROSS APPLY (   -- leito em que o paciente estava na hora da evolucao (1 so, evita duplicar)
        SELECT TOP 1 str.str_cod, str.str_nome
        FROM   lto
        JOIN   loc ON loc.loc_cod = lto.lto_loc_cod
        JOIN   str ON str.str_cod = loc.loc_str
        WHERE  lto.lto_pac_reg = rcl.rcl_pac
          AND  lto.lto_hsp_num = rcl.rcl_hsp
          AND  rcl.rcl_dthr >= lto.lto_dthr_ini
          AND  ( rcl.rcl_dthr <  lto.lto_dthr_fim
              OR lto.lto_dthr_ini = lto.lto_dthr_fim
              OR lto.lto_dthr_fim IS NULL )
        ORDER BY lto.lto_dthr_ini DESC
) lt
WHERE   rcl.rcl_tpcod = 'S'
  AND   rcl.rcl_cod   = ?
  AND   rcl.rcl_stat NOT IN ('A','C')
  AND   rcl.rcl_dthr >= ?
  AND   rcl.rcl_dthr <  ?
  AND   rcl.rcl_med IN ({",".join("?" * len(MEDICOS))})
  AND   lt.str_cod  IN ({",".join("?" * len(UNIDADES))})
ORDER BY rcl.rcl_dthr, psv.psv_nome, pac.pac_nome;
"""


def escolher_driver():
    drivers = pyodbc.drivers()
    for d in ("ODBC Driver 18 for SQL Server", "ODBC Driver 17 for SQL Server", "SQL Server"):
        if d in drivers:
            return d
    sys.exit("Nenhum driver ODBC de SQL Server encontrado. Instale o 'ODBC Driver 17/18 for SQL Server'.")


def buscar_evolucoes(inicio: date, fim: date):
    driver = escolher_driver()
    conn_str = (
        f"DRIVER={{{driver}}};SERVER={SERVIDOR};DATABASE={BANCO};"
        f"UID={USUARIO};PWD={SENHA};TrustServerCertificate=yes;ApplicationIntent=ReadOnly"
    )
    params = [SERVICO_EVOLUCAO,
              datetime.combine(inicio, datetime.min.time()),
              datetime.combine(fim + timedelta(days=1), datetime.min.time()),
              *MEDICOS.keys(), *UNIDADES]
    with pyodbc.connect(conn_str, timeout=15) as conn:
        cur = conn.cursor()
        cur.execute(SQL, params)
        cols = [c[0] for c in cur.description]
        return [dict(zip(cols, r)) for r in cur.fetchall()]


def copiar_estilo(ws, linha_origem, linha_destino):
    for col in range(1, len(COL) + 1):
        o, d = ws.cell(linha_origem, col), ws.cell(linha_destino, col)
        d.font, d.border, d.fill = copy(o.font), copy(o.border), copy(o.fill)
        d.alignment, d.protection = copy(o.alignment), copy(o.protection)
        d.number_format = o.number_format


def preencher(modelo: str, saida: str, linhas):
    wb = openpyxl.load_workbook(modelo)
    ws = wb.active

    ultima = max(LINHA_FINAL_MODELO, LINHA_INICIAL + len(linhas) - 1)
    # limpa a area de dados e cria linhas formatadas extras se precisar
    for r in range(LINHA_INICIAL, ultima + 1):
        if r > LINHA_FINAL_MODELO:
            copiar_estilo(ws, LINHA_FINAL_MODELO, r)
        for c in COL.values():
            ws.cell(r, c).value = None
    if ultima > LINHA_FINAL_MODELO:   # estende a lista suspensa da coluna MEDICO
        for dv in ws.data_validations.dataValidation:
            if "D5:D59" in str(dv.sqref):
                dv.sqref = openpyxl.worksheet.cell_range.MultiCellRange(f"D{LINHA_INICIAL}:D{ultima}")

    for i, ev in enumerate(linhas):
        r = LINHA_INICIAL + i
        nome_medico = MEDICOS.get(ev["medico_cod"]) or (ev["medico"] or "").strip()
        ws.cell(r, COL["data"]).value = ev["data_evolucao"].date()
        ws.cell(r, COL["data"]).number_format = "dd/mm/yyyy"
        ws.cell(r, COL["paciente"]).value = (ev["paciente"] or "").strip()
        ws.cell(r, COL["paciente"]).number_format = "General"
        ws.cell(r, COL["convenio"]).value = (ev["convenio"] or "").strip()
        ws.cell(r, COL["medico"]).value = nome_medico
        ws.cell(r, COL["qtd"]).value = 1
        # REPASSE (coluna F) fica em branco para lancamento manual

    wb.save(saida)


def mes_anterior():
    hoje = date.today()
    fim = hoje.replace(day=1) - timedelta(days=1)
    return fim.replace(day=1), fim


def main():
    ap = argparse.ArgumentParser(description="Preenche a planilha de visitas com as evolucoes do Smart.")
    ap.add_argument("--inicio", help="data inicial AAAA-MM-DD (padrao: 1o dia do mes anterior)")
    ap.add_argument("--fim", help="data final AAAA-MM-DD, inclusive (padrao: ultimo dia do mes anterior)")
    ap.add_argument("--modelo", default=MODELO_PADRAO, help="caminho do modelo .xlsx")
    ap.add_argument("--saida", help="arquivo de saida (padrao: VISITAS_<inicio>_<fim>.xlsx)")
    a = ap.parse_args()

    ini_pad, fim_pad = mes_anterior()
    inicio = date.fromisoformat(a.inicio) if a.inicio else ini_pad
    fim = date.fromisoformat(a.fim) if a.fim else fim_pad
    if fim < inicio:
        sys.exit("Data final menor que a inicial.")
    if not os.path.exists(a.modelo):
        sys.exit(f"Modelo nao encontrado: {a.modelo}")
    saida = a.saida or f"VISITAS_{inicio:%d-%m-%Y}_a_{fim:%d-%m-%Y}.xlsx"

    print(f"Buscando evolucoes de {inicio:%d/%m/%Y} a {fim:%d/%m/%Y}...")
    linhas = buscar_evolucoes(inicio, fim)
    preencher(a.modelo, saida, linhas)

    print(f"{len(linhas)} evolucao(oes) gravadas em: {saida}")
    resumo = {}
    for ev in linhas:
        resumo[(ev['medico'] or '').strip()] = resumo.get((ev['medico'] or '').strip(), 0) + 1
    for m, q in sorted(resumo.items()):
        print(f"  {m}: {q}")


if __name__ == "__main__":
    main()
