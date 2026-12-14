# -*- coding: utf-8 -*-
"""
ESCALA / ATENDIMENTOS DOS MEDICOS DO PRONTO-SOCORRO (Pixeon Smart)

Pergunta os medicos e o mes, busca no banco e gera um .xlsx com:
  - ESCALAS : NOME | DIA DE ATENDIMENTO | HORA DE ATENDIMENTO | QNT NO DIA,
              um bloco por medico, com QNT ATENDIMENTOS TOTAL no fim de cada um
  - POR DIA : os mesmos plantoes ordenados por dia (quem estava em cada dia)
  - RESUMO  : medico, plantoes e total de atendimentos no mes

Como conta:
  * Atendimento = consulta (classe de consulta) lancada no setor do
    pronto-socorro, sem item cancelado. 1 por OS por medico.
  * Hora = abertura da OS (chegada do paciente).
  * Plantao: atendimentos seguidos do mesmo medico ficam no mesmo plantao
    enquanto o intervalo entre um e outro for menor que INTERVALO_HORAS.
    Assim um plantao noturno (19h as 7h) fica numa linha so, no dia em que
    comecou.

Instalar uma vez:  pip install pyodbc openpyxl
Rodar:             python escala_ps.py
So faz leitura (SELECT) no banco.
"""

import os
import sys
import getpass
import unicodedata
from datetime import datetime, timedelta

# ---------------------------------------------------------------------
# CONEXAO
# A senha NAO fica no arquivo: defina a variavel de ambiente SMART_PASS
# (set SMART_PASS=...) ou o script pergunta na hora.
# ---------------------------------------------------------------------
SERVIDOR = os.getenv("SMART_SERVER", "192.168.1.10")
BANCO    = os.getenv("SMART_DB",     "smart")
USUARIO  = os.getenv("SMART_USER",   "usr_smart")
SENHA    = os.getenv("SMART_PASS")          # None -> pergunta

# ---------------------------------------------------------------------
# LISTA FIXA DE MEDICOS (usada quando voce aperta Enter sem digitar nada)
# Chave = codigo do prestador (psv_cod) OU parte do nome.
# Valor = nome que vai na coluna NOME. None = nome do cadastro.
# Para tirar um medico, apague a linha ou coloque # na frente.
# ---------------------------------------------------------------------
MEDICOS = {
    41348: None,                                   # JULIO CARLOS OLIVEIRA BATISTA JUNIOR
    40323: None,                                   # MATHEUS BARBOSA DE SOUSA
    "ALINE SILVA DOREA": None,
    "ITALLO GUSTAVO LEMOS DE OLIVEIRA": None,
    "GUSTAVO CALAIS FONSECA": None,
    "LORENA CRISTINA SOUZA COITE": None,
    "ADOLFO RODRIGUES DE ARAUJO NETO": None,
    "ROMULO JOSE FALCAO FARIAS": None,
}

SETOR_PS        = "%PRONTO SOCORRO%"   # filtro do nome do setor do PS
INTERVALO_HORAS = 6                    # pausa maior que isso = outro plantao
# onde salvar o .xlsx: mesma pasta do script (troque por r"C:\pasta" se quiser)
PASTA_SAIDA     = os.path.dirname(os.path.abspath(__file__))

MESES = ["JANEIRO", "FEVEREIRO", "MARCO", "ABRIL", "MAIO", "JUNHO", "JULHO",
         "AGOSTO", "SETEMBRO", "OUTUBRO", "NOVEMBRO", "DEZEMBRO"]


# =====================================================================
# BANCO
# =====================================================================
def conectar():
    import pyodbc
    preferidos = ["ODBC Driver 18 for SQL Server", "ODBC Driver 17 for SQL Server",
                  "ODBC Driver 13 for SQL Server", "SQL Server Native Client 11.0",
                  "SQL Server"]
    instalados = pyodbc.drivers()
    driver = next((d for d in preferidos if d in instalados), None)
    if not driver:
        sys.exit("Nenhum driver ODBC do SQL Server instalado. Drivers achados: %s" % instalados)

    senha = SENHA or getpass.getpass("Senha do usuario %s no banco: " % USUARIO)
    conn = pyodbc.connect(
        "DRIVER={%s};SERVER=%s;DATABASE=%s;UID=%s;PWD=%s;"
        "TrustServerCertificate=yes;Encrypt=no" % (driver, SERVIDOR, BANCO, USUARIO, senha),
        timeout=15,
    )
    cur = conn.cursor()
    cur.execute("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED")  # nao trava o sistema
    return conn


def sem_acento(txt):
    txt = unicodedata.normalize("NFKD", str(txt))
    return "".join(c for c in txt if not unicodedata.combining(c)).upper().strip()


def buscar_prestador(conn, termo):
    """Devolve lista de (psv_cod, nome, conselho) para um codigo ou nome."""
    cur = conn.cursor()
    sql = ("SELECT psv_cod, RTRIM(psv_nome), "
           "RTRIM(CONVERT(VARCHAR(20), psv_conselho)) + ' ' + RTRIM(CONVERT(VARCHAR(20), psv_crm)) "
           "FROM psv WHERE ")
    termo = str(termo).strip()
    if termo.isdigit():
        cur.execute(sql + "psv_cod = ?", int(termo))
    else:
        padrao = "%".join(sem_acento(termo).split()) + "%"
        cur.execute(sql + "psv_nome LIKE ? ORDER BY psv_nome", padrao)
    return [(r[0], r[1], (r[2] or "").strip()) for r in cur.fetchall()]


def escolher_medicos(conn, entradas):
    """entradas: lista de (termo, nome_exibicao). Resolve cada termo em 1 medico."""
    escolhidos = []
    for termo, nome_exib in entradas:
        achados = buscar_prestador(conn, termo)
        if not achados:
            print("  [!] Nao achei: %s (pulei)" % termo)
            continue
        if len(achados) == 1:
            esc = achados[0]
        else:
            print("\n  Mais de um cadastro para '%s':" % termo)
            for i, (cod, nome, cons) in enumerate(achados, 1):
                print("    %d) %s  (cod %s, %s)" % (i, nome, cod, cons))
            op = input("  Qual? (numero, Enter = pular): ").strip()
            if not op.isdigit() or not (1 <= int(op) <= len(achados)):
                print("  pulei '%s'" % termo)
                continue
            esc = achados[int(op) - 1]
        cod, nome, cons = esc
        if any(c == cod for c, _ in escolhidos):
            continue
        escolhidos.append((cod, nome_exib or nome))
        print("  ok: %s (cod %s)" % (nome_exib or nome, cod))
    return escolhidos


def buscar_atendimentos(conn, codigos, ini, fim):
    """Um registro por OS x medico: (psv_cod, data_hora)."""
    marcas = ",".join("?" * len(codigos))
    sql = """
        SELECT smm.smm_med, MIN(osm.osm_dthr)
        FROM   osm
               JOIN smm ON smm.smm_osm_serie = osm.osm_serie AND smm.smm_osm = osm.osm_num
               JOIN smk ON smk.smk_tipo = smm.smm_tpcod AND smk.smk_cod = smm.smm_cod
               JOIN ctf ON ctf.ctf_tipo = smk.smk_tipo AND ctf.ctf_cod = smk.smk_ctf
               JOIN str ON str.str_cod  = smm.smm_str
        WHERE  osm.osm_dthr >= ? AND osm.osm_dthr < ?
          AND  smm.smm_med IN (%s)
          AND  str.str_nome LIKE ?
          AND  ctf.ctf_categ = 'C'
          AND  ISNULL(smm.smm_exec, '') <> 'C'
        GROUP  BY smm.smm_med, osm.osm_serie, osm.osm_num
    """ % marcas
    cur = conn.cursor()
    cur.execute(sql, ini, fim, *codigos, SETOR_PS)
    return [(r[0], r[1]) for r in cur.fetchall()]


# =====================================================================
# PLANTOES
# =====================================================================
def montar_plantoes(atendimentos, ini, fim):
    """Agrupa os horarios de cada medico em plantoes.
    Devolve {psv_cod: [(inicio, fim, qtd), ...]} so com plantoes que
    comecam dentro do mes."""
    por_medico = {}
    for cod, dt in atendimentos:
        por_medico.setdefault(cod, []).append(dt)

    pausa = timedelta(hours=INTERVALO_HORAS)
    saida = {}
    for cod, horarios in por_medico.items():
        horarios.sort()
        plantoes = []
        p_ini = p_fim = horarios[0]
        qtd = 1
        for dt in horarios[1:]:
            if dt - p_fim > pausa:
                plantoes.append((p_ini, p_fim, qtd))
                p_ini, qtd = dt, 0
            p_fim = dt
            qtd += 1
        plantoes.append((p_ini, p_fim, qtd))
        saida[cod] = [p for p in plantoes if ini <= p[0] < fim]
    return saida


def texto_hora(p_ini, p_fim):
    txt = "%s às %s" % (p_ini.strftime("%H:%M"), p_fim.strftime("%H:%M"))
    if p_fim.date() > p_ini.date():
        txt += " (dia seguinte)"
    return txt


# =====================================================================
# PLANILHA
# =====================================================================
def gerar_xlsx(medicos, plantoes, ini, caminho):
    from openpyxl import Workbook
    from openpyxl.styles import Font, Alignment, Border, Side, PatternFill

    fino = Side(style="thin", color="BFBFBF")
    borda = Border(left=fino, right=fino, top=fino, bottom=fino)
    negrito = Font(bold=True)
    cinza = PatternFill("solid", fgColor="F2F2F2")
    centro = Alignment(horizontal="center")

    def cabecalho(ws, titulos, larguras):
        ws.append(titulos)
        for i, c in enumerate(ws[1], 1):
            c.font = negrito
            c.fill = cinza
            c.border = borda
            ws.column_dimensions[c.column_letter].width = larguras[i - 1]
        ws.freeze_panes = "A2"

    def linha(ws, valores, bold=False):
        ws.append(valores)
        for c in ws[ws.max_row]:
            c.border = borda
            if bold:
                c.font = negrito
            if c.column > 1:
                c.alignment = centro

    wb = Workbook()

    # ---- ESCALAS (formato da imagem), um bloco por medico -------------
    ws = wb.active
    ws.title = "ESCALAS"
    cabecalho(ws, ["NOME", "DIA DE ATENDIMENTO", "HORA DE ATENDIMENTO", "QNT NO DIA"],
              [42, 22, 30, 14])
    for cod, nome in medicos:
        lista = plantoes.get(cod, [])
        if not lista:
            linha(ws, [nome, "SEM ATENDIMENTO NO MES", "", 0])
        for p_ini, p_fim, qtd in lista:
            linha(ws, [nome, p_ini.strftime("%d/%m/%Y"), texto_hora(p_ini, p_fim), qtd])
        linha(ws, ["", "", "QNT ATENDIMENTOS TOTAL", sum(p[2] for p in lista)], bold=True)
        ws.append([])

    # ---- POR DIA: quem estava em cada dia ------------------------------
    ws2 = wb.create_sheet("POR DIA")
    cabecalho(ws2, ["DIA DE ATENDIMENTO", "NOME", "HORA DE ATENDIMENTO", "QNT NO DIA"],
              [22, 42, 30, 14])
    todos = [(p[0], nome, p) for cod, nome in medicos for p in plantoes.get(cod, [])]
    for _, nome, (p_ini, p_fim, qtd) in sorted(todos, key=lambda x: x[0]):
        linha(ws2, [p_ini.strftime("%d/%m/%Y"), nome, texto_hora(p_ini, p_fim), qtd])

    # ---- RESUMO --------------------------------------------------------
    ws3 = wb.create_sheet("RESUMO")
    cabecalho(ws3, ["NOME", "PLANTOES NO MES", "QNT ATENDIMENTOS TOTAL"], [42, 18, 26])
    total_geral = 0
    for cod, nome in medicos:
        lista = plantoes.get(cod, [])
        tot = sum(p[2] for p in lista)
        total_geral += tot
        linha(ws3, [nome, len(lista), tot])
    linha(ws3, ["TOTAL", "", total_geral], bold=True)

    wb.save(caminho)


# =====================================================================
# PERGUNTAS
# =====================================================================
def perguntar_medicos():
    print("Digite os medicos (nome ou codigo do prestador).")
    print("Pode colar varios separados por virgula, ou um por linha.")
    print("Linha em branco termina. Enter direto = lista fixa do script.\n")
    termos = []
    while True:
        txt = input("Medico: ").strip()
        if not txt:
            break
        termos += [t.strip() for t in txt.split(",") if t.strip()]
    if not termos:
        print("Usando a lista fixa (%d medicos)." % len(MEDICOS))
        return [(str(k), v) for k, v in MEDICOS.items()]
    return [(t, None) for t in termos]


def perguntar_mes():
    hoje = datetime.now()
    while True:
        txt = input("\nMes (ex.: 10/2026 ou 10; Enter = mes atual): ").strip()
        try:
            if not txt:
                mes, ano = hoje.month, hoje.year
            elif "/" in txt:
                m, a = txt.split("/")
                mes, ano = int(m), int(a)
                if ano < 100:
                    ano += 2000
            else:
                mes, ano = int(txt), hoje.year
            if 1 <= mes <= 12:
                ini = datetime(ano, mes, 1)
                fim = datetime(ano + (mes == 12), mes % 12 + 1, 1)
                return ini, fim
        except ValueError:
            pass
        print("Nao entendi. Use mes/ano, ex.: 10/2026")


def main():
    print("=" * 60)
    print(" ATENDIMENTOS DOS MEDICOS DO PRONTO-SOCORRO")
    print("=" * 60)
    entradas = perguntar_medicos()
    ini, fim = perguntar_mes()

    print("\nConectando em %s / %s ..." % (SERVIDOR, BANCO))
    conn = conectar()
    try:
        print("Procurando os medicos:")
        medicos = escolher_medicos(conn, entradas)
        if not medicos:
            sys.exit("Nenhum medico encontrado.")

        # busca com folga de 12h antes/depois para pegar plantao noturno inteiro
        folga = timedelta(hours=12)
        print("Buscando atendimentos no setor %s ..." % SETOR_PS)
        atend = buscar_atendimentos(conn, [c for c, _ in medicos], ini - folga, fim + folga)
        print("  %d atendimentos encontrados." % len(atend))
    finally:
        conn.close()

    plantoes = montar_plantoes(atend, ini, fim)

    nome_mes = "%s_%d" % (MESES[ini.month - 1], ini.year)
    caminho = os.path.abspath(os.path.join(PASTA_SAIDA, "ESCALA_PS_%s.xlsx" % nome_mes))
    gerar_xlsx(medicos, plantoes, ini, caminho)

    print("\nResumo de %s/%d:" % (MESES[ini.month - 1], ini.year))
    for cod, nome in medicos:
        lista = plantoes.get(cod, [])
        print("  %-42s %3d plantoes  %4d atendimentos" % (nome[:42], len(lista), sum(p[2] for p in lista)))
    print("\nPlanilha salva em: %s" % caminho)

    if os.name == "nt":
        try:
            os.startfile(caminho)
        except OSError:
            pass


if __name__ == "__main__":
    import traceback
    try:
        for modulo in ("pyodbc", "openpyxl"):
            try:
                __import__(modulo)
            except ImportError:
                raise SystemExit("Falta instalar o %s. Rode no cmd:  pip install pyodbc openpyxl" % modulo)
        main()
    except KeyboardInterrupt:
        print("\nCancelado.")
    except SystemExit as e:
        if e.code not in (None, 0):
            print("\n[ERRO] %s" % e.code)
    except Exception:
        erro = traceback.format_exc()
        log = os.path.join(PASTA_SAIDA, "erro_escala_ps.txt")
        with open(log, "w", encoding="utf-8") as f:
            f.write(erro)
        print("\n[ERRO] O script parou. Detalhe abaixo (salvo tambem em %s):\n" % log)
        print(erro)
    input("\nEnter para fechar...")
