"""
SMART QIVE - lança no PIXEON SMART (Tesouraria > Lançamentos de Compromissos a Pagar) as NF-e
recebidas pelo hospital que estão no Qive (antiga Arquivei), como compromissos TEMPORÁRIOS:

    Id. (cpg_cpi_cod)        QIVE
    Classificação (CFO)      322 LANÇAMENTOS A IDENTIFICAR
    Forma de pagamento,      as mesmas das compras do cartão do Banco do Brasil
      Pag. e conta           (TRANSFERENCIA / 1 / 107)
    Parcelas e vencimentos   as duplicatas da nota (<cobr><dup> do XML)
    Anexo                    o PDF da nota (DANFE do Qive ou um DANFE simplificado gerado do XML)
    Auditoria (AUD)          no formato da tela, com aud_modulo = 'smart_qive'

CONFIGURAÇÃO (antes de rodar)
    Copie smart_qive.config.example.json para smart_qive.config.json e preencha as chaves do Qive,
    o CNPJ do hospital e o servidor/banco do SQL. Esse arquivo NÃO vai para o git (.gitignore).
    A senha do SQL pode ir na variável de ambiente SMART_SQL_SENHA (ou é pedida na hora).

Tudo num arquivo só. Precisa de Python 3.8+ e:   pip install pyodbc requests
(opcional, para conferir a assinatura do XML:      pip install lxml cryptography)

USO (no Prompt de Comando, na pasta deste arquivo)
    python smart_qive.py --de 01/11/2026 --ate 30/11/2026 --usuario SEU_LOGIN
        baixa as notas do Qive, confere, cadastra os fornecedores que faltam e LANÇA.

    python smart_qive.py --de 01/11/2026 --ate 30/11/2026 --usuario SEU_LOGIN --simular
        faz tudo, mas NÃO grava nada no Smart (só mostra o que faria).

    python smart_qive.py --cancelar --usuario SEU_LOGIN [--de ... --ate ...]
        cancela, do jeito da tela, os compromissos que ESTE script lançou e que ainda não
        foram pagos (são lançamentos temporários).  --simular mostra sem cancelar.

    python smart_qive.py --listar
        mostra os compromissos lançados por este script (qive_lancados.json).

O QUE FICA DE FORA (vai para o relatório com o motivo)
    - NF que já está no Smart (pela chave de acesso, ou fornecedor + número, ou entrada no Estoque).
    - NF do Mercado Livre / paga no cartão / venda por marketplace: vai pelo programa do cartão.
    - NF sem duplicata (sem parcelas no XML), ou duplicatas que não fecham com o valor: CONFERIR.
    - devolução, remessa, bonificação, nota não autorizada, XML alterado, outro destinatário.
    - fornecedor que não dá para cadastrar sozinho (CNPJ inativo na Receita etc.).

SÓ RODA NO BANCO DE TESTE (smart_hml), a não ser que se rode com --liberar-banco NOME.
Arquivos (XMLs baixados, PDFs, relatórios, qive_lancados.json) ficam na pasta qive_dados ao
lado deste script. Cada banco tem o seu registro: qive_lancados.json é o do banco de teste;
outro banco usa qive_lancados_NOME.json (o que foi lançado num banco não vale para o outro).
"""

import argparse
import base64
import calendar
import csv
import getpass
import hashlib
import json
import os
import re
import socket
import sys
import time as relogio
import unicodedata
import xml.etree.ElementTree as ET
from collections import Counter, defaultdict
from datetime import date, datetime, time, timedelta
from decimal import Decimal, ROUND_HALF_UP
from pathlib import Path

VERSAO = "2026.12.05b"

# ======================================================================== CONFIGURAÇÃO
# Pode mudar aqui ou num arquivo smart_qive.config.json ao lado do script (mesmas chaves).
CONFIG = {
    # ---------------- Qive (Arquivei)
    "qive": {
        # NUNCA ponha as chaves aqui: use smart_qive.config.json (fora do git) ou as
        # variáveis de ambiente QIVE_API_ID e QIVE_API_KEY.
        "api_id": "",
        "api_key": "",
        "url": "https://api.arquivei.com.br",            # sandbox: https://sandbox-api.arquivei.com.br
        "dias_antes": 0,          # buscar no Qive também notas que chegaram até N dias ANTES do --de
        "baixar_danfe": True,     # tenta o PDF (DANFE) pelo Qive; se não vier, gera um do XML
        "dias_depois": 10,        # notas emitidas no fim do período chegam no Qive alguns dias depois
        "ler_tudo_se_filtro_falhar": False,   # NUNCA ler o histórico inteiro sem filtro de data
    },
    # ---------------- banco (se "servidor" vazio, usa o Smart.ini do Smart)
    # senha: use a variável de ambiente SMART_SQL_SENHA (ou digite quando o script pedir)
    "sql": {"servidor": "", "banco": "", "usuario": "", "senha": ""},
    "smart_ini": None,
    "banco_permitido": "smart_hml",
    "criptografia": "tentar",          # "tentar", "sim" ou "nao"
    "lock_timeout_ms": 5000,

    # ---------------- o lançamento
    "cnpj_hospital": "",               # CNPJ do destinatário das notas (obrigatório; ponha no config.json)
    # Campos forçados: texto = descrição procurada na tabela (sem acento/maiúscula); número = código
    "cartao_id": "QIVE",               # campo Id. da tela (tabela CPI)
    "forma_pagamento": "TRANSFERENCIA",  # tabela TPG (a mesma das compras do cartão BB)
    "pagamento": "1",                  # campo Pag. (BAN.ban_seq)
    "conta_bancaria": "107",           # cpg_ccr_banco (CCR.ccr_cod)
    "cfo": "322",                      # LANÇAMENTOS A IDENTIFICAR
    "setor": None,                     # None = o mais usado com a CFO 322; senão este código
    "conta": None,                     # conta corrente (CCR); None = a mais usada com a CFO 322
    "setor_padrao": "999",             # quando a CFO 322 não tem histórico
    "conta_padrao": "12",
    "obs_prefixo": "A IDENTIFICAR-COMPRA DE ",
    "modelo": None,                    # compromisso-modelo "SERIE.NUMERO"; None = procura um sozinho
    "competencia": None,               # None = como a tela; "E" = mês da emissão; "R" = do registro
    "pagamento_dia_util": True,        # data de pagamento no fim de semana vai para a segunda
    # notas que NÃO são lançadas por aqui
    "pular_pagas_no_cartao": True,     # detPag tPag 03 (cartão de crédito)
    "pular_marketplace": True,         # NF com intermediador (Mercado Livre, Shopee, Amazon...)
    "pasta_mercado_livre": None,       # pasta SmartCpg do programa do cartão (None = Documentos\SmartCpg)
    "cadastrar_fornecedor": True,      # cadastra na EMP o fornecedor que falta (BrasilAPI/ReceitaWS)

    # ---------------- regras da tela (mesmas do programa do cartão)
    "contadores": {"cpg.cpg_num": "CPG", "mcc.mcc_lote": "MCC", "img.img_cod": ["IMG", 0], "aud": "AUD"},
    "funcao_auditoria": 121,
    "aud_modulo": "smart_qive",
    "acertar_contador": False,
    "amostra_tela": 200,
    "series_historico": 2,
    "tabelas_ligadas_ignorar": {},
    "colunas_regra": {},
    "colunas_regra_se_nao_aprendida": {
        "cpg.cpg_adianta_perc_pg": "nulo", "cpg.cpg_utc": "nulo", "cpg.cpg_ind_verao": "nulo",
        "ipg.ipg_valor_cred_fne": "nulo", "ipg.ipg_ordem_pag": "nulo", "ipg.ipg_origem_ad": "nulo",
        "ipg.ipg_autoriza_baixa_login": "nulo", "cpg.cpg_chave_acesso_nf": "nulo"},
    "anexo_valores": {},
    "emp_colunas_imposto_ignorar": [],
    "mcc_proced": None,
}

PASTA_SCRIPT = Path(__file__).resolve().parent
PASTA = Path(os.environ.get("SMART_QIVE_PASTA") or (PASTA_SCRIPT / "qive_dados"))
BANCO_PADRAO = str(CONFIG["banco_permitido"]).strip().lower()


def _arq_do_banco(nome):
    """Arquivo de controle do banco em uso. O banco de teste usa o nome de sempre; outro banco
    (--liberar-banco) tem o seu arquivo, para os lançamentos de um não valerem no outro."""
    banco = str(CONFIG["banco_permitido"]).strip().lower()
    if banco == BANCO_PADRAO:
        return PASTA / f"{nome}.json"
    return PASTA / f"{nome}_{nome_seguro(banco)}.json"


def arq_registro():
    return _arq_do_banco("qive_lancados")


def arq_emp_criadas():
    return _arq_do_banco("emp_criadas")

NUMERICOS = {"int", "bigint", "smallint", "tinyint", "decimal", "numeric", "money", "smallmoney", "float", "real"}
TEXTOS = {"char", "varchar", "nchar", "nvarchar", "text", "ntext"}
DATAS = {"datetime", "datetime2", "smalldatetime", "date", "datetimeoffset"}
BINARIOS = {"image", "varbinary", "binary"}


def carregar_config():
    arq = PASTA_SCRIPT / "smart_qive.config.json"
    if not arq.exists():
        return
    try:
        dados = json.loads(arq.read_text(encoding="utf-8-sig"))
    except ValueError as e:
        sys.exit(f"{arq} inválido: {e}")
    for k, v in dados.items():
        if k == "banco_permitido":
            sys.exit(f"O banco permitido não pode ser mudado no {arq.name} (use --liberar-banco).")
        if isinstance(v, dict) and isinstance(CONFIG.get(k), dict):
            CONFIG[k].update(v)
        else:
            CONFIG[k] = v


# ======================================================================== erros
class Erro(RuntimeError):
    """Para tudo (ou a nota, se acontecer nela)."""


class Pular(Exception):
    """A nota não deve ser lançada (vai para o relatório com o motivo)."""


class Conferir(Pular):
    """A nota pode ser lançada, mas falta alguém olhar (ex.: sem duplicata)."""


# ======================================================================== utilidades
def D(v):
    return v if isinstance(v, Decimal) else Decimal(str(v))


def dec0(v):
    return Decimal(0) if v is None else D(v)


def arred2(v):
    return D(v).quantize(Decimal("0.01"), rounding=ROUND_HALF_UP)


def digitos(s):
    return re.sub(r"\D", "", "" if s is None else str(s))


def S(v):
    """str(v) sem 'None'."""
    return "" if v is None else str(v)


def T(v):
    return S(v).strip()


def maiusculo_sem_acento(s):
    n = unicodedata.normalize("NFKD", S(s))
    return re.sub(r"\s+", " ", "".join(c for c in n if ord(c) < 128)).strip().upper()


def moeda(v):
    return f"{D(v):,.2f}".replace(",", "X").replace(".", ",").replace("X", ".")


def dia_no_mes(ano, mes, dia):
    return date(ano, mes, min(dia, calendar.monthrange(ano, mes)[1]))


def somar_meses(d, n, dia=None):
    total = d.year * 12 + (d.month - 1) + n
    return dia_no_mes(total // 12, total % 12 + 1, dia or d.day)


def para_data(v):
    """data (sem hora) ou None."""
    if v is None:
        return None
    if isinstance(v, datetime):
        return v.date()
    if isinstance(v, date):
        return v
    s = str(v).strip()
    if not s:
        return None
    for f, n in (("%Y-%m-%d", 10), ("%d/%m/%Y", 10), ("%d/%m/%y", 8), ("%Y/%m/%d", 10)):
        try:
            return datetime.strptime(s[:n], f).date()
        except ValueError:
            pass
    raise ValueError(f"data inválida: '{s}'")


def dma(d):
    return d.strftime("%d/%m/%Y")


def txt(v):
    """Valor normalizado para comparar (126.00 == 126 == '126 ')."""
    if v is None:
        return None
    if isinstance(v, bool):
        return "True" if v else "False"
    if isinstance(v, (int, Decimal, float)):
        d = D(v)
        s = format(d, "f")
        if "." in s:
            s = s.rstrip("0").rstrip(".")
        return s if s not in ("", "-0") else "0"
    if isinstance(v, datetime):
        return v.isoformat()
    if isinstance(v, date):
        return datetime.combine(v, time()).isoformat()
    if isinstance(v, (bytes, bytearray)):
        return "b:" + base64.b64encode(bytes(v)).decode()
    return str(v).strip()


def txt_s(v):
    t = txt(v)
    return "None" if t is None else t


def igual(a, b):
    if a is None or b is None:
        return a is None and b is None
    if isinstance(a, (int, Decimal, float)) and isinstance(b, (int, Decimal, float)) \
            and not isinstance(a, bool) and not isinstance(b, bool):
        return D(a) == D(b)
    if type(a) is not type(b) and not (isinstance(a, str) and isinstance(b, str)):
        if isinstance(a, datetime) and isinstance(b, datetime):
            return a == b
        return False
    return a == b


def mais_comum(valores):
    """(valor, quantidade) mais comum; empate: o que apareceu primeiro."""
    c = Counter(valores)
    if not c:
        raise ValueError("lista vazia")
    melhor = max(c.values())
    for v in valores:
        if c[v] == melhor:
            return v, melhor


def cnpj_valido(c):
    c = digitos(c)
    if len(c) != 14 or len(set(c)) == 1:
        return False

    def dv(b, pesos):
        r = sum(int(x) * p for x, p in zip(b, pesos)) % 11
        return "0" if r < 2 else str(11 - r)
    return c[12] == dv(c[:12], [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]) and \
        c[13] == dv(c[:13], [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2])


def cnpj_formatado(c):
    c = digitos(c)
    return f"{c[:2]}.{c[2:5]}.{c[5:8]}/{c[8:12]}-{c[12:]}" if len(c) == 14 else c


def doc_normal(v):
    """'000007548', '7548 ', 'NF 7548' -> '7548'."""
    d = digitos(v)
    if d:
        return d.lstrip("0") or d
    return T(v).upper()


def nome_seguro(texto):
    return "".join(c if c.isalnum() or c in "-_." else "_" for c in S(texto))


def maquina():
    try:
        return socket.gethostname()
    except OSError:
        return os.environ.get("COMPUTERNAME", "?")


def usuario_so():
    return os.environ.get("USERNAME") or os.environ.get("USER") or "?"


def agora_seg():
    return datetime.now().replace(microsecond=0)


def gravar_json(caminho, dados):
    caminho = Path(caminho)
    caminho.parent.mkdir(parents=True, exist_ok=True)
    tmp = caminho.with_suffix(caminho.suffix + ".tmp")
    tmp.write_text(json.dumps(dados, ensure_ascii=False, indent=2, default=str), encoding="utf-8")
    os.replace(tmp, caminho)


def ler_json(caminho, padrao=None):
    try:
        return json.loads(Path(caminho).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return padrao


# ======================================================================== NF-e (XML)
NFE = "http://www.portalfiscal.inf.br/nfe"
DS = "http://www.w3.org/2000/09/xmldsig#"
NS = {"n": NFE}

# cStat da SEFAZ que significam "uso autorizado"
CSTAT_AUTORIZADA = {"100", "150"}
FINALIDADES = {"1": "normal", "2": "complementar", "3": "de ajuste", "4": "de devolução"}


def _t(elem, caminho):
    if elem is None:
        return ""
    achado = elem.find(caminho, NS)
    return (achado.text or "").strip() if achado is not None else ""


def _n(texto):
    try:
        return float(texto)
    except (TypeError, ValueError):
        return 0.0


def ler_nfe(conteudo):
    """Extrai os dados de uma NF-e. Devolve None se o XML não for NF-e.
    Levanta ET.ParseError se não for XML."""
    raiz = ET.fromstring(conteudo)
    inf = raiz.find(".//n:infNFe", NS)
    if inf is None:
        return None
    ide = inf.find("n:ide", NS)
    emit = inf.find("n:emit", NS)
    dest = inf.find("n:dest", NS)
    tot = inf.find("n:total/n:ICMSTot", NS)
    prot = raiz.find(".//n:protNFe/n:infProt", NS)
    id_inf = (inf.get("Id") or "").strip()
    chave_id = id_inf[3:] if id_inf.upper().startswith("NFE") else id_inf
    chave_prot = _t(prot, "n:chNFe")
    dig = raiz.find(f".//{{{DS}}}Signature/{{{DS}}}SignedInfo/{{{DS}}}Reference/{{{DS}}}DigestValue")

    itens = []
    for det in inf.findall("n:det", NS):
        p = det.find("n:prod", NS)
        itens.append({
            "item": det.get("nItem"),
            "codigo": _t(p, "n:cProd"),
            "ean": _t(p, "n:cEAN"),
            "descricao": _t(p, "n:xProd"),
            "ncm": _t(p, "n:NCM"),
            "cfop": _t(p, "n:CFOP"),
            "unidade": _t(p, "n:uCom"),
            "quantidade": _n(_t(p, "n:qCom")),
            "valor_unitario": _n(_t(p, "n:vUnCom")),
            "desconto": _n(_t(p, "n:vDesc")),
            "frete": _n(_t(p, "n:vFrete")),
            "valor_total": _n(_t(p, "n:vProd")),
        })

    return {
        "chave": chave_prot or chave_id,
        "chave_id": chave_id,
        "numero": _t(ide, "n:nNF"),
        "serie": _t(ide, "n:serie"),
        "modelo": _t(ide, "n:mod"),
        "tipo": _t(ide, "n:tpNF"),                 # 1 = saída (venda), 0 = entrada
        "finalidade": _t(ide, "n:finNFe"),         # 1 normal, 2 compl., 3 ajuste, 4 devolução
        "emissao": (_t(ide, "n:dhEmi") or _t(ide, "n:dEmi"))[:19].replace("T", " "),
        "natureza_operacao": _t(ide, "n:natOp"),
        "emitente": {
            "cnpj": _t(emit, "n:CNPJ") or _t(emit, "n:CPF"),
            "nome": _t(emit, "n:xNome"),
            "ie": _t(emit, "n:IE"),
            "uf": _t(emit, "n:enderEmit/n:UF"),
        },
        "destinatario": {
            "cnpj": _t(dest, "n:CNPJ") or _t(dest, "n:CPF"),
            "nome": _t(dest, "n:xNome"),
        },
        "totais": {
            "produtos": _n(_t(tot, "n:vProd")),
            "frete": _n(_t(tot, "n:vFrete")),
            "desconto": _n(_t(tot, "n:vDesc")),
            "outras": _n(_t(tot, "n:vOutro")),
            "ipi": _n(_t(tot, "n:vIPI")),
            "nota": _n(_t(tot, "n:vNF")),
        },
        "protocolo": {
            "cstat": _t(prot, "n:cStat"),
            "motivo": _t(prot, "n:xMotivo"),
            "numero": _t(prot, "n:nProt"),
            "chave": chave_prot,
            "dig_val": _t(prot, "n:digVal"),
        } if prot is not None else None,
        "digest": (dig.text or "").strip() if dig is not None else "",
        "itens": itens,
        # Qive: parcelas (duplicatas), formas de pagamento e intermediador (marketplace)
        "duplicatas": [{"numero": _t(d, "n:nDup"), "vencimento": _t(d, "n:dVenc"), "valor": _t(d, "n:vDup")}
                       for d in inf.findall("n:cobr/n:dup", NS)],
        "fatura": {"numero": _t(inf, "n:cobr/n:fat/n:nFat"), "original": _t(inf, "n:cobr/n:fat/n:vOrig"),
                   "desconto": _t(inf, "n:cobr/n:fat/n:vDesc"), "liquido": _t(inf, "n:cobr/n:fat/n:vLiq")},
        "pagamentos": [{"tipo": _t(p, "n:tPag"), "valor": _t(p, "n:vPag"), "indicador": _t(p, "n:indPag")}
                       for p in inf.findall("n:pag/n:detPag", NS)],
        "intermediador": {"indicador": _t(ide, "n:indIntermed"), "cnpj": _t(inf, "n:infIntermed/n:CNPJ"),
                          "id": _t(inf, "n:infIntermed/n:idCadIntTran")},
        "info_adicional": _t(inf, "n:infAdic/n:infCpl"),
    }


def cfop_de_venda(cfop):
    """5.1xx / 6.1xx (venda) e 5.4xx / 6.4xx (venda com ST)."""
    c = re.sub(r"\D", "", str(cfop or ""))
    return len(c) == 4 and c[0] in "56" and c[1] in "14"


def problemas_fiscais(nfe):
    """Motivos para a nota NÃO ser lançada como compra. Lista vazia = ok.
    Aceita o dict do ler_nfe (notas antigas sem os campos novos dão aviso de 'campo ausente')."""
    p = []
    mod = str(nfe.get("modelo") or "")
    if mod and mod != "55":
        p.append(f"modelo {mod} (não é NF-e modelo 55)")
    tipo = nfe.get("tipo")
    if tipo is None or tipo == "":
        p.append("XML sem o campo tpNF (não dá para saber se é venda)")
    elif str(tipo) != "1":
        p.append("nota de ENTRADA emitida pelo vendedor (tpNF=0: devolução/retorno), não é compra")
    fin = str(nfe.get("finalidade") or "")
    if not fin:
        p.append("XML sem o campo finNFe")
    elif fin != "1":
        p.append(f"NF-e {FINALIDADES.get(fin, 'finalidade ' + fin)}, não é nota normal de venda")
    prot = nfe.get("protocolo")
    if not prot:
        p.append("XML sem o protocolo de autorização da SEFAZ (protNFe)")
    else:
        if str(prot.get("cstat") or "") not in CSTAT_AUTORIZADA:
            p.append(f"SEFAZ não autorizou: cStat {prot.get('cstat') or '?'} {prot.get('motivo') or ''}".strip())
        if nfe.get("chave_id") and prot.get("chave") and prot["chave"] != nfe["chave_id"]:
            p.append("protocolo da SEFAZ é de outra chave")
        if prot.get("dig_val") and nfe.get("digest") and prot["dig_val"] != nfe["digest"]:
            p.append("XML alterado depois de autorizado (digest diferente do protocolo da SEFAZ)")
    fora = sorted({i.get("cfop") or "?" for i in nfe.get("itens") or [] if not cfop_de_venda(i.get("cfop"))})
    if fora:
        p.append("CFOP que não é de venda (remessa, bonificação, devolução...): " + ", ".join(fora))
    if not nfe.get("itens"):
        p.append("NF-e sem itens")
    return p


# ---------------------------------------------------------------- assinatura digital
_C14N_INCL = {"http://www.w3.org/TR/2001/REC-xml-c14n-20010315": (False, False),
              "http://www.w3.org/TR/2001/REC-xml-c14n-20010315#WithComments": (False, True)}
_C14N_EXCL = {"http://www.w3.org/2001/10/xml-exc-c14n#": (True, False),
              "http://www.w3.org/2001/10/xml-exc-c14n#WithComments": (True, True)}
_HASH = {"http://www.w3.org/2000/09/xmldsig#sha1": "sha1",
         "http://www.w3.org/2001/04/xmlenc#sha256": "sha256",
         "http://www.w3.org/2001/04/xmldsig-more#sha256": "sha256"}
_ASSIN = {"http://www.w3.org/2000/09/xmldsig#rsa-sha1": "sha1",
          "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256": "sha256"}
_ENVELOPED = "http://www.w3.org/2000/09/xmldsig#enveloped-signature"
_OID_CNPJ = "2.16.76.1.3.3"   # ICP-Brasil: CNPJ da pessoa jurídica titular


def _c14n(etree, elem, algoritmo):
    """Forma canônica do elemento. Canonicaliza uma CÓPIA isolada: o lxml, ao
    canonicalizar um elemento dentro do documento, põe xmlns="" nos filhos quando o
    namespace vem do pai - e aí nenhuma nota real conferiria."""
    import copy
    if algoritmo in _C14N_INCL:
        excl, com = _C14N_INCL[algoritmo]
    elif algoritmo in _C14N_EXCL:
        excl, com = _C14N_EXCL[algoritmo]
    else:
        raise ValueError(f"canonicalização não suportada: {algoritmo}")
    return etree.tostring(copy.deepcopy(elem), method="c14n", exclusive=excl, with_comments=com)


def _cnpjs_do_certificado(cert):
    """CNPJs que aparecem no certificado (subject e otherName ICP-Brasil)."""
    from cryptography import x509
    achados = set(re.findall(r"(?<!\d)\d{14}(?!\d)", cert.subject.rfc4514_string()))
    try:
        san = cert.extensions.get_extension_for_class(x509.SubjectAlternativeName).value
        for nome in san:
            if isinstance(nome, x509.OtherName) and nome.type_id.dotted_string == _OID_CNPJ:
                achados.update(re.findall(r"\d{14}", nome.value.decode("latin-1", "ignore")))
    except x509.ExtensionNotFound:
        pass
    return achados


def verificar_assinatura(conteudo, cnpj_emitente=None):
    """(True, "ok") se a assinatura confere; (False, motivo) se não confere;
    (None, motivo) se não deu para conferir (biblioteca ausente, XML sem assinatura)."""
    try:
        from lxml import etree
        from cryptography import x509
        from cryptography.exceptions import InvalidSignature
        from cryptography.hazmat.primitives import hashes
        from cryptography.hazmat.primitives.asymmetric import padding
    except ImportError:
        return None, "assinatura não conferida (pip install lxml cryptography)"
    try:
        parser = etree.XMLParser(resolve_entities=False, no_network=True, huge_tree=False)
        raiz = etree.fromstring(conteudo, parser)
    except etree.XMLSyntaxError as e:
        return False, f"XML inválido: {e}"
    inf = raiz.find(f".//{{{NFE}}}infNFe")
    if inf is None or not inf.get("Id"):
        return False, "XML sem infNFe/Id"
    alvo = "#" + inf.get("Id")
    sig = ref = None
    for s in raiz.iter(f"{{{DS}}}Signature"):
        r = s.find(f"{{{DS}}}SignedInfo/{{{DS}}}Reference")
        if r is not None and r.get("URI") == alvo:
            sig, ref = s, r
            break
    if sig is None:
        return None, "XML sem assinatura digital da nota"
    try:
        si = sig.find(f"{{{DS}}}SignedInfo")
        alg_c14n_si = si.find(f"{{{DS}}}CanonicalizationMethod").get("Algorithm")
        alg_assin = si.find(f"{{{DS}}}SignatureMethod").get("Algorithm")
        alg_digest = ref.find(f"{{{DS}}}DigestMethod").get("Algorithm")
        digest_xml = (ref.findtext(f"{{{DS}}}DigestValue") or "").strip()
        transf = [t.get("Algorithm") for t in ref.findall(f"{{{DS}}}Transforms/{{{DS}}}Transform")]
        if alg_digest not in _HASH or alg_assin not in _ASSIN:
            return False, f"algoritmo de assinatura não suportado ({alg_digest}, {alg_assin})"

        # digest do infNFe (enveloped: tira a própria assinatura se estiver dentro do elemento)
        elem = inf
        if _ENVELOPED in transf and any(s is sig for s in inf.iter(f"{{{DS}}}Signature")):
            import copy
            elem = copy.deepcopy(inf)
            for s in list(elem.iter(f"{{{DS}}}Signature")):
                s.getparent().remove(s)
        alg_c14n_ref = next((t for t in transf if t != _ENVELOPED),
                            "http://www.w3.org/TR/2001/REC-xml-c14n-20010315")
        dados = _c14n(etree, elem, alg_c14n_ref)
        digest = base64.b64encode(hashlib.new(_HASH[alg_digest], dados).digest()).decode()
        if digest != digest_xml:
            return False, "conteúdo da nota alterado depois de assinado (digest não confere)"

        # assinatura do SignedInfo com o certificado que veio no XML
        cert_txt = re.sub(r"\s+", "", sig.findtext(f".//{{{DS}}}X509Certificate") or "")
        if not cert_txt:
            return False, "assinatura sem certificado"
        cert = x509.load_der_x509_certificate(base64.b64decode(cert_txt))
        valor = base64.b64decode(re.sub(r"\s+", "", sig.findtext(f"{{{DS}}}SignatureValue") or ""))
        h = hashes.SHA1() if _ASSIN[alg_assin] == "sha1" else hashes.SHA256()
        try:
            cert.public_key().verify(valor, _c14n(etree, si, alg_c14n_si), padding.PKCS1v15(), h)
        except InvalidSignature:
            return False, "assinatura digital não confere"
        if cnpj_emitente:
            raiz_emit = re.sub(r"\D", "", str(cnpj_emitente))[:8]
            cnpjs = _cnpjs_do_certificado(cert)
            if cnpjs and not any(c[:8] == raiz_emit for c in cnpjs):
                return False, f"certificado é de outro CNPJ ({', '.join(sorted(cnpjs))})"
            if not cnpjs:
                return True, "assinatura confere (CNPJ não encontrado no certificado)"
        return True, "assinatura confere"
    except (AttributeError, ValueError, TypeError) as e:
        return False, f"assinatura ilegível ({type(e).__name__}: {e})"


# ======================================================================== DANFE simplificado (PDF) gerado do XML
# Só quando o Qive não devolve o PDF: um resumo da NF-e autorizada (emitente, destinatário, chave
# com código de barras, protocolo, itens e totais). Não é o DANFE no layout oficial.
_CODE128 = ("11011001100 11001101100 11001100110 10010011000 10010001100 10001001100 10011001000 10011000100 "
            "10001100100 11001001000 11001000100 11000100100 10110011100 10011011100 10011001110 10111001100 "
            "10011101100 10011100110 11001110010 11001011100 11001001110 11011100100 11001110100 11101101110 "
            "11101001100 11100101100 11100100110 11101100100 11100110100 11100110010 11011011000 11011000110 "
            "11000110110 10100011000 10001011000 10001000110 10110001000 10001101000 10001100010 11010001000 "
            "11000101000 11000100010 10110111000 10110001110 10001101110 10111011000 10111000110 10001110110 "
            "11101110110 11010001110 11000101110 11011101000 11011100010 11011101110 11101011000 11101000110 "
            "11100010110 11101101000 11101100010 11100011010 11101111010 11001000010 11110001010 10100110000 "
            "10100001100 10010110000 10010000110 10000101100 10000100110 10110010000 10110000100 10011010000 "
            "10011000010 10000110100 10000110010 11000010010 11001010000 11110111010 11000010100 10001111010 "
            "10100111100 10010111100 10010011110 10111100100 10011110100 10011110010 11110100100 11110010100 "
            "11110010010 11011011110 11011110110 11110110110 10101111000 10100011110 10001011110 10111101000 "
            "10111100010 11110101000 11110100010 10111011110 10111101110 11101011110 11110101110 11010000100 "
            "11010010000 11010011100").split()
_STOP = "1100011101011"


def _pdf_esc(s):
    out = []
    for c in S(s):
        if c in "()\\":
            out.append("\\" + c)
        elif c in "\r\n\t":
            out.append(" ")
        else:
            out.append(c)
    return "".join(out)


def _n2(v):
    s = f"{v:.2f}".rstrip("0").rstrip(".")
    return s or "0"


def _cortar(s, n):
    s = S(s)
    return s[:n]


def _quebrar(s, mx):
    linhas, atual = [], ""
    for w in S(s).split():
        while len(w) > mx:
            if atual:
                linhas.append(atual)
                atual = ""
            linhas.append(w[:mx])
            w = w[mx:]
        if len(atual) + len(w) + 1 > mx:
            linhas.append(atual)
            atual = w
        else:
            atual = w if not atual else atual + " " + w
    if atual:
        linhas.append(atual)
    return linhas or [""]


def _moeda_txt(v):
    try:
        return moeda(Decimal(v))
    except Exception:
        return S(v)


def _qtd_txt(v):
    try:
        d = Decimal(v).quantize(Decimal("0.0001")).normalize()
        return format(d, "f").replace(".", ",")
    except Exception:
        return S(v)


def _data_br(iso):
    if not iso or len(iso) < 10:
        return iso or ""
    d = f"{iso[8:10]}/{iso[5:7]}/{iso[0:4]}"
    return d + " " + iso[11:16] if len(iso) >= 16 else d


def gerar_danfe(xml_bytes):
    raiz = ET.fromstring(xml_bytes)
    inf = raiz.find(".//n:infNFe", NS)
    if inf is None:
        raise ValueError("XML não é NF-e")
    t = _t
    ide, emit, dest = inf.find("n:ide", NS), inf.find("n:emit", NS), inf.find("n:dest", NS)
    tot, prot = inf.find("n:total/n:ICMSTot", NS), raiz.find(".//n:protNFe/n:infProt", NS)
    end = emit.find("n:enderEmit", NS) if emit is not None else None
    end_d = dest.find("n:enderDest", NS) if dest is not None else None
    chave = t(prot, "n:chNFe") or (inf.get("Id") or "").replace("NFe", "")
    chave_fmt = " ".join(chave[i:i + 4] for i in range(0, len(chave), 4))
    emissao = t(ide, "n:dhEmi") or t(ide, "n:dEmi")
    cnpj_e = t(emit, "n:CNPJ") or t(emit, "n:CPF")
    cnpj_d = t(dest, "n:CNPJ") or t(dest, "n:CPF")
    paginas = []
    estado = {"p": None, "y": 0.0}
    X0, W = 28, 539

    def tx(x, y, tam, s, negrito=False):
        estado["p"].append(f"BT /{'F2' if negrito else 'F1'} {_n2(tam)} Tf {_n2(x)} {_n2(y)} Td ({_pdf_esc(s)}) Tj ET\n")

    def caixa(x, y, w, h):
        estado["p"].append(f"{_n2(x)} {_n2(y)} {_n2(w)} {_n2(h)} re S\n")

    def linha(x1, y1, x2, y2):
        estado["p"].append(f"{_n2(x1)} {_n2(y1)} m {_n2(x2)} {_n2(y2)} l S\n")

    def barras(x, y, h, dig, modulo):
        vals = [105] + [int(dig[i:i + 2]) for i in range(0, len(dig) - 1, 2)]
        soma = 105 + sum(i * v for i, v in enumerate(vals) if i > 0)
        vals.append(soma % 103)
        bits = "".join(_CODE128[v] for v in vals) + _STOP
        i = 0
        while i < len(bits):
            if bits[i] == "1":
                j = i
                while j < len(bits) and bits[j] == "1":
                    j += 1
                estado["p"].append(f"{_n2(x + i * modulo)} {_n2(y)} {_n2((j - i) * modulo)} {_n2(h)} re f\n")
                i = j
            else:
                i += 1

    def nova_pagina():
        estado["p"] = ["0.6 w\n"]
        paginas.append(estado["p"])
        caixa(X0, 742, 330, 72)
        tx(X0 + 6, 798, 10, _cortar(t(emit, "n:xNome"), 55), True)
        tx(X0 + 6, 785, 8, _cortar(f"{t(end, 'n:xLgr')}, {t(end, 'n:nro')} {t(end, 'n:xCpl')}", 75))
        tx(X0 + 6, 775, 8, _cortar(f"{t(end, 'n:xBairro')} - {t(end, 'n:xMun')}/{t(end, 'n:UF')} - CEP {t(end, 'n:CEP')}", 75))
        tx(X0 + 6, 765, 8, f"CNPJ {cnpj_formatado(cnpj_e)}   IE {t(emit, 'n:IE')}")
        tx(X0 + 6, 750, 7, "DANFE SIMPLIFICADO - resumo da NF-e gerado do XML (não é o layout oficial)")
        caixa(X0 + 334, 742, W - 334, 72)
        tx(X0 + 342, 798, 12, "DANFE", True)
        tx(X0 + 342, 786, 7, "Documento auxiliar da NF-e")
        tx(X0 + 342, 772, 9, f"Nº {t(ide, 'n:nNF')}   Série {t(ide, 'n:serie')}", True)
        tx(X0 + 342, 760, 8, ("1 - SAÍDA" if t(ide, "n:tpNF") == "1" else "0 - ENTRADA") + f"   Folha {len(paginas)}/{{TOTAL}}")
        tx(X0 + 342, 748, 8, "Emissão " + _data_br(emissao))
        caixa(X0, 690, W, 48)
        barras(X0 + 8, 708, 26, chave if chave.isdigit() and len(chave) % 2 == 0 else "", 0.85)
        tx(X0 + 8, 696, 8, "CHAVE DE ACESSO  " + chave_fmt, True)
        estado["y"] = 686

    nova_pagina()
    y = estado["y"]
    caixa(X0, y - 34, W, 34)
    tx(X0 + 6, y - 11, 7, "NATUREZA DA OPERAÇÃO")
    tx(X0 + 6, y - 22, 9, _cortar(t(ide, "n:natOp"), 60))
    tx(X0 + 300, y - 11, 7, "PROTOCOLO DE AUTORIZAÇÃO DE USO")
    tx(X0 + 300, y - 22, 9, "(sem protocolo no XML)" if prot is None else
       f"{t(prot, 'n:nProt')} - {_data_br(t(prot, 'n:dhRecbto'))} (cStat {t(prot, 'n:cStat')})")
    y -= 38
    caixa(X0, y - 44, W, 44)
    tx(X0 + 6, y - 11, 7, "DESTINATÁRIO")
    tx(X0 + 6, y - 22, 9, _cortar(t(dest, "n:xNome"), 70), True)
    tx(X0 + 6, y - 33, 8, f"CNPJ/CPF {cnpj_formatado(cnpj_d)}   " +
       _cortar(f"{t(end_d, 'n:xLgr')}, {t(end_d, 'n:nro')} - {t(end_d, 'n:xMun')}/{t(end_d, 'n:UF')}", 70))
    y -= 48
    caixa(X0, y - 34, W, 34)
    totais = [("PRODUTOS", "n:vProd"), ("FRETE", "n:vFrete"), ("DESCONTO", "n:vDesc"), ("OUTRAS", "n:vOutro"),
              ("IPI", "n:vIPI"), ("ICMS", "n:vICMS"), ("TOTAL DA NOTA", "n:vNF")]
    colw = W / len(totais)
    for i, (rot, xp) in enumerate(totais):
        tx(X0 + 6 + i * colw, y - 11, 7, rot)
        tx(X0 + 6 + i * colw, y - 25, 9, _moeda_txt(t(tot, xp)), i == len(totais) - 1)
    y -= 42
    dups = inf.findall("n:cobr/n:dup", NS)
    if dups:
        caixa(X0, y - 14 - 10 * ((len(dups) + 3) // 4), W, 14 + 10 * ((len(dups) + 3) // 4))
        tx(X0 + 6, y - 10, 7, "DUPLICATAS", True)
        for k, d in enumerate(dups):
            tx(X0 + 80 + (k % 4) * 115, y - 10 - 10 * (k // 4), 7,
               f"{t(d, 'n:nDup')}  {_data_br(t(d, 'n:dVenc'))}  {_moeda_txt(t(d, 'n:vDup'))}")
        y -= 18 + 10 * ((len(dups) + 3) // 4)
    cx = [X0, X0 + 52, X0 + 280, X0 + 322, X0 + 352, X0 + 378, X0 + 426, X0 + 481]
    cab = ["CÓDIGO", "DESCRIÇÃO", "NCM", "CFOP", "UN", "QTD", "V. UNIT.", "V. TOTAL"]

    def cabecalho(y):
        tx(X0 + 6, y - 9, 8, "DADOS DOS PRODUTOS", True)
        y -= 13
        linha(X0, y, X0 + W, y)
        for i, c in enumerate(cab):
            tx(cx[i] + 3, y - 9, 7, c, True)
        y -= 12
        linha(X0, y, X0 + W, y)
        return y

    y = cabecalho(y)
    for det in inf.findall("n:det", NS):
        pr = det.find("n:prod", NS)
        desc = _quebrar(t(pr, "n:xProd"), 52)
        alt = 10 * len(desc) + 3
        if y - alt < 90:
            nova_pagina()
            y = cabecalho(estado["y"])
        tx(cx[0] + 3, y - 9, 7, _cortar(t(pr, "n:cProd"), 12))
        for k, dl in enumerate(desc):
            tx(cx[1] + 3, y - 9 - 10 * k, 7, dl)
        tx(cx[2] + 3, y - 9, 7, t(pr, "n:NCM"))
        tx(cx[3] + 3, y - 9, 7, t(pr, "n:CFOP"))
        tx(cx[4] + 3, y - 9, 7, _cortar(t(pr, "n:uCom"), 6))
        tx(cx[5] + 3, y - 9, 7, _qtd_txt(t(pr, "n:qCom")))
        tx(cx[6] + 3, y - 9, 7, _moeda_txt(t(pr, "n:vUnCom")))
        tx(cx[7] + 3, y - 9, 7, _moeda_txt(t(pr, "n:vProd")))
        y -= alt
        linha(X0, y, X0 + W, y)
    adic = t(inf, "n:infAdic/n:infCpl")
    if adic:
        ls = _quebrar(adic, 120)[:6]
        if y - 14 - 9 * len(ls) < 60:
            nova_pagina()
            y = estado["y"]
        tx(X0 + 6, y - 14, 7, "INFORMAÇÕES COMPLEMENTARES", True)
        for k, l in enumerate(ls):
            tx(X0 + 6, y - 24 - 9 * k, 7, l)
    for pg in paginas:
        estado["p"] = pg
        tx(X0, 40, 7, "Resumo gerado pelo smart_qive a partir do XML autorizado. Consulte a autenticidade em "
                      "www.nfe.fazenda.gov.br/portal com a chave acima.")
    return _montar_pdf(paginas)


def _montar_pdf(paginas):
    enc = lambda s: s.encode("cp1252", "replace")
    n = len(paginas)
    objs = [enc("<< /Type /Catalog /Pages 2 0 R >>"),
            enc("<< /Type /Pages /Count %d /Kids [%s] >>" % (n, " ".join(f"{5 + 2 * i} 0 R" for i in range(n)))),
            enc("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
            enc("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>")]
    for i, pg in enumerate(paginas):
        conteudo = enc("".join(pg).replace("{TOTAL}", str(n)))
        objs.append(enc(f"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R "
                        f"/F2 4 0 R >> >> /Contents {6 + 2 * i} 0 R >>"))
        objs.append(enc(f"<< /Length {len(conteudo)} >>\nstream\n") + conteudo + enc("\nendstream"))
    out = bytearray(enc("%PDF-1.4\n%âãÏÓ\n"))
    offs = []
    for i, o in enumerate(objs):
        offs.append(len(out))
        out += enc(f"{i + 1} 0 obj\n") + o + enc("\nendobj\n")
    xref = len(out)
    s = f"xref\n0 {len(objs) + 1}\n0000000000 65535 f \n" + "".join(f"{o:010d} 00000 n \n" for o in offs)
    s += f"trailer\n<< /Size {len(objs) + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"
    out += enc(s)
    return bytes(out)


# ======================================================================== Qive (Arquivei) API
class Qive:
    """NF-e recebidas pelo hospital, pela API do Qive: GET /v1/nfe/received (XML em base64,
    paginado por cursor) e GET /v1/nfe/danfe (PDF). Cabeçalhos X-API-ID e X-API-KEY."""

    def __init__(self):
        try:
            import requests
        except ImportError:
            sys.exit("Instale o requests:  pip install requests")
        self.requests = requests
        c = CONFIG["qive"]
        api_id = os.environ.get("QIVE_API_ID") or T(c.get("api_id"))
        api_key = os.environ.get("QIVE_API_KEY") or T(c.get("api_key"))
        if not (api_id and api_key):
            sys.exit("Faltam as chaves do Qive: defina QIVE_API_ID e QIVE_API_KEY, ou ponha \"qive\": "
                     "{\"api_id\": ..., \"api_key\": ...} no smart_qive.config.json.")
        self.base = (os.environ.get("QIVE_URL") or c["url"]).rstrip("/")
        self.cab = {"X-API-ID": api_id, "X-API-KEY": api_key, "Content-Type": "application/json",
                    "Accept": "application/json"}

    def _get(self, caminho_ou_url, params=None, tentativas=5):
        url = caminho_ou_url if caminho_ou_url.startswith("http") else self.base + caminho_ou_url
        for tentativa in range(1, tentativas + 1):
            try:
                r = self.requests.get(url, headers=self.cab, params=params, timeout=60)
            except self.requests.RequestException as e:
                if tentativa < tentativas:
                    print(f"   Qive não respondeu ({e}); tentando de novo...")
                    relogio.sleep(5 * tentativa)
                    continue
                raise Erro(f"Qive não respondeu: {e}")
            if r.status_code in (429, 502, 503, 504) and tentativa < tentativas:
                espera = int(r.headers.get("Retry-After") or 10 * tentativa)
                print(f"   Qive pediu para esperar (HTTP {r.status_code}); aguardando {espera}s...")
                relogio.sleep(espera)
                continue
            if r.status_code in (401, 403):
                raise Erro(f"Qive recusou a chave (HTTP {r.status_code}): confira QIVE_API_ID/QIVE_API_KEY ou o smart_qive.config.json. {r.text[:200]}")
            return r
        raise Erro("Qive: muitas tentativas")

    def recebidas(self, desde, ate):
        """(chave, xml_bytes) das NF-e recebidas que chegaram no Qive de `desde` a `ate`.
        Filtro created_at[from]/created_at[to]; tenta os formatos de data mais comuns e, se o Qive
        recusar todos, PARA mostrando a resposta dele (não lê o histórico inteiro)."""
        formatos = ["%Y-%m-%d", "%Y-%m-%d %H:%M:%S", "%Y-%m-%dT%H:%M:%S", "%Y-%m-%dT%H:%M:%S-03:00"]
        fim = datetime.combine(ate, time(23, 59, 59))
        recusas, r, params = [], None, None
        for fmt in formatos:
            params = {"limit": 50, "created_at[from]": datetime.combine(desde, time()).strftime(fmt),
                      "created_at[to]": fim.strftime(fmt)}
            r = self._get("/v1/nfe/received", params)
            if r.status_code == 200:
                break
            recusas.append(f"{params['created_at[from]']!r} -> HTTP {r.status_code}: {r.text[:200]}")
        else:
            if not CONFIG["qive"].get("ler_tudo_se_filtro_falhar"):
                raise Erro("O Qive recusou o filtro por data em todos os formatos que tentei:\n   "
                           + "\n   ".join(recusas) + "\nMande essa mensagem para ajustar o script. Nada foi lido nem gravado.")
            print("   Qive não aceitou o filtro por data; lendo TODAS as notas recebidas (ler_tudo_se_filtro_falhar)...")
            params = {"limit": 50}
            r = self._get("/v1/nfe/received", params)
        print(f"   filtro aceito: chegada no Qive de {params.get('created_at[from]', '?')} a {params.get('created_at[to]', '?')}")
        pagina, vistos, url = 0, set(), "/v1/nfe/received"
        while True:
            if r.status_code != 200:
                raise Erro(f"Qive /v1/nfe/received respondeu HTTP {r.status_code}: {r.text[:300]}")
            j = r.json()
            dados = j.get("data") or []
            pagina += 1
            for d in dados:
                chave = digitos(d.get("access_key"))
                xml = d.get("xml") or ""
                try:
                    conteudo = base64.b64decode(xml)
                except (ValueError, TypeError):
                    conteudo = b""
                if not conteudo.lstrip().startswith(b"<"):
                    conteudo = xml.encode("utf-8") if isinstance(xml, str) else conteudo
                if chave and chave in vistos:
                    continue
                vistos.add(chave)
                yield chave, conteudo
            prox = ((j.get("page") or {}).get("next") or "")
            if not dados or not prox or prox == url:
                break
            if pagina % 10 == 0:
                print(f"   ... {len(vistos)} notas lidas do Qive")
            if pagina > 400:
                raise Erro("Qive: mais de 20.000 notas no período; diminua o período")
            url = prox
            r = self._get(url)                   # o "next" já vem com o cursor e os filtros

    def danfe(self, chave):
        """PDF da nota pelo Qive, ou None se o Qive não devolver."""
        try:
            r = self._get("/v1/nfe/danfe", {"key": chave}, tentativas=2)   # sem PDF, gera-se um do XML
        except Erro:
            return None
        if r.status_code != 200:
            return None
        try:
            j = r.json()
            b64 = ((j.get("data") or {}).get("encoded_pdf") or (j.get("data") or {}).get("pdf") or "")
            pdf = base64.b64decode(b64) if b64 else b""
        except ValueError:
            pdf = r.content
        return pdf if pdf[:4] == b"%PDF" else None


# ======================================================================== banco de dados
def ler_smart_ini():
    """(arquivo, {CHAVE: valor}) da seção [SMART] do Smart.ini."""
    candidatos = []
    if os.environ.get("SMART_INI"):
        candidatos.append(Path(os.environ["SMART_INI"]))
    if CONFIG.get("smart_ini"):
        candidatos.append(Path(CONFIG["smart_ini"]))
    candidatos += [PASTA_SCRIPT / "Smart.ini", Path(r"C:\Smart\Smart.ini"), Path(r"C:\Smart\Aplic12\Smart.ini")]
    arq = next((c for c in candidatos if c.is_file()), None)
    if not arq:
        sys.exit("Não achei o Smart.ini (procurei em: " + "; ".join(map(str, candidatos)) + ").\n"
                 "Preencha CONFIG['sql'] (servidor, banco, usuario, senha) no começo do script.")
    bruto = arq.read_bytes()
    try:
        texto = bruto.decode("utf-8-sig")
    except UnicodeDecodeError:
        texto = bruto.decode("cp1252", "replace")
    secao, dados = None, {}
    for linha in texto.splitlines():
        l = linha.strip()
        if not l or l.startswith(";"):
            continue
        if l.startswith("[") and "]" in l:
            secao = l[1:l.index("]")].strip().upper()
            continue
        if secao == "SMART" and "=" in l:
            k, v = l.split("=", 1)
            dados.setdefault(k.strip().upper(), v.strip())
    return arq, dados


def _odbc(v):
    v = str(v)
    if re.search(r"[;{}]|^\s|\s$", v):
        return "{" + v.replace("}", "}}") + "}"
    return v


def conectar():
    sql = CONFIG.get("sql") or {}
    if T(sql.get("servidor")) and T(sql.get("usuario")):
        arq, ini = "CONFIG['sql']", {"SERVERNAME": T(sql.get("servidor")), "DATABASE": T(sql.get("banco")),
                                     "LOGID": T(sql.get("usuario")), "LOGPASS": S(sql.get("senha"))}
    else:
        arq, ini = ler_smart_ini()
        if T(sql.get("servidor")):
            ini["SERVERNAME"] = T(sql.get("servidor"))
        if T(sql.get("banco")):
            ini["DATABASE"] = T(sql.get("banco"))
    permitido = str(CONFIG["banco_permitido"]).strip()
    banco = ini.get("DATABASE", "").strip()
    servidor = ini.get("SERVERNAME", "").strip()
    usuario = (ini.get("LOGID") or ini.get("USERID") or "").strip()
    senha = os.environ.get("SMART_SQL_SENHA") or ini.get("LOGPASS", "")
    if banco.lower() != permitido.lower():
        sys.exit(f"{arq} aponta para o banco '{banco or '(vazio)'}'. Este script só roda no banco "
                 f"'{permitido}' (para outro, rode com --liberar-banco {banco}). Nada foi feito.")
    if not (servidor and usuario):
        sys.exit(f"{arq}: faltam o servidor e/ou o usuário do SQL.")
    try:
        import pyodbc
    except ImportError:
        sys.exit("Instale o pyodbc:  pip install pyodbc")
    if not senha:
        senha = getpass.getpass(f"Senha do SQL para {usuario}@{servidor} (não aparece ao digitar): ")
    preferidos = ["ODBC Driver 18 for SQL Server", "ODBC Driver 17 for SQL Server",
                  "ODBC Driver 13 for SQL Server", "SQL Server Native Client 11.0", "SQL Server"]
    driver = next((d for d in preferidos if d in pyodbc.drivers()), None)
    if not driver:
        sys.exit("Nenhum driver ODBC de SQL Server instalado. Instale o 'ODBC Driver 18 for SQL Server'.")
    base = (f"DRIVER={{{driver}}};SERVER={_odbc(servidor)};DATABASE={_odbc(banco)};"
            f"UID={_odbc(usuario)};PWD={_odbc(senha)};APP=smart_qive;")
    modo = str(CONFIG.get("criptografia") or "tentar").lower()
    opcoes = []
    if modo in ("sim", "tentar"):
        opcoes.append(("criptografada", "Encrypt=yes;TrustServerCertificate=yes;"))
    if modo in ("nao", "não", "tentar"):
        opcoes.append(("SEM criptografia", "Encrypt=no;" if ("18" in driver or "17" in driver) else ""))
    con, erro, como = None, None, None
    for como, extra in opcoes:
        try:
            con = pyodbc.connect(base + extra, autocommit=False, timeout=15)
            break
        except pyodbc.Error as e:
            erro = e
    if con is None:
        sys.exit(f"Não conectei em {servidor}/{banco}: {erro}")
    cur = con.cursor()
    cur.execute("SET NOCOUNT ON")
    cur.execute(f"SET LOCK_TIMEOUT {int(CONFIG['lock_timeout_ms'])}")
    real = str(cur.execute("SELECT DB_NAME()").fetchone()[0] or "").strip()
    con.commit()
    if real.lower() != permitido.lower():
        con.close()
        sys.exit(f"Conectei no banco '{real}', não no '{permitido}'. Parei sem fazer nada.")
    print(f"Conectado em {servidor}/{real} ({driver}, conexão {como}) - configuração de {arq}")
    return con


class Smart:
    def __init__(self, con):
        self.con = con
        self.cur = con.cursor()
        self._cols, self._pk, self._idx = {}, {}, {}

    # ---------- consultas
    def linhas(self, sql, *p):
        self.cur.execute(sql, *p)
        while self.cur.description is None:
            if not self.cur.nextset():
                return []
        nomes = [d[0].lower() for d in self.cur.description]
        return [dict(zip(nomes, r)) for r in self.cur.fetchall()]

    def executar(self, sql, *p):
        self.cur.execute(sql, *p)

    def valor(self, sql, *p):
        r = self.linhas(sql, *p)
        return next(iter(r[0].values())) if r else None

    def colunas(self, tabela):
        if tabela not in self._cols:
            self._cols[tabela] = self.linhas("""
                SELECT LOWER(c.name) AS nome, LOWER(t.name) AS tipo, c.max_length AS tam,
                       c.precision AS prec, c.scale AS escala,
                       c.is_identity AS identidade, c.is_computed AS calculada, c.is_nullable AS nulo,
                       CASE WHEN c.default_object_id <> 0 THEN 1 ELSE 0 END AS tem_default
                  FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                 WHERE c.object_id = OBJECT_ID(?) ORDER BY c.column_id""", tabela)
            if not self._cols[tabela]:
                raise Erro(f"Tabela {tabela} não encontrada no banco.")
        return self._cols[tabela]

    def nomes(self, tabela):
        return [c["nome"] for c in self.colunas(tabela)]

    def tem_coluna(self, tabela, coluna):
        return coluna in self.nomes(tabela)

    def coluna(self, tabela, coluna):
        return next((c for c in self.colunas(tabela) if c["nome"] == coluna), None)

    def pk(self, tabela):
        if tabela not in self._pk:
            self._pk[tabela] = [r["nome"] for r in self.linhas("""
                SELECT LOWER(c.name) AS nome
                  FROM sys.indexes i
                  JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                  JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                 WHERE i.object_id = OBJECT_ID(?) AND i.is_primary_key = 1
                 ORDER BY ic.key_ordinal""", tabela)]
        return self._pk[tabela]

    def existe_tabela(self, tabela):
        return self.valor("SELECT OBJECT_ID(?) AS id", tabela) is not None

    def indices(self, tabela):
        if tabela not in self._idx:
            g = defaultdict(list)
            for x in self.linhas("""
                SELECT i.index_id AS idx, LOWER(c.name) AS coluna
                  FROM sys.indexes i
                  JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                  JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                 WHERE i.object_id = OBJECT_ID(?) AND ic.key_ordinal > 0
                 ORDER BY i.index_id, ic.key_ordinal""", tabela):
                g[x["idx"]].append(x["coluna"])
            self._idx[tabela] = list(g.values())
        return self._idx[tabela]

    def busca_barata(self, tabela, filtros, coluna):
        alvo = set(filtros) | {coluna}
        return any(ix and (ix[0] == coluna or set(ix[:len(alvo)]) == alvo) for ix in self.indices(tabela))

    def tabelas_ligadas(self):
        achadas = []
        for r in self.linhas("""
                SELECT LOWER(t.name) AS tabela, LOWER(c.name) AS coluna
                  FROM sys.tables t JOIN sys.columns c ON c.object_id = t.object_id
                 WHERE c.name LIKE '%cpg[_]serie' AND t.name <> 'cpg'"""):
            prefixo = r["coluna"][: -len("cpg_serie")]
            if prefixo + "cpg_num" in self.nomes(r["tabela"]):
                achadas.append((r["tabela"], r["coluna"], prefixo + "cpg_num"))
        return achadas

    # ---------- gravação
    def inserir(self, tabela, linha, retornar=None):
        problemas = validar_linha(self, tabela, linha)
        if problemas:
            raise Erro(f"{tabela}: " + "; ".join(problemas))
        cols = [c for c in self.colunas(tabela) if c["nome"] in linha and not c["identidade"] and not c["calculada"]
                and c["tipo"] not in ("timestamp", "rowversion")]
        valores = []
        for c in cols:
            v = linha[c["nome"]]
            if isinstance(v, str) and limite_col(c):
                if len(v) > limite_col(c):
                    v = v.rstrip()
            elif isinstance(v, bool) and c["tipo"] != "bit":
                v = int(v)
            elif isinstance(v, (bytes, bytearray)):
                v = bytes(v)
            valores.append(v)
        nomes = ", ".join(f"[{c['nome']}]" for c in cols)
        marcas = ", ".join("?" * len(cols))
        if not retornar:
            self.cur.execute(f"INSERT INTO [{tabela}] ({nomes}) VALUES ({marcas})", *valores)
            return None
        r = self.linhas(f"DECLARE @r TABLE (v BIGINT); INSERT INTO [{tabela}] ({nomes}) OUTPUT inserted.[{retornar}] "
                        f"INTO @r VALUES ({marcas}); SELECT v FROM @r;", *valores)
        return int(r[0]["v"])

    def espiar_contador(self, tipo, serie):
        filtro = "cnt_serie IS NULL" if serie is None else "cnt_serie = ?"
        r = self.linhas(f"SELECT cnt_num AS v FROM cnt WHERE cnt_tipo = CAST(? AS VARCHAR(20)) AND {filtro}",
                        tipo, *([] if serie is None else [serie]))
        if len(r) != 1:
            raise Erro(f"Contador CNT {tipo}/{serie}: {len(r)} registro(s) (esperado 1). "
                       "Série nova? Lance um compromisso pela tela nesta série.")
        return int(r[0]["v"] or 0) + 1

    def contador(self, tipo, serie):
        filtro = "cnt_serie IS NULL" if serie is None else "cnt_serie = ?"
        r = self.linhas("DECLARE @r TABLE (v BIGINT); UPDATE cnt SET cnt_num = cnt_num + 1 OUTPUT inserted.cnt_num "
                        f"INTO @r WHERE cnt_tipo = CAST(? AS VARCHAR(20)) AND {filtro}; SELECT v FROM @r;",
                        tipo, *([] if serie is None else [serie]))
        if len(r) != 1:
            raise Erro(f"Contador CNT {tipo}/{serie}: {len(r)} registro(s) (esperado 1). "
                       "Série nova? Lance um compromisso pela tela nesta série.")
        return int(r[0]["v"])

    def acertar_contador(self, tipo, serie, valor):
        filtro = "cnt_serie IS NULL" if serie is None else "cnt_serie = ?"
        self.cur.execute(f"UPDATE cnt SET cnt_num = ? WHERE cnt_tipo = CAST(? AS VARCHAR(20)) AND {filtro}",
                         valor, tipo, *([] if serie is None else [serie]))

    def commit(self):
        self.con.commit()

    def rollback(self):
        try:
            self.con.rollback()
        except Exception:
            pass


def limite_col(c):
    if not c["tam"] or c["tam"] <= 0 or c["tipo"] in ("text", "ntext"):
        return 0
    return c["tam"] // 2 if c["tipo"].startswith("n") else c["tam"]


def col_pular(c):
    return bool(c["identidade"] or c["calculada"] or c["tipo"] in ("timestamp", "rowversion"))


_LIMITES_INT = {"tinyint": (0, 255), "smallint": (-2 ** 15, 2 ** 15 - 1),
                "int": (-2 ** 31, 2 ** 31 - 1), "bigint": (-2 ** 63, 2 ** 63 - 1)}


def validar_linha(smart, tabela, linha):
    """O que o banco recusaria (ou cortaria calado) nesta linha."""
    problemas = []
    for c in smart.colunas(tabela):
        n = c["nome"]
        if col_pular(c):
            continue
        if n not in linha:
            if not c["nulo"] and not c["tem_default"]:
                problemas.append(f"{n} é obrigatória e ficou sem valor")
            continue
        v = linha[n]
        if v is None:
            if not c["nulo"]:
                problemas.append(f"{n} não aceita vazio")
            continue
        if isinstance(v, str) and c["tipo"] in TEXTOS and limite_col(c):
            limite = limite_col(c)             # text/ntext e (max) não têm limite (o "16" do catálogo é do ponteiro)
            if len(v.rstrip()) > limite:
                problemas.append(f"{n} tem {len(v.rstrip())} caracteres, a coluna aceita {limite} ({v[:30]!r}...)")
        elif c["tipo"] in _LIMITES_INT and isinstance(v, (int, Decimal)) and not isinstance(v, bool):
            mn, mx = _LIMITES_INT[c["tipo"]]
            if not (mn <= v <= mx):
                problemas.append(f"{n} = {v} não cabe em {c['tipo']}")
        elif c["tipo"] in ("decimal", "numeric") and isinstance(v, (int, Decimal, float)) and c["prec"]:
            inteiros = int(c["prec"]) - int(c["escala"] or 0)
            if inteiros < 28 and abs(D(v)) >= Decimal(10) ** inteiros:
                problemas.append(f"{n} = {v} não cabe em {c['tipo']}({c['prec']},{c['escala']})")
    return problemas


def regra_contador(chave):
    r = CONFIG["contadores"].get(chave)
    if r is None:
        return None
    return (r[0], r[1]) if isinstance(r, (list, tuple)) else r


def proximo_numero(smart, regra, tabela, coluna, filtros, gravar=True):
    """Próximo número pelo contador CNT (como a tela). gravar=False só espia o contador."""
    if regra is None:
        raise Erro(f"{tabela}.{coluna}: sem regra de numeração em CONFIG['contadores'].")
    if isinstance(regra, str):
        tipo = regra
        serie = next((v for k, v in filtros.items() if "serie" in k), next(iter(filtros.values()), None))
    else:
        tipo, serie = regra
    novo = smart.contador(tipo, serie) if gravar else smart.espiar_contador(tipo, serie)
    if smart.busca_barata(tabela, list(filtros), coluna):
        cols = list(filtros) + [coluna]
        where = " AND ".join(f"[{c}] = ?" for c in cols)
        if smart.valor(f"SELECT COUNT(*) AS qt FROM [{tabela}] WHERE {where}", *filtros.values(), novo):
            if not CONFIG["acertar_contador"]:
                raise Erro(f"Contador CNT {tipo}/{serie} atrasado: o número {novo} já existe em {tabela}. "
                           "Peça ao suporte do Smart para acertar a CNT (ou ligue CONFIG['acertar_contador']).")
            fw = " AND ".join(f"[{c}] = ?" for c in filtros)
            mx = smart.valor(f"SELECT MAX([{coluna}]) AS mx FROM [{tabela}]" + (f" WHERE {fw}" if filtros else ""),
                             *filtros.values())
            novo = int(mx or 0) + 1
            if gravar:
                smart.acertar_contador(tipo, serie, novo)
                print(f"      contador {tipo}/{serie} estava atrasado; acertado para {novo}")
    return novo


def filtro_classificacao(smart, a="m"):
    """Mesmo critério do DataWindow de classificação do compromisso."""
    f = f"{a}.mcc_tipo = 'P'"
    if smart.tem_coluna("mcc", "mcc_ind_cpg_geracao"):
        f += (f" AND ({a}.mcc_ind_cpg_geracao = 'S' OR (ISNULL({a}.mcc_ind_cpg_geracao, 'N') = 'N' "
              f"AND {a}.mcc_cre = 0))")
    return f


def eh_classificacao(l):
    if T(l.get("mcc_tipo")) != "P":
        return False
    ger = T(l.get("mcc_ind_cpg_geracao"))
    return ger == "S" or (ger in ("", "N") and dec0(l.get("mcc_cre")) == 0)


# ======================================================================== regras do Smart
def ler_ini(smart):
    return {(T(x["g"]).upper(), T(x["c"]).upper()): T(x["v"])
            for x in smart.linhas("SELECT ini_ing_cod AS g, ini_cod AS c, ini_valor AS v FROM ini")}


def checar_ini(ini):
    erros = []
    if ini.get(("CADGF", "SEPARA_CAL"), "").upper() == "S":
        erros.append("CADGF/SEPARA_CAL=S: a tela prorroga vencimento em feriado bancário e o script não tem o calendário.")
    if ini.get(("TESOUR", "CPG_CMP_PC"), "").upper() == "S":
        erros.append("TESOUR/CPG_CMP_PC=S: competência por parcela, que o script não trata.")
    return erros


def validar_usuario(smart, login):
    login = T(login).upper()
    if not login:
        raise Erro("Informe --usuario com o login do Smart de quem está lançando.")
    if smart.existe_tabela("usr"):
        r = smart.linhas("SELECT usr_login AS login FROM usr WHERE UPPER(usr_login) = ?", login)
        if not r:
            raise Erro(f"Usuário {login} não existe na tabela USR do Smart.")
        return T(r[0]["login"])
    return login


FIXOS = [("cpg_cpi_cod", "cartao_id", "cpi", "cpi_cod", "cpi_descr"),
         ("cpg_tpg_cod", "forma_pagamento", "tpg", "tpg_cod", "tpg_descr"),
         ("cpg_pagamento", "pagamento", None, None, None),
         ("cpg_ccr_banco", "conta_bancaria", None, None, None)]


def resolver_fixos(smart):
    """Id. (CPI), forma de pagamento (TPG), Pag. e conta: descrição -> código do banco."""
    res = {}
    for campo, chave, tabela, cod, descr in FIXOS:
        v = T(CONFIG.get(chave))
        if not v:
            continue
        if tabela is None or v.isdigit():
            res[campo] = v if (campo == "cpg_ccr_banco" or not v.isdigit()) else int(v)
            continue
        todos = smart.linhas(f"SELECT [{cod}] AS cod, [{descr}] AS descr FROM [{tabela}]")
        procura = maiusculo_sem_acento(v)
        achados = [a for a in todos if maiusculo_sem_acento(a["descr"]) == procura]
        if not achados:
            achados = [a for a in todos if procura in maiusculo_sem_acento(a["descr"])]
        if len(achados) != 1:
            lista = "; ".join(f"{a['cod']}={T(a['descr'])}" for a in achados) or "nenhum"
            raise Erro(f"{campo}: '{v}' em {tabela.upper()} -> {lista}. Ponha o código ou a descrição exata em "
                       f"CONFIG['{chave}'].")
        res[campo] = achados[0]["cod"]
    conferir_fixos(smart, res)
    return res


def conferir_fixos(smart, res):
    """O Pag. (banco, BAN.ban_seq) e a conta bancária (CCR.ccr_cod) têm de existir, como nas listas
    da tela. A conta é gravada como está cadastrada (ex.: '107' -> '00107')."""
    conta = res.get("cpg_ccr_banco")
    if conta is not None and smart.existe_tabela("ccr"):
        c = smart.coluna("ccr", "ccr_cod")
        tam = (limite_col(c) if c else 0) or 5
        achado = None
        for t in dict.fromkeys([str(conta), str(conta).zfill(tam)]):
            r = smart.linhas("SELECT * FROM ccr WHERE ccr_cod = ?", t)
            if r:
                achado = r[0]
                break
        if achado is None:
            raise Erro(f"A conta bancária '{conta}' de CONFIG['conta_bancaria'] não existe na tabela CCR.")
        if T(achado.get("ccr_status") or "A").upper() == "I":
            raise Erro(f"A conta bancária '{conta}' de CONFIG['conta_bancaria'] está inativa.")
        res["cpg_ccr_banco"] = T(achado["ccr_cod"])
    pag = res.get("cpg_pagamento")
    if pag is not None and smart.existe_tabela("ban") and smart.tem_coluna("ban", "ban_seq"):
        if not smart.linhas("SELECT TOP 1 ban_seq AS seq FROM ban WHERE ban_seq = ?", pag):
            raise Erro(f"O Pag. '{pag}' de CONFIG['pagamento'] não existe na tabela BAN (ban_seq).")


def doc_com_zeros(smart, serie_min, excluir):
    """True se a tela completa o número do documento com zeros à esquerda até 15 caracteres
    (configuração da Empresa no CADGF), visto nos compromissos recentes lançados por ela."""
    r = smart.linhas("""
        SELECT TOP 300 cpg_serie AS s, cpg_num AS n, cpg_doc AS doc
          FROM cpg
         WHERE cpg_serie >= ? AND cpg_tipo_compromisso = 'N' AND cpg_nfe_num IS NULL AND cpg_doc IS NOT NULL
         ORDER BY cpg_serie DESC, cpg_num DESC""", serie_min)
    docs = [T(x["doc"]) for x in r if f"{int(x['s'])}.{int(x['n'])}" not in excluir]
    docs = [d for d in docs if d.isdigit()]
    if len(docs) < 10:
        return False
    return sum(1 for d in docs if len(d) == 15 and d.startswith("0")) >= 0.8 * len(docs)


def cfos_permitidas(smart):
    cols = set(smart.nomes("cfo"))
    filtros = ["c.cfo_tipo IN ('D', 'I', 'O')"]
    if "cfo_status" in cols:
        filtros.append("ISNULL(c.cfo_status, 'A') <> 'I'")
    if "cfo_cfo_cod" in cols:
        filtros.append("NOT EXISTS (SELECT 1 FROM cfo f WHERE f.cfo_cfo_cod = c.cfo_cod AND f.cfo_cod <> c.cfo_cod)")
    if smart.existe_tabela("gmm") and smart.tem_coluna("gmm", "gmm_cfo_cod"):
        filtros.append("NOT EXISTS (SELECT 1 FROM gmm g WHERE g.gmm_cfo_cod = c.cfo_cod)")
    cct = "c.cfo_cct_cod" if "cfo_cct_cod" in cols else "NULL"
    r = smart.linhas("SELECT LTRIM(RTRIM(c.cfo_cod)) AS cod, LTRIM(RTRIM(c.cfo_nome)) AS nome, c.cfo_tipo AS tipo, "
                     f"{cct} AS cct FROM cfo c WHERE " + " AND ".join(filtros))
    return {S(x["cod"]): {"nome": maiusculo_sem_acento(x["nome"]), "tipo": T(x["tipo"]), "cct": x["cct"]} for x in r}


def competencia_de(d, formato=None):
    if formato is not None:
        try:
            f = int(formato)
        except (TypeError, ValueError):
            f = 0
        if 0 < f <= 9999:
            return (d.year % 100) * 100 + d.month
    return d.year * 100 + d.month


def regra_competencia(smart, ini, serie_min):
    cfg = CONFIG.get("competencia")
    if cfg in ("E", "R"):
        return cfg, "definida em CONFIG", True
    r = smart.linhas("""
        SELECT TOP 1000 cpg_dt_reg AS reg, cpg_dt_doc_emiss AS emi, cpg_yymm_competencia AS comp
          FROM cpg
         WHERE cpg_serie >= ? AND cpg_tipo_compromisso = 'N' AND cpg_nfe_num IS NULL
           AND cpg_dt_doc_emiss IS NOT NULL AND cpg_yymm_competencia IS NOT NULL
         ORDER BY cpg_serie DESC, cpg_num DESC""", serie_min)
    e = rr = 0
    for x in r:
        reg, emi = para_data(x["reg"]), para_data(x["emi"])
        if not reg or not emi or (reg.year, reg.month) == (emi.year, emi.month):
            continue
        comp = int(x["comp"])
        if comp == competencia_de(emi, comp):
            e += 1
        elif comp == competencia_de(reg, comp):
            rr += 1
    total = e + rr
    tp = ini.get(("TESOUR", "CPG_CMP_TP"), "").upper()
    if total >= 5 and e / total >= 0.8:
        return "E", f"histórico: {e} de {total} com competência = mês da emissão", True
    if total >= 5 and rr / total >= 0.8:
        return "R", f"histórico: {rr} de {total} com competência = mês do registro", True
    if tp == "E":
        return "E", f"INI CPG_CMP_TP=E (histórico inconclusivo: {e} x {rr})", True
    if tp:
        return "E", f"PALPITE: INI CPG_CMP_TP={tp} e histórico inconclusivo ({e} x {rr})", False
    return "R", f"padrão da tela (sem CPG_CMP_TP; histórico {e} emissão x {rr} registro)", rr > 0 and e == 0


class Credores:
    """Cadastro de fornecedores (EMP) lido uma vez, indexado pelo CNPJ."""
    TOKENS_IMPOSTO = {"pis", "cofins", "csl", "csll", "irrf", "inss", "iss", "pcc", "ir", "irpj", "crf"}
    TOKENS_FORA = {"cfo", "cct", "ccr", "cod", "venc", "dia"}

    def __init__(self, smart, serie_min):
        self.smart, self.serie_min = smart, serie_min
        cols = {c["nome"]: c for c in smart.colunas("emp")}
        for obrig in ("emp_cod", "emp_cgc", "emp_raz_soc"):
            if obrig not in cols:
                raise Erro(f"EMP sem a coluna {obrig}.")
        self.col_fne = "emp_fne_cod" if "emp_fne_cod" in cols else None
        self.col_cct = "emp_cct_cod" if "emp_cct_cod" in cols else None
        ignorar = {c.lower() for c in CONFIG.get("emp_colunas_imposto_ignorar") or []}
        self.cols_imposto = []
        for c in smart.colunas("emp"):
            partes = set(c["nome"].split("_"))
            if c["nome"] in ignorar or not partes & self.TOKENS_IMPOSTO or partes & self.TOKENS_FORA:
                continue
            if c["tipo"] in NUMERICOS or (c["tipo"] in ("char", "varchar") and c["tam"] == 1):
                self.cols_imposto.append(c["nome"])
        extras = [x for x in ("emp_nome_fantasia", "emp_status", self.col_fne, self.col_cct) if x and x in cols]
        sel = ", ".join(f"[{n}]" for n in ["emp_cod", "emp_cgc", "emp_raz_soc"] + extras + self.cols_imposto)
        self.por_cnpj = defaultdict(list)
        for x in smart.linhas(f"SELECT {sel} FROM emp WHERE emp_cgc IS NOT NULL"):
            d = digitos(x["emp_cgc"])
            if len(d) >= 11:
                self.por_cnpj[d].append(x)
        self.historico = {}

    def buscar(self, cnpj):
        achados = self.por_cnpj.get(digitos(cnpj)) or []
        if not achados:
            return None
        ativos = [a for a in achados if T(a.get("emp_status") or "A") in ("A", "")]
        if not ativos:
            raise Pular(f"fornecedor {cnpj} está inativo/suspenso no Smart (emp_cod "
                        + ", ".join(str(a["emp_cod"]) for a in achados) + ")")
        if len(ativos) > 1:
            usos = [dec0(self.smart.valor("SELECT COUNT(*) AS qt FROM cpg WHERE cpg_serie >= ? AND cpg_emp_cod = ?",
                                          self.serie_min, a["emp_cod"])) for a in ativos]
            ativos = [a for _, _, a in sorted(zip([-u for u in usos], range(len(ativos)), ativos))]
        e = ativos[0]
        return {"cod": e["emp_cod"], "cods": [x["emp_cod"] for x in achados],
                "razao": maiusculo_sem_acento(e.get("emp_raz_soc") or e.get("emp_nome_fantasia")),
                "fnes": [T(x[self.col_fne]) for x in achados if self.col_fne and S(x.get(self.col_fne))],
                "cct": e.get(self.col_cct) if self.col_cct else None, "linha": e}

    def retencoes(self, cred):
        perc, ind = [], []
        for n in self.cols_imposto:
            v = cred["linha"].get(n)
            if v is None:
                continue
            if isinstance(v, str):
                if v.strip().upper() == "S":
                    ind.append(f"{n}=S")
            elif isinstance(v, (int, Decimal, float)) and D(v) > 0:
                perc.append(f"{n}={v}")
        return perc, ind

    def historico_retencao(self, cods):
        k = ",".join(txt_s(c) for c in cods)
        if k in self.historico:
            return self.historico[k]
        cols = [c for c in ("ipg_iss", "ipg_irrf", "ipg_inss", "ipg_imp_pis", "ipg_imp_cofins", "ipg_imp_cssl")
                if self.smart.tem_coluna("ipg", c)]
        marcas = ",".join("?" * len(cods))
        total = int(self.smart.valor(f"SELECT COUNT(*) AS qt FROM cpg c WHERE c.cpg_emp_cod IN ({marcas}) "
                                     "AND c.cpg_serie >= ?", *cods, self.serie_min) or 0)
        retido = 0
        if cols and total:
            retido = int(self.smart.valor(
                "SELECT COUNT(*) AS qt FROM ipg p JOIN cpg c ON c.cpg_serie = p.ipg_cpg_serie AND c.cpg_num = p.ipg_cpg_num "
                f"WHERE c.cpg_emp_cod IN ({marcas}) AND c.cpg_serie >= ? AND ("
                + " OR ".join(f"ISNULL(p.{c}, 0) > 0" for c in cols) + ")", *cods, self.serie_min) or 0)
        self.historico[k] = (total, retido)
        return total, retido


class BloqueioVencimento:
    """Bloqueio de vencimento (tabela BVC), se existir com 1 ou 2 colunas de data."""

    def __init__(self, smart):
        self.smart, self.ativo, self.descricao = smart, False, "não há tabela BVC"
        if not smart.existe_tabela("bvc"):
            return
        cols = smart.colunas("bvc")
        self.datas = [c["nome"] for c in cols if c["tipo"] in DATAS]
        self.gcc = next((c["nome"] for c in cols if c["nome"].endswith("gcc_cod")), None)
        qt = smart.valor("SELECT COUNT(*) AS qt FROM bvc")
        if not qt:
            self.descricao = "tabela BVC vazia"
            return
        if len(self.datas) not in (1, 2):
            raise Erro(f"Existe bloqueio de vencimento cadastrado (tabela BVC, {qt} linhas) com estrutura desconhecida.")
        self.ativo = True

    def bloqueado(self, d, gcc_valor):
        if not self.ativo:
            return False
        p = [d]
        if len(self.datas) == 1:
            where = f"CAST([{self.datas[0]}] AS DATE) = CAST(? AS DATE)"
        else:
            where = f"CAST(? AS DATE) BETWEEN CAST([{self.datas[0]}] AS DATE) AND CAST([{self.datas[1]}] AS DATE)"
        if self.gcc:
            where += f" AND ([{self.gcc}] IS NULL OR [{self.gcc}] = ?)"
            p.append(gcc_valor)
        return bool(self.smart.valor(f"SELECT COUNT(*) AS qt FROM bvc WHERE {where}", *p))


# ---------------- políticas de coluna (anexo)
_RE_USR = re.compile("usr|login|usuario")
_RE_MAQ = re.compile("maq|host|estac|comput|micro|terminal|wks")


def montar_politicas(cols, amostra, explicitas, nome_tabela, avisos):
    pol = {}
    for c in cols:
        n = c["nome"]
        if col_pular(c):
            continue
        if n in explicitas:
            pol[n] = explicitas[n]
            continue
        vals = [a.get(n) for a in amostra]
        if c["tipo"] in DATAS:
            pol[n] = ("agora",) if any(v is not None for v in vals) else ("fixo", None)
        elif c["tipo"] in TEXTOS and _RE_USR.search(n):
            pol[n] = ("usuario",) if any(v is not None for v in vals) else ("fixo", None)
        elif c["tipo"] in TEXTOS and _RE_MAQ.search(n):
            pol[n] = ("maquina",) if any(v is not None for v in vals) else ("fixo", None)
        elif all(igual(v, vals[0]) for v in vals):
            pol[n] = ("fixo", vals[0] if vals else None)
        elif c["nulo"]:
            pol[n] = ("fixo", None)
            avisos.append(f"{nome_tabela}.{n} muda entre os registros da tela e vai VAZIO")
        else:
            raise Erro(f"{nome_tabela}.{n} muda entre os registros da tela e não aceita nulo; o script não sabe o valor.")
    return pol


def aplicar_politicas(pol, valores, usuario):
    linha = {}
    for n, p in pol.items():
        k = p[0]
        if k == "fixo":
            linha[n] = p[1]
        elif k == "agora":
            linha[n] = agora_seg()
        elif k == "usuario":
            linha[n] = usuario
        elif k == "maquina":
            linha[n] = maquina()
        elif k in valores:
            linha[n] = valores[k]
        else:
            raise Erro(f"política desconhecida {p} para {n}")
    return linha


# ======================================================================== auditoria (AUD) no formato da tela
class Auditoria:
    """AUD como a tela Pixeon (tesour50) grava: uma linha 'I' por INSERT em cpg/ipg (e emp no
    cadastro), aud_serie = ano-1900, aud_num pelo contador CNT AUD, aud_chave '126.9071'/'126.9071.1',
    aud_sqlsyntax 'INSERT INTO cpg ( cols ) VALUES ( vals )', aud_dados cabeçalho + 'Rótulo = valor'.
    Rótulos, ordem e cabeçalhos são aprendidos das auditorias recentes da tela."""
    COLS_PIXEON = ("aud_serie", "aud_num", "aud_pad_num", "aud_tipo", "aud_chave", "aud_sqlsyntax", "aud_dados")
    RE_INS = re.compile(r"^\s*INSERT\s+INTO\s+(\w+)\s*\(\s*(.*?)(\s*\)\s*VALUES|$)", re.I | re.S)
    RE_UPD = re.compile(r"^\s*UPDATE\s+(\w+)\s+SET\s+(.*?)(\s+WHERE\s|$)", re.I | re.S)

    def __init__(self, smart, pad_num, chave_modelo=None):
        self.smart, self.pad_num = smart, pad_num
        self.ativo, self.avisos, self.amostra = False, [], []
        self.contador, self.col_serie_pk, self.descricao = None, None, ""
        self.rotulos = {"cpg.cpg_serie": "Série do compromisso", "cpg.cpg_num": "Número do compromisso",
                        "cpg.cpg_tipo_compromisso": "Tipo de Compromisso", "cpg.cpg_dt_reg": "Data de registro",
                        "cpg.cpg_emp_cod": "Pessoa Jurídica", "cpg.cpg_fis_jur": "Tipo de credor",
                        "cpg.cpg_doc": "Documento", "cpg.cpg_credor": "Nome do credor",
                        "cpg.cpg_tot_parc": "Quantidade de parcelas", "ipg.ipg_parc": "Número da Parcela",
                        "ipg.ipg_dt_vcto": "Data de Vencimento", "ipg.ipg_valor": "Valor da Parcela",
                        "ipg.ipg_dt_pgto": "Data do Pagamento", "ipg.ipg_imp_pis": "PIS",
                        "ipg.ipg_imp_cofins": "COFINS", "ipg.ipg_imp_cssl": "CSLL"}
        self.cabecalhos = {"cpg": "Inclusão: Compromisso a Pagar", "ipg": "Inclusão: Parcela do Compromisso a Pagar"}
        self.ordens = {"ipg": ["ipg_cpg_serie", "ipg_cpg_num", "ipg_parc", "ipg_dt_vcto", "ipg_valor", "ipg_dt_pgto",
                               "ipg_status", "ipg_valor_multa", "ipg_valor_complemento", "ipg_iss", "ipg_irrf",
                               "ipg_inss", "ipg_valor_ad", "ipg_desp_ac", "ipg_imp_pis", "ipg_imp_cofins",
                               "ipg_imp_cssl", "ipg_usr_login"]}
        self.quebra, self.exemplo_tela = "\r\n", None
        self.tabelas_tela = set()
        r = smart.linhas("SELECT * FROM pad WHERE pad_num = ?", pad_num) if smart.existe_tabela("pad") else []
        if not r:
            self.descricao = f"função {pad_num} não está na PAD: a tela não audita"
            return
        if T(r[0].get("pad_audit_incl")).upper() != "S":
            self.descricao = f"PAD {pad_num} com PAD_AUDIT_INCL <> S: a tela não audita inclusão"
            return
        if not smart.existe_tabela("aud"):
            raise Erro(f"A PAD {pad_num} manda auditar a inclusão, mas a tabela AUD não existe.")
        self.cols = smart.colunas("aud")
        nomes = {c["nome"] for c in self.cols}
        if not all(c in nomes for c in self.COLS_PIXEON):
            raise Erro("A AUD deste banco não tem o formato da tela Pixeon (aud_sqlsyntax/aud_dados); o script "
                       "não sabe gravar a auditoria. Colunas: " + ", ".join(sorted(nomes)))
        self.ativo = True
        self.tam = {c["nome"]: (limite_col(c) or 10 ** 9) for c in self.cols if c["tipo"] in TEXTOS}
        tipos = {c["nome"]: c for c in self.cols}
        self.col_serie_pk, self.ordem = "aud_serie", "aud_num"
        self.contador = None if tipos["aud_num"]["identidade"] else "aud_num"
        try:
            self.amostra = self._ler(60, "[aud_tipo] IN ('I', 'A')")
            for a in self.amostra:
                self._aprender(a)
            self.exemplo_tela = next((a for a in self.amostra if T(a.get("aud_tipo")) == "I"
                                      and T(a.get("aud_modulo")).lower() not in (CONFIG["aud_modulo"].lower(), "smart_cpg")), None)
            if "mcc" in self.tabelas_tela:
                self.avisos.append("AUD: a tela também audita a classificação (INSERT INTO mcc); o script só audita "
                                   "o compromisso e as parcelas")
        except Exception as e:                       # noqa: BLE001
            self.smart.rollback()
            self.avisos.append(f"AUD: não consegui ler as auditorias recentes da tela ({e}); uso o formato de 19/11/2026")
        if not self.amostra:
            self.avisos.append(f"AUD: não achei auditorias recentes da função {pad_num}")
        self.descricao = (f"AUD no formato da tela: 1 linha 'I' do compromisso e 1 por parcela, série {datetime.now().year - 1900}, "
                          f"número pelo contador CNT AUD, aud_modulo='{CONFIG['aud_modulo']}'"
                          + (f"; formato conferido com {len(self.amostra)} auditorias recentes" if self.amostra else ""))

    @staticmethod
    def serie_recente(smart):
        for sr in (datetime.now().year - 1900, datetime.now().year):
            if smart.valor("SELECT TOP 1 [aud_num] AS n FROM [aud] WHERE [aud_serie] = ?", sr) is not None:
                return sr
        return smart.valor("SELECT MAX([aud_serie]) AS mx FROM [aud]")

    def _ler(self, n, extra=""):
        """Auditorias mais recentes da função (a AUD é enorme: lê em janelas da série mais nova)."""
        bas = "[aud_pad_num] = ?" + (f" AND {extra}" if extra else "")
        mxs = self.serie_recente(self.smart)
        saida = []
        if mxs is None:
            return saida
        for k in range(3):
            serie = int(mxs) - k
            mxn = self.smart.valor("SELECT MAX([aud_num]) AS mx FROM [aud] WHERE [aud_serie] = ?", serie)
            if mxn is None:
                continue
            falta, janela = n - len(saida), 20000
            while True:
                r = self.smart.linhas(f"SELECT TOP {falta} * FROM [aud] WHERE [aud_serie] = ? AND [aud_num] > ? AND {bas} "
                                      "ORDER BY [aud_num] DESC", serie, int(mxn) - janela, self.pad_num)
                if len(r) >= falta or janela >= int(mxn) or janela >= 5000000:
                    break
                janela = min(janela * 5, 5000000)
            saida += r
            if len(saida) >= n:
                break
        return saida

    def _aprender(self, a):
        sql, dados = S(a.get("aud_sqlsyntax")), S(a.get("aud_dados"))
        if "\r\n" in dados:
            self.quebra = "\r\n"
        elif "\n" in dados:
            self.quebra = "\n"
        linhas = dados.replace("\r\n", "\n").split("\n")
        mi, mu = self.RE_INS.match(sql), self.RE_UPD.match(sql)
        if mi:
            tabela = mi.group(1).lower()
            self.tabelas_tela.add(tabela)
            colunas = [x.strip().lower() for x in mi.group(2).split(",") if x.strip()]
            if mi.group(3) == "" and colunas:
                colunas.pop()                     # cortada no fim
            if linhas and " = " not in linhas[0]:
                self.cabecalhos[tabela] = linhas.pop(0).strip()
            if tabela not in self.ordens or len(colunas) > len(self.ordens[tabela]):
                self.ordens[tabela] = colunas
        elif mu:
            tabela = mu.group(1).lower()
            colunas = [x.split("=")[0].strip().lower() for x in re.split(r",\s*(?=\w+\s*=)", mu.group(2))]
            if mu.group(3) == "" and colunas:
                colunas.pop()
        else:
            return
        for i, col in enumerate(colunas[:len(linhas)]):
            k = linhas[i].find(" = ")
            if k <= 0:
                break
            rot = linhas[i][:k]
            if "." in rot and rot.lower() != f"{tabela}.{col}":
                break
            self.rotulos[f"{tabela}.{col}"] = rot

    @staticmethod
    def sql_valor(v, c):
        if v is None:
            return "NULL"
        if isinstance(v, datetime):
            return "'" + v.strftime("%Y-%m-%d %H:%M:%S.") + f"{v.microsecond // 1000:03d}'"
        if isinstance(v, date):
            return "'" + v.strftime("%Y-%m-%d") + " 00:00:00.000'"
        if isinstance(v, str):
            return "'" + v.replace("'", "''") + "'"
        if isinstance(v, bool):
            return "1" if v else "0"
        if isinstance(v, (Decimal, float)):
            esc = int(c["escala"]) if c and c.get("escala") else 2
            if c and c["tipo"] in ("int", "smallint", "bigint", "tinyint"):
                esc = 0
            return f"{D(v):.{esc}f}"
        return str(v)

    @staticmethod
    def dados_valor(v):
        if v is None:
            return "NULL"
        if isinstance(v, datetime):
            return "'" + v.strftime("%Y-%m-%d %H:%M:%S") + "'"
        if isinstance(v, date):
            return "'" + v.strftime("%Y-%m-%d") + " 00:00:00'"
        if isinstance(v, str):
            return f"'{v}'"
        if isinstance(v, bool):
            return "1" if v else "0"
        if isinstance(v, (Decimal, float)):
            s = format(D(v).quantize(Decimal("0.0000000001")).normalize(), "f")
            return s.replace(".", ",")
        return str(v)

    def _cortar(self, col, texto):
        lim = self.tam.get(col)
        return texto[:lim] if texto is not None and lim and len(texto) > lim else texto

    def montar(self, tipo, chave, sql, dados, usuario, agora):
        aud = {}
        for c in self.cols:
            if col_pular(c):
                continue
            n = c["nome"].lower()
            v = {"aud_serie": agora.year - 1900, "aud_num": None, "aud_pad_num": self.pad_num, "aud_usr_login": usuario,
                 "aud_dthr": agora, "aud_tipo": tipo, "aud_chave": chave, "aud_sqlsyntax": sql, "aud_dados": dados,
                 "aud_modulo": CONFIG["aud_modulo"], "aud_versao": VERSAO, "aud_maquina": maquina(),
                 "aud_user_so": usuario_so()}.get(n, "__resto__")
            if v == "__resto__":
                ex = (self.exemplo_tela or {}).get(c["nome"])
                v = "" if ex == "" else None
                if v is None and not c["nulo"] and c["tipo"] in TEXTOS:
                    v = ""
            if isinstance(v, str):
                v = self._cortar(c["nome"], v)
            aud[c["nome"]] = v
        return aud

    def linhas_insert(self, gravadas, usuario):
        """Linhas de AUD (formato da tela) para as linhas cpg/ipg/emp gravadas."""
        if not self.ativo:
            return []
        saida, agora = [], agora_seg()
        for t, linha in gravadas:
            if t not in ("cpg", "ipg", "emp"):
                continue
            ct = {c["nome"]: c for c in self.smart.colunas(t)}
            nao_nulas = [n for n in ct if n in linha and linha[n] is not None]
            cols = [c for c in self.ordens.get(t, []) if c in nao_nulas]
            cols += [c for c in nao_nulas if c not in cols]
            sql = f"INSERT INTO {t} ( " + ", ".join(cols) + " ) VALUES ( " + \
                  ", ".join(self.sql_valor(linha[c], ct[c]) for c in cols) + " )"
            dl = [self.cabecalhos.get(t, f"Inclusão: {t}")]
            dl += [f"{self.rotulos.get(f'{t}.{c}', f'{t}.{c}')} = {self.dados_valor(linha[c])}" for c in cols]
            if t == "cpg":
                chave = f"{linha['cpg_serie']}.{linha['cpg_num']}"
            elif t == "emp":
                chave = str(linha["emp_cod"])
            else:
                chave = f"{linha['ipg_cpg_serie']}.{linha['ipg_cpg_num']}.{linha['ipg_parc']}"
            saida.append(self.montar("I", chave, sql, self.quebra.join(dl), usuario, agora))
        return saida

    def linha_update(self, tabela, chave, novos, where, usuario, tipo="A"):
        """Linha de AUD de alteração, como a tela: 'UPDATE t SET col = val WHERE ...' + 'Rótulo = valor'."""
        if not self.ativo:
            return None
        ct = {c["nome"]: c for c in self.smart.colunas(tabela)}
        sql = f"UPDATE {tabela} SET " + ", ".join(f"{c} = {self.sql_valor(v, ct.get(c))}" for c, v in novos.items()) + \
              f" WHERE {where}"
        dados = self.quebra.join(f"{self.rotulos.get(f'{tabela}.{c}', f'{tabela}.{c}')} = {self.dados_valor(v)}"
                                 for c, v in novos.items())
        return self.montar(tipo, chave, sql, dados, usuario, agora_seg())

    def numerar_e_guardar(self, aud, gravar, guardar):
        if self.contador:
            aud[self.contador] = proximo_numero(self.smart, regra_contador("aud"), "aud", self.contador,
                                                {"aud_serie": aud["aud_serie"]}, gravar)
        guardar("aud", aud)


# ======================================================================== anexo (IMG + IMG_CPG)
class Anexo:
    """Anexa o PDF ao compromisso como o botão "Arq..." da tela (IMG + IMG_CPG), no mesmo
    formato dos anexos que a tela gravou (aprendido de uma amostra recente)."""

    def __init__(self, smart, ini):
        self.smart, self.avisos = smart, []
        if ini.get(("SMART", "BD_IMG_CAX"), "").strip():
            raise Erro("Os arquivos do Smart ficam em outro banco (INI SMART/BD_IMG_CAX); o script não grava anexo lá.")
        for t in ("img", "img_cpg"):
            if not smart.existe_tabela(t):
                raise Erro(f"Tabela {t.upper()} não existe: não dá para anexar o PDF.")
        ci, cc = smart.colunas("img"), smart.colunas("img_cpg")
        fim = lambda l, f: next((c["nome"] for c in l if c["nome"].endswith(f)), None)  # noqa: E731
        self.ic_img, self.ic_serie, self.ic_num = fim(cc, "img_cod"), fim(cc, "cpg_serie"), fim(cc, "cpg_num")
        if not (self.ic_img and self.ic_serie and self.ic_num) or not any(c["nome"] == "img_cod" for c in ci):
            raise Erro("IMG/IMG_CPG com colunas inesperadas.")
        bins = [c["nome"] for c in ci if c["tipo"] in BINARIOS]
        self.blob = next((n for n in bins if "imag" in n), bins[0] if bins else None)
        nomes = {c["nome"]: c for c in ci}
        self.path_col = "img_path" if "img_path" in nomes else fim(ci, "path")
        self.limite_path = limite_col(nomes[self.path_col]) if self.path_col and limite_col(nomes[self.path_col]) else 255
        self.nome_col = "img_nome" if "img_nome" in nomes else None
        self.ext_col = "img_extensao" if "img_extensao" in nomes else None
        self.dele = "img_del_logica" if "img_del_logica" in nomes else None
        self.cod_identity = bool(nomes["img_cod"]["identidade"])
        amostra_ic = smart.linhas(f"SELECT TOP 30 * FROM [img_cpg] ORDER BY [{self.ic_img}] DESC")
        if not amostra_ic:
            raise Erro("Nenhum compromisso tem anexo neste banco para servir de padrão. Anexe um PDF pela tela e rode de novo.")
        cods = [a[self.ic_img] for a in amostra_ic]
        sel = ", ".join(f"[{c['nome']}]" for c in ci if c["tipo"] not in BINARIOS)
        if self.blob:
            sel += f", DATALENGTH([{self.blob}]) AS _tamanho"
        amostra = smart.linhas(f"SELECT {sel} FROM [img] WHERE [img_cod] IN ({','.join('?' * len(cods))})", *cods)
        if self.dele:
            amostra = [a for a in amostra if T(a.get(self.dele) or "N").upper() != "S"]
        if not amostra:
            raise Erro("Os anexos dos compromissos não estão na tabela IMG deste banco; o script não grava anexo.")
        amostra.sort(key=lambda a: D(a["img_cod"]), reverse=True)
        cax = next((c["nome"] for c in ci if c["nome"].endswith("_cax_id")), None)
        if cax and sum(1 for a in amostra if a.get(cax) is not None) >= 0.5 * len(amostra):
            raise Erro("Os anexos da tela ficam na caixa de arquivos CAX (outro banco); o script não grava anexo lá.")
        self.md5_col = next((c["nome"] for c in ci if c["nome"].endswith("_md5")), None)
        self.md5_maiusculo = False
        if self.md5_col:
            md5s = [T(a.get(self.md5_col)) for a in amostra if T(a.get(self.md5_col))]
            if len(md5s) >= 0.5 * len(amostra) and all(re.fullmatch("[0-9A-Fa-f]{32}", v) for v in md5s):
                self.md5_maiusculo = sum(1 for v in md5s if any(ch.isalpha() for ch in v) and v == v.upper()) > len(md5s) / 2
            else:
                self.md5_col = None
        no_banco = [bool(a.get("_tamanho")) for a in amostra]
        em_pasta = [bool(self.path_col and T(a.get(self.path_col))) for a in amostra]
        if no_banco[0] and sum(no_banco) >= 0.8 * len(amostra):
            self.guarda = "banco"
        else:
            raise Erro("Os anexos da tela ficam numa pasta (não no banco); o script só grava anexo no banco.")
        ns = [S(a.get(self.nome_col)) for a in amostra] if self.nome_col else []
        es = [S(a.get(self.ext_col)) for a in amostra] if self.ext_col else []
        com_ext = sum(1 for n, e in zip(ns, es) if e and n.lower().endswith("." + e.lower()))
        self.nome_com_ext = bool(ns) and com_ext > len(ns) / 2
        self.ext_maiuscula = bool(es) and sum(1 for e in es if any(ch.isalpha() for ch in e) and e == e.upper()) > len(es) / 2
        exp = {"img_cod": ("codigo",) if not self.cod_identity else ("fixo", None)}
        if self.nome_col:
            exp[self.nome_col] = ("nome",)
        if self.ext_col:
            exp[self.ext_col] = ("ext",)
        if self.blob:
            exp[self.blob] = ("conteudo",)
        if self.path_col:
            exp[self.path_col] = ("origem",) if sum(em_pasta) >= 0.5 * len(amostra) else ("fixo", None)
        if self.dele:
            exp[self.dele] = ("fixo", "N")
        if self.md5_col:
            exp[self.md5_col] = ("md5",)
        cols_img = [c for c in ci if not c["identidade"]]
        self._regras_que_variam(cols_img, amostra, exp)
        self.pol_img = montar_politicas(cols_img, amostra, exp, "img", self.avisos)
        self.pol_ic = montar_politicas(cc, amostra_ic, {self.ic_img: ("codigo",), self.ic_serie: ("serie",),
                                                        self.ic_num: ("num",)}, "img_cpg", self.avisos)
        self.descricao = f"anexos guardados no banco ({self.blob}); img_cod {'IDENTITY' if self.cod_identity else 'por contador'}"

    def _regras_que_variam(self, cols, amostra, exp):
        for c in cols:
            n = c["nome"]
            if n in exp or c["calculada"] or c["tipo"] in BINARIOS or c["tipo"] in DATAS or c["tipo"] in ("timestamp", "rowversion"):
                continue
            if n in (CONFIG.get("anexo_valores") or {}):
                exp[n] = ("fixo", CONFIG["anexo_valores"][n])
                continue
            if n.endswith("_gr_ses_id"):
                exp[n] = ("fixo", None)
                continue
            vals = [a.get(n) for a in amostra]
            if all(igual(v, vals[0]) for v in vals):
                continue
            if c["tipo"] in NUMERICOS and self.blob:
                iguais = sum(1 for v, a in zip(vals, amostra) if v is not None and a.get("_tamanho") is not None
                             and int(v) == int(a["_tamanho"]))
                if iguais >= 0.8 * len(vals):
                    exp[n] = ("tamanho",)
                    continue
            if c["tipo"] in TEXTOS and self.nome_col:
                iguais = sum(1 for v, a in zip(vals, amostra) if T(v) and T(v) == T(a.get(self.nome_col)))
                if iguais >= 0.8 * len(vals):
                    exp[n] = ("nome",)
                    continue
            if _RE_USR.search(n) or _RE_MAQ.search(n):
                continue
            nn = [v for v in vals if v is not None]
            if nn:
                k, q = mais_comum([txt_s(v) for v in nn])
                if q >= 0.6 * len(vals):
                    exp[n] = ("fixo", next(v for v in nn if txt_s(v) == k))
                    self.avisos.append(f"img.{n} varia entre os anexos da tela; usado o mais comum ({k!r})")

    def preparar(self, nome_arquivo, conteudo, usuario, gravar, origem=None):
        """Grava o arquivo (IMG). Devolve (linha da IMG, img_cod). É feito ANTES de pegar o número do
        compromisso, para o envio do PDF não segurar o contador que a tela também usa."""
        stem, ext = os.path.splitext(nome_arquivo)
        ext = (ext.lstrip(".") or "pdf")
        ext = ext.upper() if self.ext_maiuscula else ext.lower()
        codigo = None
        if not self.cod_identity:
            codigo = proximo_numero(self.smart, regra_contador("img.img_cod"), "img", "img_cod", {}, gravar)
        md5 = hashlib.md5(conteudo).hexdigest()
        origem = origem if not origem or len(origem) <= self.limite_path else origem[-self.limite_path:]
        valores = {"codigo": codigo, "nome": nome_arquivo if self.nome_com_ext else stem, "ext": ext,
                   "conteudo": conteudo, "tamanho": len(conteudo), "md5": md5.upper() if self.md5_maiusculo else md5,
                   "origem": origem}
        img = aplicar_politicas(self.pol_img, valores, usuario)
        if not gravar:
            img["img_cod"] = codigo or 0
            return img, img["img_cod"]
        if self.cod_identity:
            img.pop("img_cod", None)
            codigo = self.smart.inserir("img", img, "img_cod")
        else:
            self.smart.inserir("img", img)
        return dict(img, img_cod=codigo), codigo

    def ligar(self, codigo, serie, num, usuario, gravar):
        """Liga o arquivo ao compromisso (IMG_CPG). Devolve a linha."""
        ic = aplicar_politicas(self.pol_ic, {"codigo": codigo, "serie": serie, "num": num}, usuario)
        if gravar:
            self.smart.inserir("img_cpg", ic)
        return ic


# ======================================================================== compromisso-modelo
def str_or(v):
    """str(v or '') do Python."""
    if v is None or v == "" or v is False:
        return ""
    if isinstance(v, (int, Decimal, float)) and not isinstance(v, bool) and D(v) == 0:
        return ""
    return str(v)


class Modelo:
    """Compromisso lançado pela tela que serve de padrão (Duplicata - NF, só registrado)."""

    def __init__(self, smart, serie_num):
        try:
            serie, num = (int(x) for x in str(serie_num).split("."))
        except ValueError:
            raise Erro(f"Modelo '{serie_num}' inválido (use SERIE.NUMERO, ex.: 126.1234).")
        r = smart.linhas("SELECT * FROM cpg WHERE cpg_serie = ? AND cpg_num = ?", serie, num)
        if not r:
            raise Erro(f"Compromisso modelo {serie_num} não existe.")
        self.cpg, self.serie, self.num, self.chave = r[0], serie, num, f"{serie}.{num}"
        self.avisos, self.filhos, self.outras = [], {}, {}
        if T(self.cpg.get("cpg_tipo_compromisso")) != "N":
            raise Erro("o modelo não é do tipo Duplicata - Nota Fiscal.")
        if self.cpg.get("cpg_nfe_num") is not None or T(self.cpg.get("cpg_nfe_fne_cod")):
            raise Erro(f"o modelo {self.chave} veio do Estoque, não da tela de Tesouraria.")
        for tabela, cs, cn in smart.tabelas_ligadas():
            if tabela == "img_cpg":
                continue
            if tabela in ("ipg", "mcc"):
                l = smart.linhas(f"SELECT * FROM [{tabela}] WHERE [{cs}] = ? AND [{cn}] = ?", serie, num)
                if l:
                    self.filhos[tabela] = l
            elif smart.busca_barata(tabela, [cs], cn) or smart.busca_barata(tabela, [], cs):
                qt = smart.valor(f"SELECT COUNT(*) AS qt FROM [{tabela}] WHERE [{cs}] = ? AND [{cn}] = ?", serie, num)
                if qt:
                    self.outras[tabela] = qt
            elif tabela not in CONFIG["tabelas_ligadas_ignorar"]:
                if smart.valor(f"SELECT TOP 1 1 AS achou FROM [{tabela}] WHERE [{cs}] = ? AND [{cn}] = ?", serie, num):
                    self.outras[tabela] = "1 ou mais"
        if "ipg" not in self.filhos:
            raise Erro("O modelo não tem parcela (ipg).")
        if any(T(l.get("ipg_status")) == "P" or l.get("ipg_bcp_num") is not None for l in self.filhos["ipg"]):
            raise Erro("o modelo já foi pago/baixado; use um compromisso só registrado, sem baixa.")
        if any(T(l.get("ipg_status")) == "C" for l in self.filhos["ipg"]):
            raise Erro("o modelo está cancelado.")
        mcc = [l for l in self.filhos.get("mcc", []) if eh_classificacao(l)]
        if not mcc:
            raise Erro("O modelo não tem classificação (mcc).")
        self.filhos["mcc"] = mcc
        self._unificar_mcc()
        self.ipg_molde = sorted(self.filhos["ipg"], key=lambda x: D(x["ipg_parc"]))[0]
        self.valor = D(self.ipg_molde["ipg_valor"])
        self.venc = para_data(self.ipg_molde["ipg_dt_vcto"])
        self.reg = para_data(self.cpg["cpg_dt_reg"])
        self.emissao = para_data(self.cpg.get("cpg_dt_doc_emiss"))
        datas = [d for d in (self.reg, self.emissao, self.venc) if d]
        if len(set(datas)) != len(datas):
            raise Erro("No modelo, registro/emissão/vencimento caem no mesmo dia; use outro compromisso como modelo.")
        self.serie_por_ano = self.serie == self.reg.year - 1900
        self.mcc_molde = self.filhos["mcc"][0]
        self.cfo = T(self.mcc_molde.get("mcc_cfo_cod"))
        self.regra_dt_contab = self._relacao(self.cpg.get("cpg_dt_contab"))
        if self.regra_dt_contab == "outro":
            self.regra_dt_contab = "emissao"
        self.regra_dt_pgto = self._relacao(self.ipg_molde.get("ipg_dt_pgto"))
        if self.regra_dt_pgto == "outro":
            self.regra_dt_pgto = "vencimento"
        self.regra_mcc_dt = self._relacao(self.mcc_molde.get("mcc_dt"))
        if self.regra_mcc_dt == "outro":
            self.regra_mcc_dt = "registro"
        cct_m = self.mcc_molde.get("mcc_cct_cod")
        cfo_cct = smart.valor("SELECT cfo_cct_cod AS c FROM cfo WHERE cfo_cod = ?", self.cfo) \
            if smart.tem_coluna("cfo", "cfo_cct_cod") else None
        if cct_m is None:
            self.regra_cct = ("nulo",)
        elif cfo_cct is not None and D(cct_m) == D(cfo_cct):
            self.regra_cct = ("cfo",)
        else:
            self.regra_cct = ("fixo", cct_m)
        pas, emp_cct = self.cpg.get("cpg_cct_cod_passivo"), None
        if smart.tem_coluna("emp", "emp_cct_cod") and str_or(self.cpg.get("cpg_emp_cod")):
            emp_cct = smart.valor("SELECT emp_cct_cod AS c FROM emp WHERE emp_cod = ?", self.cpg["cpg_emp_cod"])
        if pas is None:
            self.regra_passivo = ("nulo",)
        elif emp_cct is not None and D(pas) == D(emp_cct):
            self.regra_passivo = ("fornecedor",)
        else:
            self.regra_passivo = ("fixo", pas)
            self.avisos.append(f"cpg_cct_cod_passivo fixo do modelo ({pas}) usado em todos")
        doc_m, mdoc = doc_normal(self.cpg.get("cpg_doc")), self.mcc_molde.get("mcc_doc")
        if mdoc is None:
            self.regra_mcc_doc = "nulo"
        elif doc_normal(mdoc) == doc_m:
            self.regra_mcc_doc = "doc"
        elif f"{serie}.{num}" in str(mdoc):
            self.regra_mcc_doc = "chave"
        else:
            self.regra_mcc_doc = "trocador"
        self.mcc_serie_e_serie = self.mcc_molde.get("mcc_serie") is not None and int(self.mcc_molde["mcc_serie"]) == serie

    def _relacao(self, v):
        d = para_data(v)
        if d is None:
            return "nulo"
        if d == self.reg:
            return "registro"
        if self.emissao and d == self.emissao:
            return "emissao"
        if d == self.venc:
            return "vencimento"
        return "outro"

    def _unificar_mcc(self):
        f = self.filhos["mcc"]
        parc = lambda l: D(1) if not l.get("mcc_ipg_parc") else D(l["mcc_ipg_parc"])  # noqa: E731
        parcelas = sorted({parc(l) for l in f})
        self.lote_por_parcela = False
        if len(parcelas) >= 2 and all("mcc_lote" in l for l in f):
            self.lote_por_parcela = len({txt_s(l.get("mcc_lote")) for l in f}) > 1
        da_p1 = [l for l in f if parc(l) == parcelas[0]]
        chave = lambda l: tuple(str_or(l.get(c)).strip() for c in  # noqa: E731
                                ("mcc_cfo_cod", "mcc_str_cod", "mcc_ccr", "mcc_cct_cod", "mcc_gcc_cod_ger"))
        if len({chave(l) for l in da_p1}) > 1:
            raise Erro("o modelo tem rateio em classificações diferentes; escolha um com classificação única.")
        self.mcc_percentual = sum(dec0(l.get("mcc_cre")) for l in da_p1)
        self.filhos["mcc"] = [da_p1[0]]


def carregar_modelo(smart, serie_min, cpi, cfo):
    """Modelo: o de CONFIG['modelo']; senão o mais recente parecido, nesta ordem: mesmo Id (QIVE) e
    mesma CFO (322) > mesmo Id > mesma CFO > compra do cartão BB > qualquer Duplicata-NF da Tesouraria.
    O Id., a forma de pagamento, o Pag. e a CFO vêm da configuração de qualquer jeito."""
    if CONFIG.get("modelo"):
        return Modelo(smart, CONFIG["modelo"])
    sql_cpi = "NULL" if cpi is None else (f"'{cpi}'" if isinstance(cpi, str) else str(int(cpi)))
    base = f"""
        SELECT TOP (80) c.cpg_serie, c.cpg_num, c.cpg_dt_reg, c.cpg_doc, c.cpg_credor,
               c.cpg_cpi_cod, {{descr}} AS cpi_descr, m.mcc_cfo_cod, m.mcc_str_cod, m.mcc_ccr
          FROM cpg c {{join}}
          JOIN mcc m ON m.mcc_cpg_serie = c.cpg_serie AND m.mcc_cpg_num = c.cpg_num AND m.mcc_ipg_parc = 1
         WHERE c.cpg_serie >= ? AND c.cpg_tipo_compromisso = 'N' AND c.cpg_emp_cod > 0 AND c.cpg_nfe_num IS NULL
           AND NOT EXISTS (SELECT 1 FROM ipg p WHERE p.ipg_cpg_serie = c.cpg_serie AND p.ipg_cpg_num = c.cpg_num
                              AND (p.ipg_status IN ('P', 'C') OR p.ipg_bcp_num IS NOT NULL))
         ORDER BY CASE WHEN c.cpg_cpi_cod = {sql_cpi} AND LTRIM(RTRIM(m.mcc_cfo_cod)) = '{cfo}' THEN 0
                       WHEN c.cpg_cpi_cod = {sql_cpi} THEN 1
                       WHEN LTRIM(RTRIM(m.mcc_cfo_cod)) = '{cfo}' THEN 2 ELSE 3 END,
                  c.cpg_serie DESC, c.cpg_num DESC"""
    try:
        cands = smart.linhas(base.replace("{descr}", "i.cpi_descr").replace("{join}", "LEFT JOIN cpi i ON i.cpi_cod = c.cpg_cpi_cod"),
                             serie_min)
    except Exception:                               # noqa: BLE001
        smart.rollback()
        cands = smart.linhas(base.replace("{descr}", "c.cpg_cpi_cod").replace("{join}", ""), serie_min)
    # entre os que não são QIVE nem 322, prefere a compra do cartão BB (mesmo padrão de pagamento)
    def ordem(c):
        mesmo_id = cpi is not None and txt_s(c["cpg_cpi_cod"]) == txt_s(cpi)
        mesma_cfo = T(c["mcc_cfo_cod"]) == cfo
        cartao = "CARTAO" in maiusculo_sem_acento(c.get("cpi_descr"))
        return (0 if mesmo_id and mesma_cfo else 1 if mesmo_id else 2 if mesma_cfo else 3 if cartao else 4)
    vistos = set()
    for c in sorted(cands, key=ordem):
        ch = f"{c['cpg_serie']}.{c['cpg_num']}"
        if ch in vistos:
            continue
        vistos.add(ch)
        try:
            m = Modelo(smart, ch)
        except Erro as e:
            print(f"   modelo {ch} não serve: {e}")
            continue
        print(f"   Modelo: {m.chave} - {T(c['cpg_credor'])} doc {T(c['cpg_doc'])} (Id {T(c.get('cpi_descr'))}, CFO {T(c['mcc_cfo_cod'])})")
        return m
    raise Erro("Não achei nenhum compromisso Duplicata-NF lançado pela tela (só registrado) para servir de modelo. "
               "Lance um pela tela e rode de novo, ou ponha CONFIG['modelo'] = 'SERIE.NUMERO'.")


# ======================================================================== contexto (lido uma vez por execução)
class Contexto:
    def __init__(self, smart, usuario, registro, gravar):
        self.smart, self.gravando = smart, gravar
        self.usuario = validar_usuario(smart, usuario)
        self.ini = ler_ini(smart)
        erros = checar_ini(self.ini)
        if erros:
            raise Erro("\n".join(erros))
        self.serie_min = datetime.now().year - 1900 - int(CONFIG["series_historico"])
        self.fixos = resolver_fixos(smart)
        self.cfo = T(CONFIG["cfo"])
        self.modelo = carregar_modelo(smart, self.serie_min, self.fixos.get("cpg_cpi_cod"), self.cfo)
        if not self.modelo.serie_por_ano:
            self.serie_min = self.modelo.serie - int(CONFIG["series_historico"])
        ligadas = {k: v for k, v in self.modelo.outras.items() if k not in CONFIG["tabelas_ligadas_ignorar"]}
        if ligadas:
            raise Erro(f"O compromisso-modelo {self.modelo.chave} também tem linhas em: "
                       + ", ".join(f"{k} ({v})" for k, v in ligadas.items())
                       + ". O script não grava essas tabelas. Escolha outro modelo (CONFIG['modelo']) ou, se puder ignorar, "
                         "ponha a tabela em CONFIG['tabelas_ligadas_ignorar'].")
        self.cfos = cfos_permitidas(smart)
        if self.cfo not in self.cfos:
            info = smart.linhas("SELECT LTRIM(RTRIM(cfo_nome)) AS nome, cfo_tipo AS tipo, "
                                + ("cfo_cct_cod" if smart.tem_coluna("cfo", "cfo_cct_cod") else "NULL")
                                + " AS cct FROM cfo WHERE LTRIM(RTRIM(cfo_cod)) = ?", self.cfo)
            if not info:
                raise Erro(f"A classe (CFO) {self.cfo} de CONFIG['cfo'] não existe no banco.")
            raise Erro(f"A classe {self.cfo} {T(info[0]['nome'])} não pode ser usada em compromisso pela tela "
                       "(inativa, superior de outras ou de consumo de material).")
        if self.modelo.cfo not in self.cfos:
            info = smart.linhas("SELECT LTRIM(RTRIM(cfo_nome)) AS nome, cfo_tipo AS tipo FROM cfo WHERE cfo_cod = ?", self.modelo.cfo)
            if info:
                self.cfos[self.modelo.cfo] = {"nome": maiusculo_sem_acento(info[0]["nome"]), "tipo": T(info[0]["tipo"]), "cct": None}
        self.competencia, self.competencia_origem, self.competencia_ok = regra_competencia(smart, self.ini, self.serie_min)
        self.credores = Credores(smart, self.serie_min)
        self._proced()
        self.padrao = Padrao(smart, self.modelo, self.serie_min, feitos_pelo_script(registro))
        faltando = []
        for tabela in ("cpg", "ipg", "mcc"):
            faltando += self.padrao.faltando(tabela, chaves_explicitas(self, tabela))
        if faltando:
            raise Erro("Colunas que a tela preenche de um jeito que o script não consegue explicar (olhando "
                       f"{self.padrao.tamanho} compromissos lançados pela tela):\n"
                       + "\n".join(f"   {k}: {v}" for k, v in faltando)
                       + "\nDiga a regra em CONFIG['colunas_regra'], ex.: "
                       + json.dumps({k: "modelo" for k, _ in faltando}) + " ('modelo' = copia do modelo; 'nulo' = vazio).")
        self.auditoria = Auditoria(smart, int(CONFIG["funcao_auditoria"]), self.modelo.chave)
        if self.auditoria.contador and regra_contador("aud") is None:
            raise Erro("AUD.aud_num não é IDENTITY: defina CONFIG['contadores']['aud'].")
        self.anexo = Anexo(smart, self.ini)
        if not self.anexo.cod_identity and regra_contador("img.img_cod") is None:
            raise Erro("IMG.img_cod não é IDENTITY: defina CONFIG['contadores']['img.img_cod'].")
        self.bloqueio = BloqueioVencimento(smart)
        self.tem_nfe = smart.existe_tabela("nfe") and smart.tem_coluna("nfe", "nfe_fne_cod") and smart.tem_coluna("nfe", "nfe_num")
        self.nfe_valor = self.tem_nfe and smart.tem_coluna("nfe", "nfe_vlr_total")
        self.mcc_obs_fornecedor = self.ini.get(("TESOUR", "MCC_OBS_DF"), "").upper() != "N"
        self.limite_orcamento = self.ini.get(("TESOUR", "T_LIM_ORC"), "").upper() == "S"
        self.duplicados = Duplicados(smart, self.modelo, self.serie_min)
        self.criados = set()
        self._destino = None
        self._cache = {}
        self._aud_emp = False
        self.doc_zeros = doc_com_zeros(smart, self.serie_min, feitos_pelo_script(registro))
        self.lim_doc = limite_col(smart.coluna("cpg", "cpg_doc")) or 15
        self.lim_credor = limite_col(smart.coluna("cpg", "cpg_credor")) or 40
        smart.rollback()

    def auditoria_emp(self):
        """Auditoria da tela de Empresas (lida só quando há fornecedor para cadastrar)."""
        if self._aud_emp is False:
            pad = funcao_auditoria_emp(self.smart)
            aud = Auditoria(self.smart, pad) if pad else None
            self._aud_emp = aud if aud is not None and aud.ativo else None
        return self._aud_emp

    def _proced(self):
        if CONFIG.get("mcc_proced") is not None:
            self.proced = CONFIG["mcc_proced"]
            return
        if not self.smart.tem_coluna("mcc", "mcc_proced"):
            self.proced = None
            return
        sql = f"""
            SELECT TOP 3 m.mcc_proced AS proced, COUNT(*) AS qt
              FROM cpg c JOIN mcc m ON m.mcc_cpg_serie = c.cpg_serie AND m.mcc_cpg_num = c.cpg_num
             WHERE c.cpg_serie >= ? AND c.cpg_nfe_num IS NULL AND {filtro_classificacao(self.smart)}
               AND m.mcc_proced IS NOT NULL {{extra}}
             GROUP BY m.mcc_proced ORDER BY COUNT(*) DESC"""
        for extra in ("AND c.cpg_tipo_compromisso = 'N'", ""):
            r = self.smart.linhas(sql.replace("{extra}", extra), self.serie_min)
            if r:
                self.proced = r[0]["proced"]
                return
        self.proced = self.modelo.mcc_molde.get("mcc_proced")

    def _buscar(self, tabela, cod, col_cod, col_nome, tam_padrao):
        cod = T(cod).upper()
        if not cod:
            return None
        k = (tabela, cod)
        if k not in self._cache:
            c = self.smart.coluna(tabela, col_cod)
            tam = (c["tam"] if c else tam_padrao) or tam_padrao
            achado = None
            for t in dict.fromkeys([cod, cod.zfill(tam)]):
                r = self.smart.linhas(f"SELECT * FROM {'[str]' if tabela == 'str' else tabela} WHERE {col_cod} = ?", t)
                if r and T(r[0].get(f"{tabela}_status") or "A").upper() != "I":
                    nome = col_nome(r[0]) if callable(col_nome) else T(r[0].get(col_nome))
                    achado = (T(r[0][col_cod]), nome)
                    break
            self._cache[k] = achado
        return self._cache[k]

    def setor(self, cod):
        return self._buscar("str", cod, "str_cod",
                            lambda r: next((T(v) for k, v in r.items() if re.search("nome|descr", k)), ""), 3)

    def conta(self, cod):
        return self._buscar("ccr", cod, "ccr_cod", "ccr_tit", 5)

    def cct(self, cod):
        if cod is None:
            return None
        k = ("cct", txt_s(cod))
        if k not in self._cache:
            r = self.smart.linhas("SELECT * FROM cct WHERE cct_cod = ?", cod) if self.smart.existe_tabela("cct") else []
            self._cache[k] = r[0] if r else None
        return self._cache[k]

    def destino(self):
        """(setor, conta, de onde veio) da classificação: CONFIG > o mais usado com a CFO > padrão."""
        if self._destino:
            return self._destino
        setor, conta = T(CONFIG.get("setor")), T(CONFIG.get("conta"))
        origem = "CONFIG"
        if not (setor and conta):
            sql = f"""
                SELECT TOP 1 m.mcc_str_cod AS setor, m.mcc_ccr AS conta, COUNT(*) AS qt
                  FROM cpg c JOIN mcc m ON m.mcc_cpg_serie = c.cpg_serie AND m.mcc_cpg_num = c.cpg_num
                 WHERE c.cpg_serie >= ? AND {filtro_classificacao(self.smart)} AND m.mcc_cfo_cod = ?
                 GROUP BY m.mcc_str_cod, m.mcc_ccr ORDER BY COUNT(*) DESC"""
            r = self.smart.linhas(sql, self.serie_min, self.cfo)
            if r:
                setor, conta = setor or T(r[0]["setor"]), conta or T(r[0]["conta"])
                origem = f"histórico da CFO {self.cfo} ({r[0]['qt']} lanç.)"
            else:
                setor, conta = setor or T(CONFIG["setor_padrao"]), conta or T(CONFIG["conta_padrao"])
                origem = "padrão (CFO sem histórico)"
        self._destino = (setor, conta, origem)
        return self._destino


def feitos_pelo_script(registro):
    feitos = set()
    for v in (registro or {}).values():
        num = str(v.get("compromisso") if isinstance(v, dict) else v)
        p = num.split(".")
        if len(p) == 2 and p[0].isdigit() and p[1].isdigit():
            feitos.add(f"{int(p[0])}.{int(p[1])}")
    return feitos


class Duplicados:
    """Compromissos dos últimos anos (uma passada na CPG) para achar NF já lançada."""
    SQL = """
        SELECT c.cpg_serie AS serie, c.cpg_num AS num, c.cpg_emp_cod AS emp, c.cpg_cic_rg AS cic,
               c.cpg_doc AS doc, c.cpg_nfe_num AS nfe, c.cpg_dt_doc_emiss AS emissao,
               COUNT(p.ipg_parc) AS qt,
               SUM(CASE WHEN p.ipg_status = 'C' THEN 1 ELSE 0 END) AS qt_canc,
               SUM(CASE WHEN p.ipg_status = 'P' OR p.ipg_bcp_num IS NOT NULL THEN 1 ELSE 0 END) AS qt_pago,
               SUM(CASE WHEN p.ipg_status <> 'C' THEN p.ipg_valor ELSE 0 END) AS valor
          FROM cpg c LEFT JOIN ipg p ON p.ipg_cpg_serie = c.cpg_serie AND p.ipg_cpg_num = c.cpg_num
         WHERE {filtro}
         GROUP BY c.cpg_serie, c.cpg_num, c.cpg_emp_cod, c.cpg_cic_rg, c.cpg_doc, c.cpg_nfe_num, c.cpg_dt_doc_emiss"""

    def __init__(self, smart, modelo, serie_min):
        self.smart = smart
        if modelo.serie_por_ano:
            self.filtro, self.param = "c.cpg_serie >= ?", serie_min - 1
        else:
            self.filtro, self.param = "c.cpg_dt_reg >= ?", datetime.now() - timedelta(days=1200)
        self.por_emp, self.por_cnpj = defaultdict(list), defaultdict(list)
        self.vistos, self.topo = set(), None
        for l in smart.linhas(self.SQL.replace("{filtro}", self.filtro), self.param):
            self._guardar(l)

    def _guardar(self, l):
        ch = f"{l['serie']}.{l['num']}"
        if ch in self.vistos:
            return
        self.vistos.add(ch)
        self.por_emp[T(l["emp"])].append(l)
        d = digitos(l["cic"])
        if d:
            self.por_cnpj[d].append(l)
        k = (int(l["serie"]), int(l["num"]))
        if self.topo is None or k > self.topo:
            self.topo = k

    def atualizar(self):
        """Traz só os compromissos criados depois da última leitura (pela chave série/número),
        de qualquer fornecedor - em vez de reler tudo do fornecedor a cada nota."""
        if self.topo is None:
            for l in self.smart.linhas(self.SQL.replace("{filtro}", self.filtro), self.param):
                self._guardar(l)
            return
        serie, num = self.topo
        novos = self.smart.linhas(self.SQL.replace("{filtro}", "c.cpg_serie = ? AND c.cpg_num > ?"), serie, num)
        novos += self.smart.linhas(self.SQL.replace("{filtro}", "c.cpg_serie > ?"), serie)
        for l in novos:
            self._guardar(l)

    def candidatos(self, emp_cods, cnpj):
        vistos, saida = set(), []
        for l in [l for k in emp_cods for l in self.por_emp.get(T(k), [])] + self.por_cnpj.get(digitos(cnpj), []):
            ch = f"{l['serie']}.{l['num']}"
            if ch not in vistos:
                vistos.add(ch)
                saida.append(l)
        return saida


# ======================================================================== padrão aprendido da tela
class Padrao:
    """O que a tela grava em cada coluna de cpg/ipg/mcc, aprendido dos últimos compromissos
    lançados por ela. Vale para as colunas que o script não define; coluna sem explicação para."""
    COL_MES = re.compile("mmyy|yymm|mmaa|aamm|_mes|compet")
    FORMATOS_MES = ("AAAAMM", "MMAAAA", "AAMM", "MMAA", "AAAA/MM", "MM/AAAA")
    FONTES_DATA = ("registro", "emissao", "vencimento", "competencia", "movimento")
    FONTES_MES = ("competencia", "registro", "emissao", "vencimento", "movimento")
    DICAS = {"serie": ("serie",), "numero": ("_num",), "usuario": ("usr", "login"), "competencia": ("comp", "mmyy", "yymm"),
             "parcela": ("parc",), "parcelas": ("parc",), "cfo": ("cfo",), "setor": ("str",), "conta": ("ccr",),
             "conta_contabil": ("cct",), "credor_cod": ("emp",), "documento": ("doc",), "lote": ("lote",)}

    def __init__(self, smart, modelo, serie_min, excluir):
        amostra = self._carregar(smart, modelo, serie_min, excluir)
        self.tamanho = len(amostra)
        if self.tamanho < 5:
            raise Erro(f"Só {self.tamanho} compromisso(s) lançado(s) pela tela para aprender o padrão das colunas.")
        self.regras, self.desconhecidas, self.avisos = {}, {}, []
        for idx, tabela in enumerate(("cpg", "ipg", "mcc")):
            linhas = [(a[idx],) + self.contexto_linha(*a) for a in amostra]
            for c in smart.colunas(tabela):
                if col_pular(c) or c["tipo"] in BINARIOS or c["nome"].endswith("_gr_ses_id"):
                    continue
                n = c["nome"]
                regra, info = self.aprender_coluna(n, c["tipo"], [(l[0].get(n), l[1], l[2]) for l in linhas])
                if regra is None:
                    self.desconhecidas[f"{tabela}.{n}"] = info
                else:
                    self.regras[f"{tabela}.{n}"] = regra
                    if info:
                        self.avisos.append(f"{tabela}.{n}: {info}")

    @staticmethod
    def _carregar(smart, modelo, serie_min, excluir):
        lim = int(CONFIG["amostra_tela"])
        filtro = ("c.cpg_tipo_compromisso = 'N' AND c.cpg_nfe_num IS NULL AND c.cpg_serie >= ? "
                  "AND EXISTS (SELECT 1 FROM ipg p WHERE p.ipg_cpg_serie = c.cpg_serie "
                  "AND p.ipg_cpg_num = c.cpg_num AND ISNULL(p.ipg_status, '') <> 'C')")
        cpi = modelo.cpg.get("cpg_cpi_cod")
        tentativas = ([(" AND c.cpg_cpi_cod = ?", [serie_min, cpi])] if cpi is not None else []) + [("", [serie_min])]
        cpgs, sub, ps = [], "", []
        for extra, ps in tentativas:
            sub = (f"SELECT TOP ({lim}) c.cpg_serie AS s, c.cpg_num AS n FROM cpg c WHERE {filtro}{extra} "
                   "ORDER BY c.cpg_serie DESC, c.cpg_num DESC")
            cpgs = smart.linhas(f"SELECT c.* FROM cpg c JOIN ({sub}) k ON k.s = c.cpg_serie AND k.n = c.cpg_num", *ps)
            cpgs = [c for c in cpgs if f"{c['cpg_serie']}.{c['cpg_num']}" not in excluir]
            if len(cpgs) >= 30 or not extra:
                break
        if not cpgs:
            return []
        ipgs = smart.linhas(f"SELECT p.* FROM ipg p JOIN ({sub}) k ON k.s = p.ipg_cpg_serie AND k.n = p.ipg_cpg_num", *ps)
        mccs = smart.linhas(f"SELECT m.* FROM mcc m JOIN ({sub}) k ON k.s = m.mcc_cpg_serie AND k.n = m.mcc_cpg_num "
                            f"WHERE {filtro_classificacao(smart)}", *ps)
        p1 = {}
        for x in ipgs:
            k = f"{x['ipg_cpg_serie']}.{x['ipg_cpg_num']}"
            if k not in p1 or D(x["ipg_parc"]) < D(p1[k]["ipg_parc"]):
                p1[k] = x
        m1 = {}
        for x in sorted(mccs, key=lambda y: dec0(y.get("mcc_seq"))):
            k = f"{x['mcc_cpg_serie']}.{x['mcc_cpg_num']}"
            parc = D(1) if not x.get("mcc_ipg_parc") else D(x["mcc_ipg_parc"])
            if k in p1 and k not in m1 and parc == D(p1[k]["ipg_parc"]):
                m1[k] = x
        saida = []
        for c in cpgs:
            k = f"{c['cpg_serie']}.{c['cpg_num']}"
            if k in p1 and k in m1:
                saida.append((c, p1[k], m1[k]))
        return saida

    def faltando(self, tabela, explicitas):
        return [(k, v) for k, v in self.desconhecidas.items()
                if k.split(".", 1)[0] == tabela and k.split(".", 1)[1] not in explicitas
                and k not in CONFIG["colunas_regra"] and k not in CONFIG["colunas_regra_se_nao_aprendida"]]

    @staticmethod
    def _mes_competencia(comp):
        try:
            v = int(comp)
        except (TypeError, ValueError):
            return None
        ano, mes = (v // 100, v % 100) if v > 9999 else (2000 + v // 100, v % 100)
        return date(ano, mes, 1) if 1 <= mes <= 12 and 1 <= ano <= 9999 else None

    @classmethod
    def contexto_linha(cls, cpg, ipg, mcc):
        datas = {"registro": para_data(cpg.get("cpg_dt_reg")), "emissao": para_data(cpg.get("cpg_dt_doc_emiss")),
                 "vencimento": para_data(ipg.get("ipg_dt_vcto")) if ipg else None,
                 "competencia": cls._mes_competencia(cpg.get("cpg_yymm_competencia")),
                 "movimento": para_data(mcc.get("mcc_dt")) if mcc else None, "_com_hora": set()}
        campos = {"serie": cpg.get("cpg_serie"), "numero": cpg.get("cpg_num"), "credor_cod": cpg.get("cpg_emp_cod"),
                  "documento": cpg.get("cpg_doc"), "credor": cpg.get("cpg_credor"), "cnpj": cpg.get("cpg_cic_rg"),
                  "obs": cpg.get("cpg_obs"), "usuario": cpg.get("cpg_usr_login"), "parcelas": cpg.get("cpg_tot_parc"),
                  "competencia": cpg.get("cpg_yymm_competencia")}
        if ipg:
            campos.update(parcela=ipg.get("ipg_parc"), valor=ipg.get("ipg_valor"))
        if mcc:
            campos.update(cfo=mcc.get("mcc_cfo_cod"), setor=mcc.get("mcc_str_cod"), conta=mcc.get("mcc_ccr"),
                          conta_contabil=mcc.get("mcc_cct_cod"), lote=mcc.get("mcc_lote"))
        return datas, campos

    @staticmethod
    def formatos_do_mes(d):
        a, m = d.year, d.month
        return {"AAAAMM": f"{a:04d}{m:02d}", "MMAAAA": f"{m:02d}{a:04d}", "AAMM": f"{a % 100:02d}{m:02d}",
                "MMAA": f"{m:02d}{a % 100:02d}", "AAAA/MM": f"{a:04d}/{m:02d}", "MM/AAAA": f"{m:02d}/{a:04d}"}

    @classmethod
    def aprender_coluna(cls, nome, tipo, linhas):
        n = len(linhas)
        vals = [l[0] for l in linhas]
        if all(v is None for v in vals):
            return ("fixo", None), None
        distintos = list(dict.fromkeys(txt(v) for v in vals))
        exemplos = ", ".join(repr(x) for x in distintos[:4]) + (" ..." if len(distintos) > 4 else "")
        if tipo in DATAS:
            nn = [v for v in vals if v is not None]
            com_hora = sum(1 for v in nn if isinstance(v, datetime) and v.time() != time()) > len(nn) / 2
            cont = {"nulo": 0, **{f: 0 for f in cls.FONTES_DATA}}
            for v, datas, _ in linhas:
                if v is None:
                    cont["nulo"] += 1
                    continue
                dv = para_data(v)
                for f in cls.FONTES_DATA:
                    if datas.get(f) is not None and datas[f] == dv:
                        cont[f] += 1
            mx = max(cont.values())
            for f in ("nulo",) + cls.FONTES_DATA:
                if cont[f] >= 0.8 * n and cont[f] == mx:
                    return (("fixo", None) if f == "nulo" else ("data", f, com_hora)), None
            if all(txt(v) == txt(vals[0]) for v in vals):
                return ("fixo", vals[0]), None
            return None, "datas sem relação com registro/emissão/vencimento: " + exemplos
        constante = all(txt(v) == txt(vals[0]) for v in vals)
        for campo in list(linhas[0][2].keys()):
            refs = [txt(l[2].get(campo)) for l in linhas]
            if all(r is None for r in refs):
                continue
            q = sum(1 for v, r in zip(vals, refs) if v is not None and txt(v) == r)
            dica = any(h in nome for h in cls.DICAS.get(campo, ()))
            if q >= 0.8 * n and (dica or (len(set(refs)) > 1 and not constante)):
                return ("campo", campo), None
        if tipo in TEXTOS or tipo in NUMERICOS:
            melhor = None
            for fonte in cls.FONTES_MES:
                for fmt in cls.FORMATOS_MES:
                    q = sum(1 for v, datas, _ in linhas
                            if v is not None and datas.get(fonte) and txt(v) == cls.formatos_do_mes(datas[fonte])[fmt])
                    if q >= 0.8 * n and (melhor is None or q > melhor[0]):
                        melhor = (q, fonte, fmt)
            if melhor and (not constante or cls.COL_MES.search(nome)):
                return ("mes", melhor[1], melhor[2]), None
        if constante:
            return ("fixo", vals[0]), None
        k, q = mais_comum([txt_s(v) for v in vals])
        if q >= 0.9 * n:
            original = next(v for v in vals if txt_s(v) == k)
            return ("fixo", original), f"varia pouco ({q} de {n} = {k!r}); usado o mais comum"
        return None, exemplos

    @staticmethod
    def no_tipo(v, tipo):
        if v is None:
            return None
        if tipo in TEXTOS and not isinstance(v, str):
            return txt(v)
        if tipo in NUMERICOS and isinstance(v, str):
            t = v.strip()
            if re.fullmatch(r"-?\d+", t):
                return int(t)
            if re.fullmatch(r"-?\d+\.\d+", t):
                return Decimal(t)
        return v

    @classmethod
    def aplicar(cls, regra, datas, campos, tipo):
        k = regra[0]
        if k == "fixo":
            v = regra[1]
        elif k == "data":
            d = datas.get(regra[1])
            if d is None:
                v = None
            elif regra[1] in datas["_com_hora"]:
                v = d if regra[2] else datetime.combine(d.date() if isinstance(d, datetime) else d, time())
            else:
                v = datetime.combine(d if not isinstance(d, datetime) else d.date(), time())
        elif k == "mes":
            d = datas.get(regra[1])
            if d is None:
                v = None
            else:
                s = cls.formatos_do_mes(d)[regra[2]]
                v = int(s) if tipo in NUMERICOS and s.isdigit() else s
        elif k == "campo":
            v = campos.get(regra[1])
        else:
            raise Erro(f"regra desconhecida {regra}")
        return cls.no_tipo(v, tipo)


# ======================================================================== montagem das linhas
CPG_EXPLICITAS = ("cpg_serie", "cpg_num", "cpg_tipo_compromisso", "cpg_dt_reg", "cpg_psv_cod", "cpg_emp_cod", "cpg_fis_jur",
                  "cpg_doc", "cpg_credor", "cpg_cic_rg", "cpg_fone", "cpg_tot_parc", "cpg_yymm_competencia", "cpg_obs",
                  "cpg_nfe_fne_cod", "cpg_nfe_serie", "cpg_nfe_num", "cpg_nfe_tipo", "cpg_dt_doc_emiss", "cpg_serie_adianta",
                  "cpg_num_adianta", "cpg_usr_login", "cpg_aut_usr_login", "cpg_aut_dthr", "cpg_cod_barra", "cpg_cpg_serie",
                  "cpg_cpg_num", "cpg_ipg_parc", "cpg_emp_cod_credito", "cpg_ind_cred_terceiro", "cpg_cct_cod_passivo",
                  "cpg_dt_contab", "cpg_transf_ccr_destino", "cpg_cod_receita", "cpg_var_receita")
IPG_EXPLICITAS = ("ipg_cpg_serie", "ipg_cpg_num", "ipg_parc", "ipg_dt_vcto", "ipg_valor", "ipg_dt_pgto", "ipg_status",
                  "ipg_usr_login")
ZEROS_IPG = ("ipg_valor_multa", "ipg_valor_complemento", "ipg_iss", "ipg_irrf", "ipg_inss", "ipg_valor_ad", "ipg_desp_ac",
             "ipg_imp_pis", "ipg_imp_cofins", "ipg_imp_cssl", "ipg_valor_cpg_desc", "ipg_valor_cpg_multa",
             "ipg_valor_cpg_desp_ac", "ipg_valor_pensao", "ipg_diligenciamento", "ipg_qtd_exames_devol")
NULOS_IPG = ("ipg_bcp_serie", "ipg_bcp_num", "ipg_cod_barra", "ipg_pai_parc", "ipg_pai_parc_original", "ipg_ind_retorno_banco")
MCC_EXPLICITAS = ("mcc_cfo_cod", "mcc_str_cod", "mcc_ccr", "mcc_cct_cod", "mcc_cpg_serie", "mcc_cpg_num", "mcc_ipg_parc",
                  "mcc_tipo", "mcc_deb", "mcc_cre", "mcc_usr_login", "mcc_obs", "mcc_dt", "mcc_dt_proc", "mcc_lote",
                  "mcc_seq", "mcc_serie", "mcc_gcc_cod_ger", "mcc_reinf_tabela_01_codigo", "mcc_rcc_cod")
NULOS_MCC = ("mcc_nfs_num", "mcc_nfs_tipo", "mcc_nfs_serie", "mcc_hon_seq", "mcc_mns_serie", "mcc_mns_num", "mcc_fat_num",
             "mcc_fat_serie", "mcc_osm_serie", "mcc_osm_num", "mcc_smm_num", "mcc_cfo_estorno", "mcc_bcp_serie", "mcc_bcp_num")


def chaves_explicitas(ctx, tabela):
    if tabela == "cpg":
        k = set(CPG_EXPLICITAS) | set(ctx.fixos)
        if ctx.smart.tem_coluna("cpg", "cpg_chave_acesso_nf"):
            k.add("cpg_chave_acesso_nf")
        return k
    if tabela == "ipg":
        return set(IPG_EXPLICITAS) | set(ZEROS_IPG) | set(NULOS_IPG)
    k = set(MCC_EXPLICITAS) | set(NULOS_MCC)
    if ctx.proced is not None:
        k.add("mcc_proced")
    if ctx.modelo.regra_mcc_doc != "trocador":
        k.add("mcc_doc")
    return k


def montar_obs(itens):
    if not itens:
        return CONFIG["obs_prefixo"].strip()
    desc = re.split(r"\s+-\s+|,", maiusculo_sem_acento(itens[0].get("descricao")))[0].strip()
    if len(itens) > 1:
        desc += " E OUTROS"
    return (CONFIG["obs_prefixo"] + desc)[:255]


def _data_regra(regra, novo, venc, modelo_valor):
    if regra == "nulo":
        return None
    if regra == "registro":
        com_hora = isinstance(modelo_valor, datetime) and modelo_valor.time() != time()
        return novo["agora"] if com_hora else datetime.combine(novo["agora"].date(), time())
    return datetime.combine(novo["emissao"] if regra == "emissao" else venc, time())


def _dia_util(regra, data):
    if not CONFIG.get("pagamento_dia_util") or regra != "vencimento" or not isinstance(data, datetime):
        return data
    while data.weekday() >= 5:
        data += timedelta(days=1)
    return data


def _completar(ctx, tabela, explicitas, molde, dc):
    linha = {}
    for c in ctx.smart.colunas(tabela):
        n = c["nome"]
        if col_pular(c):
            continue
        if n.endswith("_gr_ses_id"):
            linha[n] = None
            continue
        if n in explicitas:
            linha[n] = explicitas[n]
            continue
        chave = f"{tabela}.{n}"
        cfg = CONFIG["colunas_regra"].get(chave)
        if cfg == "modelo":
            linha[n] = molde.get(n)
        elif cfg == "nulo":
            linha[n] = None
        elif cfg is not None:
            raise Erro(f"CONFIG['colunas_regra']['{chave}'] = '{cfg}': use 'modelo' ou 'nulo'.")
        elif chave in ctx.padrao.regras:
            linha[n] = Padrao.aplicar(ctx.padrao.regras[chave], dc[0], dc[1], c["tipo"])
        elif chave in CONFIG["colunas_regra_se_nao_aprendida"]:
            linha[n] = molde.get(n) if CONFIG["colunas_regra_se_nao_aprendida"][chave] == "modelo" else None
        elif c["tipo"] not in BINARIOS:
            raise Erro(f"{chave}: o script não sabe o que a tela grava aqui.")
    return linha


def _contexto_novo(cpg, ipg, mcc, agora):
    datas, campos = Padrao.contexto_linha(cpg, ipg, mcc)
    datas["registro"] = agora
    datas["_com_hora"] = {"registro"}
    return datas, campos


def montar_linhas(ctx, novo, gravar):
    s, m = ctx.smart, ctx.modelo
    novo["num"] = proximo_numero(s, regra_contador("cpg.cpg_num"), "cpg", "cpg_num", {"cpg_serie": novo["serie"]}, gravar)
    passivo = novo["emp_cct"] if m.regra_passivo[0] == "fornecedor" else m.regra_passivo[1] if m.regra_passivo[0] == "fixo" else None
    cpg = {"cpg_serie": novo["serie"], "cpg_num": novo["num"], "cpg_tipo_compromisso": "N", "cpg_dt_reg": novo["agora"],
           "cpg_psv_cod": None, "cpg_emp_cod": novo["emp_cod"], "cpg_fis_jur": "J", "cpg_doc": novo["doc"],
           "cpg_credor": novo["credor"], "cpg_cic_rg": novo["cnpj"], "cpg_fone": None, "cpg_tot_parc": len(novo["parcelas"]),
           "cpg_yymm_competencia": novo["competencia"], "cpg_obs": novo["obs"], "cpg_nfe_fne_cod": None,
           "cpg_nfe_serie": None, "cpg_nfe_num": None, "cpg_nfe_tipo": None,
           "cpg_dt_doc_emiss": datetime.combine(novo["emissao"], time()), "cpg_serie_adianta": None, "cpg_num_adianta": None,
           "cpg_usr_login": ctx.usuario, "cpg_aut_usr_login": None, "cpg_aut_dthr": None, "cpg_cod_barra": None,
           "cpg_cpg_serie": None, "cpg_cpg_num": None, "cpg_ipg_parc": None, "cpg_emp_cod_credito": None,
           "cpg_ind_cred_terceiro": "N" if m.cpg.get("cpg_ind_cred_terceiro") is not None else None,
           "cpg_cct_cod_passivo": passivo,
           "cpg_dt_contab": _data_regra(m.regra_dt_contab, novo, novo["parcelas"][0]["venc"], m.cpg.get("cpg_dt_contab")),
           "cpg_transf_ccr_destino": None, "cpg_cod_receita": None, "cpg_var_receita": None}
    if ctx.smart.tem_coluna("cpg", "cpg_chave_acesso_nf"):
        cpg["cpg_chave_acesso_nf"] = novo["chave"] if len(novo["chave"]) == 44 else None
    cpg.update(ctx.fixos)
    ipgs = []
    for p in novo["parcelas"]:
        v = {"ipg_cpg_serie": novo["serie"], "ipg_cpg_num": novo["num"], "ipg_parc": p["parc"],
             "ipg_dt_vcto": datetime.combine(p["venc"], time()), "ipg_valor": p["valor"],
             "ipg_dt_pgto": _dia_util(m.regra_dt_pgto, _data_regra(m.regra_dt_pgto, novo, p["venc"], m.ipg_molde.get("ipg_dt_pgto"))),
             "ipg_status": "R", "ipg_usr_login": None if m.ipg_molde.get("ipg_usr_login") is None else ctx.usuario}
        for c in ZEROS_IPG:
            v[c] = Decimal(0) if m.ipg_molde.get(c) is not None else None
        for c in NULOS_IPG:
            v[c] = None
        ipgs.append(v)
    mccs, lote, seq, cl, molde = [], None, 0, novo["classe"], m.mcc_molde
    mesma_cfo = cl["cfo"] == m.cfo
    for p in novo["parcelas"]:
        mcc_serie = novo["serie"] if m.mcc_serie_e_serie else molde.get("mcc_serie")
        if "mcc_lote" in molde and (lote is None or m.lote_por_parcela):
            filtros = {"mcc_serie": mcc_serie} if "mcc_serie" in molde else {}
            lote = proximo_numero(s, regra_contador("mcc.mcc_lote"), "mcc", "mcc_lote", filtros, gravar)
            seq = 0
        seq += 1
        v = {"mcc_cfo_cod": cl["cfo"], "mcc_str_cod": cl["setor"], "mcc_ccr": cl["conta"], "mcc_cct_cod": cl["cct"],
             "mcc_cpg_serie": novo["serie"], "mcc_cpg_num": novo["num"], "mcc_ipg_parc": p["parc"], "mcc_tipo": "P",
             "mcc_deb": p["valor"],
             "mcc_cre": Decimal(100) if abs(m.mcc_percentual - 100) < 1 else molde.get("mcc_cre"),
             "mcc_usr_login": ctx.usuario, "mcc_obs": novo["razao"][:50] if ctx.mcc_obs_fornecedor else None,
             "mcc_dt": _data_regra(m.regra_mcc_dt, novo, p["venc"], molde.get("mcc_dt")),
             "mcc_dt_proc": None if molde.get("mcc_dt_proc") is None else novo["agora"],
             "mcc_lote": lote, "mcc_seq": seq, "mcc_serie": mcc_serie,
             "mcc_gcc_cod_ger": molde.get("mcc_gcc_cod_ger") if mesma_cfo or cl["tipo"] in ("D", "I") else None,
             "mcc_reinf_tabela_01_codigo": molde.get("mcc_reinf_tabela_01_codigo") if mesma_cfo else None,
             "mcc_rcc_cod": molde.get("mcc_rcc_cod") if mesma_cfo and cl["setor"] == T(molde.get("mcc_str_cod")) else None}
        if m.regra_mcc_doc == "doc":
            v["mcc_doc"] = novo["doc"]
        elif m.regra_mcc_doc == "chave":
            v["mcc_doc"] = str(molde["mcc_doc"]).replace(f"{m.serie}.{m.num}", f"{novo['serie']}.{novo['num']}")
        elif m.regra_mcc_doc == "nulo":
            v["mcc_doc"] = None
        if ctx.proced is not None:
            v["mcc_proced"] = ctx.proced
        for c in NULOS_MCC:
            v[c] = None
        mccs.append(v)
    linhas = [("cpg", _completar(ctx, "cpg", cpg, m.cpg, _contexto_novo(cpg, ipgs[0], mccs[0], novo["agora"])))]
    linhas += [("ipg", _completar(ctx, "ipg", ipgs[i], m.ipg_molde, _contexto_novo(cpg, ipgs[i], mccs[i], novo["agora"])))
               for i in range(len(ipgs))]
    linhas += [("mcc", _completar(ctx, "mcc", mccs[i], molde, _contexto_novo(cpg, ipgs[i], mccs[i], novo["agora"])))
               for i in range(len(ipgs))]
    return linhas


def conferir_visivel_na_tela(linhas):
    """A tela só mostra a MCC com mcc_tipo 'P' e (geração nula/N e crédito 0, ou geração 'S')."""
    parcelas = {f"{l['ipg_cpg_serie']}.{l['ipg_cpg_num']}.{l['ipg_parc']}" for t, l in linhas if t == "ipg"}
    for t, m in linhas:
        if t != "mcc" or "mcc_tipo" not in m:
            continue
        ger = T(m.get("mcc_ind_cpg_geracao"))
        ok = T(m.get("mcc_tipo")) == "P" and ((("mcc_ind_cpg_geracao" not in m or ger in ("", "N")) and dec0(m.get("mcc_cre")) == 0)
                                             or ger == "S")
        if not ok:
            raise Erro(f"A classificação montada não apareceria na tela (mcc_tipo={m.get('mcc_tipo')}, "
                       f"mcc_ind_cpg_geracao={m.get('mcc_ind_cpg_geracao')}, mcc_cre={m.get('mcc_cre')}). Nada foi gravado.")
        ch = f"{m['mcc_cpg_serie']}.{m['mcc_cpg_num']}.{m['mcc_ipg_parc']}"
        if ch not in parcelas:
            raise Erro(f"A classificação {ch} não tem parcela correspondente. Nada foi gravado.")
        if not T(m.get("mcc_cfo_cod")) or not T(m.get("mcc_ccr")):
            raise Erro(f"A classificação {ch} está sem CFO ou sem conta. Nada foi gravado.")


def nome_anexo(novo):
    razao = re.sub(r'[\\/:*?"<>|\']', "", novo["razao"] or novo["credor"] or "")
    nome = re.sub(r"\s+", " ", f"NF {doc_normal(novo['doc'])} {razao}").strip()[:90].rstrip()
    return nome + ".pdf"


def lancar(ctx, novo, gravar=True):
    """Grava cpg, ipg, mcc, anexo e auditoria na transação aberta. gravar=False monta tudo e confere
    cada linha contra a estrutura das tabelas, SEM gravar nada."""
    s, problemas, gravadas = ctx.smart, [], []

    def guardar(tabela, linha):
        if gravar:
            s.inserir(tabela, linha)
        else:
            problemas.extend(f"{tabela}: {x}" for x in validar_linha(s, tabela, linha))
        gravadas.append((tabela, linha))

    img, img_cod = ctx.anexo.preparar(nome_anexo(novo), novo["pdf"]["bytes"], ctx.usuario, gravar, novo["pdf"]["caminho"])
    montadas = montar_linhas(ctx, novo, gravar)
    conferir_visivel_na_tela(montadas)
    for t, l in montadas:
        guardar(t, l)
    anexo = [("img", img), ("img_cpg", ctx.anexo.ligar(img_cod, novo["serie"], novo["num"], ctx.usuario, gravar))]
    if not gravar:
        for t, l in anexo:
            problemas.extend(f"{t}: {x}" for x in validar_linha(s, t, l))
    gravadas += anexo
    for aud in ctx.auditoria.linhas_insert(gravadas, ctx.usuario):
        ctx.auditoria.numerar_e_guardar(aud, gravar, guardar)
    if problemas:
        raise Erro("o banco recusaria: " + "; ".join(problemas))
    return gravadas


# ======================================================================== cadastro do fornecedor (EMP)
class Receita:
    """Dados do CNPJ: BrasilAPI (grátis, sem espera) e, se falhar, ReceitaWS (3 por minuto)."""
    ultima = 0.0

    @classmethod
    def consultar(cls, cnpj):
        import requests
        d = digitos(cnpj)
        if len(d) != 14:
            raise Pular(f"CNPJ {cnpj} inválido")
        arq_cache = PASTA / "receita_cache.json"
        cache = ler_json(arq_cache, {}) or {}
        if d in cache and relogio.time() - float(cache[d].get("quando") or 0) < 86400:
            return dict(cache[d]["dados"], fonte=S(cache[d]["dados"].get("fonte")) + ", consulta guardada")

        def guardar(j):
            dados = {k: S(j.get(k)) for k in ("fonte", "nome", "fantasia", "situacao", "uf", "municipio")}
            cache[d] = {"quando": relogio.time(), "dados": dados}
            try:
                gravar_json(arq_cache, cache)
            except OSError:
                pass
            return dados
        base_b = (os.environ.get("BRASILAPI_BASE") or "https://brasilapi.com.br/api/cnpj/v1").rstrip("/")
        try:
            r = requests.get(f"{base_b}/{d}", timeout=40)
            if r.status_code == 200 and T(r.json().get("razao_social")):
                j = r.json()
                return guardar({"fonte": "BrasilAPI", "nome": S(j.get("razao_social")), "fantasia": S(j.get("nome_fantasia")),
                                "situacao": S(j.get("descricao_situacao_cadastral")), "uf": S(j.get("uf")),
                                "municipio": S(j.get("municipio"))})
            motivo = f"HTTP {r.status_code}"
        except (requests.RequestException, ValueError) as e:
            motivo = str(e)
        print(f"      BrasilAPI não respondeu ({motivo}); tentando a ReceitaWS...")
        base_r = (os.environ.get("RECEITAWS_BASE") or "https://www.receitaws.com.br/v1/cnpj").rstrip("/")
        intervalo = 0 if os.environ.get("RECEITAWS_BASE") else 21
        for tentativa in range(1, 5):
            falta = intervalo - (relogio.time() - cls.ultima)
            if falta > 0:
                print(f"      aguardando {int(falta) + 1}s (ReceitaWS grátis: 3 consultas por minuto)...")
                relogio.sleep(falta)
            cls.ultima = relogio.time()
            try:
                r = requests.get(f"{base_r}/{d}", timeout=40)
            except requests.RequestException as e:
                if tentativa < 3:
                    continue
                raise Pular(f"ReceitaWS não respondeu: {e}")
            if r.status_code in (429, 504) and tentativa < 4:
                cls.ultima = relogio.time() + 30
                continue
            if r.status_code != 200:
                raise Pular(f"ReceitaWS respondeu HTTP {r.status_code}")
            j = r.json()
            if T(j.get("status")).upper() == "ERROR":
                raise Pular("ReceitaWS: " + T(j.get("message")))
            j["fonte"] = "ReceitaWS"
            return guardar(j)
        raise Pular("ReceitaWS: limite de consultas")


def _limpo(s, mx):
    s = re.sub(r"\s+", " ", S(s).replace("\t", " ")).strip().upper()
    return s[:mx].rstrip()


def consultar_receita_ativa(cnpj, nome_nf):
    """Dados do CNPJ na Receita (internet); só serve fornecedor com situação ATIVA."""
    rf = Receita.consultar(cnpj)
    situacao = T(rf.get("situacao")).upper()
    if situacao != "ATIVA":
        raise Pular(f"fornecedor {cnpj_formatado(cnpj)} ({nome_nf}) não cadastrado e na Receita está '{situacao or '?'}'")
    return rf


def cadastrar_fornecedor(ctx, cnpj, rf, gravar):
    """Cadastra na EMP o fornecedor só com o que a tela de Empresas mostra num cadastro mínimo
    (Nome Fantasia, Razão Social, Ativa, CNPJ, INSS/IRRF/ISS 0, Reter IR e PCC = S, Escopo ISS Ambos).
    O resto fica com o padrão do banco. NÃO faz commit: o cadastro entra na mesma transação do
    compromisso (se a nota não for lançada, o fornecedor também não fica).
    Devolve (emp_cod, descrição, dados para o emp_criadas.json)."""
    s = ctx.smart
    aud_emp = ctx.auditoria_emp()          # leitura; antes de qualquer gravação
    situacao = T(rf.get("situacao")).upper()
    razao = S(rf.get("nome"))
    fantasia = S(rf.get("fantasia"))
    if not fantasia.strip().strip("*"):
        fantasia = razao

    def lim(col, dw):
        c = s.coluna("emp", col)
        return min(dw, limite_col(c)) if c and limite_col(c) else dw
    l = {}

    def por(c, v):
        if s.tem_coluna("emp", c):
            l[c] = v
    por("emp_nome_fantasia", _limpo(fantasia, lim("emp_nome_fantasia", 40)))
    por("emp_raz_soc", _limpo(razao, lim("emp_raz_soc", 40)))
    por("emp_cgc", digitos(cnpj))
    por("emp_fis_jur", "J")
    por("emp_status", "A")
    por("emp_iss_padrao", Decimal(0))
    por("emp_inss_padrao", Decimal(0))
    por("emp_irrf_padrao", Decimal(0))
    por("emp_ind_irrf_ret", "S")
    por("emp_ind_pcc_ret", "S")
    por("emp_iss_escopo", "T")
    if len(_limpo(razao, 1000)) > lim("emp_raz_soc", 40):
        por("emp_raz_soc_extendida", _limpo(razao, lim("emp_raz_soc_extendida", 255)))
    for c in s.colunas("emp"):
        if c["nome"] in l or c["nome"] == "emp_cod" or c["nulo"] or c["tem_default"] or col_pular(c):
            continue
        k = ("emp_padrao", c["nome"])
        if k not in ctx._cache:
            v = s.linhas(f"SELECT TOP 1 [{c['nome']}] AS v, COUNT(*) AS qt FROM (SELECT TOP 200 [{c['nome']}] FROM emp "
                         f"ORDER BY emp_cod DESC) x GROUP BY [{c['nome']}] ORDER BY COUNT(*) DESC")
            ctx._cache[k] = v[0]["v"] if v else None
        if ctx._cache[k] is None:
            raise Pular(f"EMP.{c['nome']} é obrigatória e não sei o valor: cadastre o fornecedor pela tela")
        l[c["nome"]] = ctx._cache[k]
    # gravando: trava o fim da EMP até o commit, para ninguém pegar o mesmo código pela tela
    trava = " WITH (UPDLOCK, HOLDLOCK)" if gravar else ""
    mx = int(s.valor(f"SELECT MAX(emp_cod) AS mx FROM emp{trava}") or 0)
    cod = None
    if s.existe_tabela("cnt"):
        perto = [c for c in s.linhas("SELECT cnt_serie AS serie, cnt_num AS num FROM cnt WHERE cnt_tipo = 'EMP'")
                 if c["num"] is not None and abs(int(c["num"]) - mx) <= 50]
        if perto:
            cod = proximo_numero(s, ("EMP", perto[0]["serie"]), "emp", "emp_cod", {}, gravar)
    l["emp_cod"] = cod or mx + 1
    probs = validar_linha(s, "emp", l)
    if probs:
        raise Erro("EMP: " + "; ".join(probs))
    if gravar:
        s.inserir("emp", l)
        if aud_emp is not None:
            for a in aud_emp.linhas_insert([("emp", l)], ctx.usuario):
                aud_emp.numerar_e_guardar(a, True, lambda t, x: s.inserir(t, x))
    info = {"emp_cod": l["emp_cod"], "razao": l.get("emp_raz_soc"), "quando": datetime.now().isoformat(),
            "usuario_smart": ctx.usuario, "receita_situacao": situacao}
    linha_cache = dict(l)
    ctx.credores.por_cnpj[digitos(cnpj)] = [linha_cache]
    return l["emp_cod"], f"{l.get('emp_raz_soc')} ({rf.get('municipio')}/{rf.get('uf')}, {rf.get('fonte')})", info


def funcao_auditoria_emp(smart):
    """Função (PAD) com que a tela de Empresas audita a inclusão (procura um INSERT INTO emp recente)."""
    if not smart.existe_tabela("aud") or not smart.tem_coluna("aud", "aud_sqlsyntax"):
        return None
    sr = Auditoria.serie_recente(smart)
    if sr is None:
        return None
    mx = smart.valor("SELECT MAX(aud_num) AS mx FROM aud WHERE aud_serie = ?", sr)
    if mx is None:
        return None
    r = smart.linhas("SELECT TOP 1 aud_pad_num AS pad FROM aud WHERE aud_serie = ? AND aud_num > ? AND aud_tipo = 'I' "
                     "AND aud_sqlsyntax LIKE 'INSERT INTO emp %' ORDER BY aud_num DESC", sr, int(mx) - 300000)
    return int(r[0]["pad"]) if r and r[0]["pad"] is not None else None


# ======================================================================== conferência de cada nota
def notas_do_mercado_livre():
    """Chaves das NF já baixadas pelo programa do cartão (Mercado Livre): vão por lá."""
    pastas = [Path(CONFIG["pasta_mercado_livre"])] if CONFIG.get("pasta_mercado_livre") else \
        [Path.home() / "Documents" / "SmartCpg", Path.home() / "Documentos" / "SmartCpg"]
    chaves = set()
    for p in pastas:
        for arq in (p / "notas_ml").glob("*/compras.json") if (p / "notas_ml").exists() else []:
            for c in ler_json(arq, []) or []:
                for n in c.get("notas") or []:
                    if n.get("chave"):
                        chaves.add(digitos(n["chave"]))
        reg = ler_json(p / "lancados_smart.json", {}) or {}
        chaves.update(digitos(k) for k in reg)
    return chaves


def parcelas_da_nota(n, emissao, total):
    """Parcelas pelas duplicatas do XML. Sem duplicata ou valores que não fecham: CONFERIR."""
    dups = n.get("duplicatas") or []
    if not dups:
        pags = ", ".join(f"tPag {p['tipo']}" for p in n.get("pagamentos") or []) or "sem detPag"
        raise Conferir(f"nota sem duplicata (sem parcelas no XML; {pags}): ponha o vencimento à mão")
    parcelas = []
    for k, d in enumerate(sorted(dups, key=lambda x: (para_data(x["vencimento"]) or date.max, x["numero"])), start=1):
        try:
            venc, valor = para_data(d["vencimento"]), arred2(d["valor"])
        except (ValueError, ArithmeticError):
            raise Conferir(f"duplicata {d.get('numero')} ilegível (venc. {d.get('vencimento')!r}, valor {d.get('valor')!r})")
        if venc is None or valor <= 0:
            raise Conferir(f"duplicata {d.get('numero')} sem vencimento ou sem valor")
        if venc < emissao:
            raise Conferir(f"duplicata {d.get('numero')} vence em {dma(venc)}, antes da emissão {dma(emissao)}")
        parcelas.append({"parc": k, "venc": venc, "valor": valor})
    soma = sum(p["valor"] for p in parcelas)
    aviso = None
    if abs(soma - total) >= Decimal("0.01"):
        liq = n.get("fatura", {}).get("liquido")
        if liq and abs(arred2(liq) - soma) < Decimal("0.01"):
            aviso = f"duplicatas somam R$ {moeda(soma)} (valor líquido da fatura) e a NF R$ {moeda(total)}: lançado pelas duplicatas"
        else:
            raise Conferir(f"duplicatas somam R$ {moeda(soma)} e a NF é de R$ {moeda(total)}")
    return parcelas, soma, aviso


def checar_nota(ctx, item, registro, vistas, ml):
    n = item["nota"]
    chave = digitos(n.get("chave")) or f"{digitos(n['emitente']['cnpj'])}-{n['numero']}"
    if chave in vistas:
        raise Pular("nota repetida nesta execução")
    vistas.add(chave)
    if chave in registro:
        raise Pular(f"já lançada por este script ({registro[chave].get('compromisso')})")
    if chave in ml:
        raise Pular("NF do Mercado Livre (baixada pelo programa do cartão): vai por lá")
    if digitos(n["destinatario"]["cnpj"]) != digitos(CONFIG["cnpj_hospital"]):
        raise Pular(f"destinatário {n['destinatario']['cnpj']} não é o hospital")
    fiscais = problemas_fiscais(n)
    if fiscais:
        raise Pular("não é nota de compra comum: " + "; ".join(fiscais))
    if CONFIG.get("pular_marketplace") and (T(n["intermediador"]["cnpj"]) or T(n["intermediador"]["indicador"]) == "1"):
        raise Pular(f"venda por marketplace (intermediador {cnpj_formatado(n['intermediador']['cnpj']) or n['intermediador']['id'] or '?'}): "
                    "compra de site, vai pelo programa do cartão")
    if CONFIG.get("pular_pagas_no_cartao") and any(p["tipo"] == "03" for p in n.get("pagamentos") or []):
        raise Pular("NF paga no cartão de crédito (detPag tPag 03): vai pelo programa do cartão")
    ok, motivo_assin = verificar_assinatura(Path(item["xml"]).read_bytes(), n["emitente"]["cnpj"])
    if ok is False:
        raise Pular("assinatura digital: " + motivo_assin)
    total = arred2(n["totais"]["nota"])
    if total <= 0:
        raise Pular("valor da nota zerado")
    cnpj = digitos(n["emitente"]["cnpj"])
    if not cnpj_valido(cnpj):
        raise Pular(f"emitente {n['emitente']['cnpj']} sem CNPJ válido (CPF ou inválido): lance à mão")
    numero = T(n["numero"])
    doc = str(int(numero)) if numero.isdigit() else numero
    if len(doc) > ctx.lim_doc:
        raise Pular(f"número da NF '{doc}' maior que {ctx.lim_doc} caracteres")
    emissao = para_data(n["emissao"])
    verificar_chave(ctx, chave)
    avisos = []
    if ok is None:
        avisos.append(motivo_assin)
    cred = ctx.credores.buscar(cnpj)
    if cred is not None:
        verificar_duplicado(ctx, cred["cods"], cnpj, doc, total, emissao)
        verificar_estoque(ctx, cred, doc, total)
    else:
        verificar_duplicado(ctx, [], cnpj, doc, total, emissao)
    parcelas, valor, aviso_dup = parcelas_da_nota(n, emissao, total)
    if aviso_dup:
        avisos.append(aviso_dup)
    gcc = ctx.modelo.cpg.get("cpg_gcc_cod")
    for p in parcelas:
        if ctx.bloqueio.bloqueado(p["venc"], gcc):
            raise Pular(f"vencimento {dma(p['venc'])} está bloqueado no Smart")
        if p["venc"] < date.today():
            avisos.append(f"parcela {p['parc']} com vencimento já passado ({dma(p['venc'])})")
    return {"chave": chave, "nota": n, "cnpj": cnpj, "doc": doc, "emissao": emissao, "total": valor, "total_nf": total,
            "cred": cred, "parcelas": parcelas, "avisos": avisos}


def verificar_chave(ctx, chave):
    if len(chave) != 44 or not ctx.smart.tem_coluna("cpg", "cpg_chave_acesso_nf"):
        return
    r = ctx.smart.linhas("SELECT c.cpg_serie AS serie, c.cpg_num AS num, "
                         "(SELECT COUNT(*) FROM ipg p WHERE p.ipg_cpg_serie = c.cpg_serie AND p.ipg_cpg_num = c.cpg_num) AS qt, "
                         "(SELECT COUNT(*) FROM ipg p WHERE p.ipg_cpg_serie = c.cpg_serie AND p.ipg_cpg_num = c.cpg_num AND p.ipg_status = 'C') AS qt_canc "
                         "FROM cpg c WHERE c.cpg_chave_acesso_nf = ?", chave)
    vivos = [l for l in r if not l["qt"] or l["qt"] != l["qt_canc"]]
    if vivos:
        raise Pular("NF já lançada no Smart (mesma chave de acesso): " + ", ".join(f"{l['serie']}.{l['num']}" for l in vivos))


def verificar_duplicado(ctx, emp_cods, cnpj, doc, total, emissao):
    if ctx.gravando:
        ctx.duplicados.atualizar()
    alvo = doc_normal(doc)
    mesmo_doc, parecidos = [], []
    for l in ctx.duplicados.candidatos(emp_cods, cnpj):
        qt, canc = dec0(l["qt"]), dec0(l["qt_canc"])
        if qt and qt == canc:
            continue
        ch = f"{l['serie']}.{l['num']}"
        rotulo = f"{ch} ({'PAGO' if dec0(l['qt_pago']) else 'registrado'})"
        if doc_normal(l["doc"]) == alvo or (l["nfe"] is not None and doc_normal(l["nfe"]) == alvo):
            mesmo_doc.append(rotulo)
        elif ch in ctx.criados:
            continue
        elif l["valor"] is not None and abs(D(l["valor"]) - total) < Decimal("0.01") and para_data(l["emissao"]) == emissao:
            parecidos.append(f"{rotulo} doc {T(l['doc'])}")
    if mesmo_doc:
        raise Pular("NF já lançada no Smart: " + ", ".join(mesmo_doc))
    if parecidos:
        raise Pular("possível duplicado (mesmo fornecedor, valor e emissão, doc diferente): " + ", ".join(parecidos))


def verificar_estoque(ctx, cred, doc, total):
    if not ctx.tem_nfe or not doc.isdigit():
        return
    if cred["fnes"]:
        r = ctx.smart.linhas("SELECT nfe_fne_cod AS fne, nfe_serie AS serie, nfe_num AS num FROM nfe WHERE nfe_fne_cod IN ("
                             + ",".join("?" * len(cred["fnes"])) + ") AND nfe_num = ?", *cred["fnes"], int(doc))
        if r:
            raise Pular(f"NF {doc} já deu entrada no Estoque (fornecedor {r[0]['fne']}): o compromisso sai de lá")
    elif ctx.nfe_valor:
        r = ctx.smart.linhas("SELECT TOP 3 nfe_fne_cod AS fne FROM nfe WHERE nfe_num = ? AND nfe_vlr_total = ?", int(doc), total)
        if r:
            raise Pular(f"possível entrada no Estoque (NF {doc}, mesmo valor, fornecedor {r[0]['fne']}): confira")


def retencao(ctx, cred):
    """Retenção no cadastro: percentual -> não lança; só indicador S -> decide pelo histórico."""
    perc, ind = ctx.credores.retencoes(cred)
    if perc:
        raise Pular("fornecedor com percentual de retenção no cadastro (" + ", ".join(perc) + "): lance à mão")
    if not ind:
        return None
    total, retido = ctx.credores.historico_retencao(cred["cods"])
    criados = {txt_s(v.get("emp_cod")) for v in (ler_json(arq_emp_criadas(), {}) or {}).values()}
    if total == 0 and any(txt_s(c) in criados for c in cred["cods"]):
        return "fornecedor cadastrado pelo script (padrão da tela: reter IR/PCC = S); lançado sem retenção: confira"
    if total == 0 and cred.get("novo"):
        return "fornecedor cadastrado agora pelo script; lançado sem retenção: confira"
    if total == 0:
        raise Pular("fornecedor marcado com retenção no cadastro (" + ", ".join(ind) + ") e sem compromisso anterior: "
                    "lance o primeiro à mão")
    if retido:
        raise Pular(f"fornecedor com retenção no cadastro e {retido} parcela(s) anteriores com imposto retido: lance à mão")
    return f"cadastro do fornecedor marca {', '.join(ind)}, mas nenhum dos {total} compromissos dele teve retenção: confira"


def obter_pdf(qive, item):
    """PDF a anexar: o DANFE do Qive; senão um DANFE simplificado gerado do XML (guardado em pdf/)."""
    chave = digitos(item["nota"].get("chave")) or nome_seguro(item["nota"]["numero"])
    destino = PASTA / "pdf" / f"{chave}.pdf"
    if destino.exists() and destino.read_bytes()[:4] == b"%PDF":
        b = destino.read_bytes()
        return {"bytes": b, "caminho": str(destino), "origem": "PDF já baixado"}
    pdf, origem = None, None
    if qive is not None and CONFIG["qive"].get("baixar_danfe"):
        pdf = qive.danfe(chave)
        origem = "DANFE do Qive" if pdf else None
    if not pdf:
        try:
            pdf = gerar_danfe(Path(item["xml"]).read_bytes())
        except Exception as e:                       # noqa: BLE001
            raise Pular(f"não consegui gerar o DANFE do XML ({type(e).__name__}: {e})")
        origem = "DANFE simplificado gerado do XML"
    destino.parent.mkdir(parents=True, exist_ok=True)
    destino.write_bytes(pdf)
    return {"bytes": pdf, "caminho": str(destino), "origem": origem}


# ======================================================================== cancelar os lançamentos temporários
_RE_UPD_SET = re.compile(r"^\s*UPDATE\s+(\w+)\s+SET\s+(.*?)\s+WHERE\s+(.*)$", re.I | re.S)
_RE_DATA_LIT = re.compile(r"^'\d{4}-\d{2}-\d{2}( \d{2}:\d{2}(:\d{2}(\.\d+)?)?)?'$")


def _sets(texto):
    """'a = 1, b = 'x, y', c = NULL' -> [('a', '1'), ('b', "'x, y'"), ('c', 'NULL')]"""
    saida, atual, aspas = [], "", False
    for ch in texto:
        if ch == "'":
            aspas = not aspas
        if ch == "," and not aspas:
            saida.append(atual)
            atual = ""
        else:
            atual += ch
    if atual.strip():
        saida.append(atual)
    pares = []
    for p in saida:
        if "=" not in p:
            return None
        k, v = p.split("=", 1)
        pares.append((k.strip().lower(), v.strip()))
    return pares


def padrao_cancelamento(smart, aud):
    """Como a tela cancela um compromisso, aprendido da AUD: os UPDATEs gravados junto com o
    'ipg_status = 'C'' de um cancelamento recente feito pela tela. Devolve [(tabela, [(coluna, regra)])],
    regra = ('fixo', valor) | ('agora',) | ('usuario',) | ('nulo',)."""
    if not aud.ativo:
        raise Erro("A tela não grava auditoria neste banco; sem ela não dá para saber como a tela cancela.")
    linhas = aud._ler(400, "[aud_tipo] <> 'I'")
    da_tela = [a for a in linhas if T(a.get("aud_modulo")).lower() not in (CONFIG["aud_modulo"].lower(), "smart_cpg")]
    canc = [a for a in da_tela if re.search(r"ipg_status\s*=\s*'C'", S(a.get("aud_sqlsyntax")), re.I)]
    if not canc:
        raise Erro("Não achei na auditoria recente nenhum cancelamento feito pela tela (UPDATE ipg ... ipg_status = 'C'). "
                   "Cancele UM compromisso pela tela neste banco e rode de novo.")
    ref = canc[0]
    serie_num = ".".join(T(ref.get("aud_chave")).split(".")[:2])
    quando = ref.get("aud_dthr")
    grupo = [a for a in da_tela if ".".join(T(a.get("aud_chave")).split(".")[:2]) == serie_num
             and (quando is None or a.get("aud_dthr") is None or abs((a["aud_dthr"] - quando).total_seconds()) <= 120)]
    passos, vistos = [], set()
    for a in sorted(grupo, key=lambda x: x.get("aud_num") or 0):
        m = _RE_UPD_SET.match(S(a.get("aud_sqlsyntax")))
        if not m:
            continue
        tabela, pares = m.group(1).lower(), _sets(m.group(2))
        if pares is None or tabela not in ("cpg", "ipg", "mcc"):
            raise Erro(f"Cancelamento da tela com um UPDATE que o script não entende: {S(a.get('aud_sqlsyntax'))[:200]}")
        regras = []
        for col, lit in pares:
            if lit.upper() == "NULL":
                regras.append((col, ("nulo",)))
            elif _RE_DATA_LIT.match(lit):
                regras.append((col, ("agora",)))
            elif _RE_USR.search(col):
                regras.append((col, ("usuario",)))
            elif col.endswith("_status") or col.startswith(tabela + "_ind_"):
                regras.append((col, ("fixo", lit.strip("'"))))
            elif re.fullmatch(r"-?0+(\.0+)?", lit):
                regras.append((col, ("fixo", Decimal(0))))
            else:
                raise Erro(f"No cancelamento a tela grava {tabela}.{col} = {lit}, um valor que o script não sabe "
                           f"reproduzir (compromisso {serie_num}). Cancele pela tela ou mande esse exemplo.")
        assinatura = (tabela, tuple(c for c, _ in regras))
        if assinatura not in vistos:
            vistos.add(assinatura)
            passos.append((tabela, regras))
    if not any(t == "ipg" for t, _ in passos):
        raise Erro("O cancelamento da tela não tem UPDATE na parcela (ipg).")
    return passos, serie_num, ref


def cancelar(args):
    reg = carregar_registro()
    de = para_data(args.de) if args.de else None
    ate = para_data(args.ate) if args.ate else None
    if not any(not v.get("cancelado") for v in reg.values()):
        print(f"Nenhum compromisso deste script para cancelar no banco {CONFIG['banco_permitido']}.")
        return
    smart = Smart(conectar())
    conferir_pendentes(smart, reg)
    alvos = {k: v for k, v in reg.items() if not v.get("cancelado")
             and (de is None or para_data(v.get("emissao")) >= de) and (ate is None or para_data(v.get("emissao")) <= ate)}
    if not alvos:
        print("Nenhum compromisso deste script para cancelar" + (" nesse período." if de or ate else "."))
        smart.con.close()
        return
    usuario = validar_usuario(smart, args.usuario)
    aud = Auditoria(smart, int(CONFIG["funcao_auditoria"]))
    passos, exemplo, _ = padrao_cancelamento(smart, aud)
    print(f"\nComo a tela cancela (aprendido do cancelamento {exemplo} na auditoria):")
    for t, regras in passos:
        print(f"   UPDATE {t} SET " + ", ".join(f"{c} = " + {"nulo": "NULL", "agora": "<agora>", "usuario": "<usuário>"}.get(r[0], repr(r[1] if len(r) > 1 else ""))
                                       for c, r in regras))
    lista = []
    for chave, v in alvos.items():
        serie, num = (int(x) for x in v["compromisso"].split("."))
        ips = smart.linhas("SELECT ipg_parc AS parc, ipg_status AS st, ipg_bcp_num AS bcp FROM ipg "
                           "WHERE ipg_cpg_serie = ? AND ipg_cpg_num = ?", serie, num)
        if not ips:
            print(f"   {v['compromisso']}: não existe mais no Smart (ignorado)")
            continue
        if any(T(p["st"]) == "P" or p["bcp"] is not None for p in ips):
            print(f"   {v['compromisso']}: tem parcela PAGA/baixada; não cancelo (veja pela tela)")
            continue
        if all(T(p["st"]) == "C" for p in ips):
            v["cancelado"] = "já estava cancelado no Smart"
            continue
        lista.append((chave, v, serie, num, [p["parc"] for p in ips if T(p["st"]) != "C"]))
    smart.rollback()
    gravar_json(arq_registro(), reg)
    if not lista:
        print("Nada a cancelar.")
        return
    total = sum(D(v.get("valor") or 0) for _, v, *_ in lista)
    print(f"\n{len(lista)} compromisso(s) para CANCELAR no banco {CONFIG['banco_permitido']} (R$ {moeda(total)}):")
    for _, v, *_ in lista[:30]:
        print(f"   {v['compromisso']:<12} NF {v.get('nf', ''):<10} R$ {moeda(D(v.get('valor') or 0)):>12}  {S(v.get('fornecedor'))[:40]}")
    if len(lista) > 30:
        print(f"   ... e mais {len(lista) - 30}")
    if args.simular:
        print("\n(simulação: nada foi cancelado)")
        return
    if input("\nDigite SIM para cancelar: ").strip().upper() != "SIM":
        print("Nada foi cancelado.")
        return
    ok = 0
    for chave, v, serie, num, parcelas in lista:
        try:
            agora = agora_seg()
            for tabela, regras in passos:
                valores = {c: (None if r[0] == "nulo" else agora if r[0] == "agora" else usuario if r[0] == "usuario" else r[1])
                           for c, r in regras}
                alvos_t = [(f"ipg_cpg_serie = {serie} AND ipg_cpg_num = {num} AND ipg_parc = {p}",
                            "UPDATE ipg SET {} WHERE ipg_cpg_serie = ? AND ipg_cpg_num = ? AND ipg_parc = ?", (serie, num, p),
                            f"{serie}.{num}.{p}") for p in parcelas] if tabela == "ipg" else \
                    [(f"cpg_serie = {serie} AND cpg_num = {num}", "UPDATE cpg SET {} WHERE cpg_serie = ? AND cpg_num = ?",
                      (serie, num), f"{serie}.{num}")] if tabela == "cpg" else \
                    [(f"mcc_cpg_serie = {serie} AND mcc_cpg_num = {num} AND mcc_tipo = 'P'",
                      "UPDATE mcc SET {} WHERE mcc_cpg_serie = ? AND mcc_cpg_num = ? AND mcc_tipo = 'P'", (serie, num), f"{serie}.{num}")]
                for where_txt, sql, ps, chave_aud in alvos_t:
                    smart.executar(sql.format(", ".join(f"{c} = ?" for c in valores)), *valores.values(), *ps)
                    a = aud.linha_update(tabela, chave_aud, valores, where_txt, usuario)
                    if a is not None:
                        aud.numerar_e_guardar(a, True, lambda t, x: smart.inserir(t, x))
            st = smart.linhas("SELECT COUNT(*) AS n FROM ipg WHERE ipg_cpg_serie = ? AND ipg_cpg_num = ? AND ISNULL(ipg_status, '') <> 'C'",
                              serie, num)
            if st and st[0]["n"]:
                raise Erro("depois do UPDATE ainda há parcela não cancelada; desfeito")
            smart.commit()
            v["cancelado"] = f"{agora.isoformat()} por {usuario}"
            gravar_json(arq_registro(), reg)
            ok += 1
            print(f"   CANCELADO {v['compromisso']}")
        except Exception as e:                       # noqa: BLE001
            smart.rollback()
            print(f"   ERRO {v['compromisso']}: {e}")
    print(f"\nCancelados: {ok} de {len(lista)}")
    smart.con.close()


# ======================================================================== fluxo principal
def baixar_do_qive(qive, de, ate):
    """NF-e recebidas no período (data de emissão de --de a --ate), com o XML guardado em xml/."""
    desde = de - timedelta(days=int(CONFIG["qive"].get("dias_antes") or 0))
    ate_qive = min(date.today(), ate + timedelta(days=int(CONFIG["qive"].get("dias_depois") or 0)))
    print(f"\n== Qive: NF-e emitidas de {dma(de)} a {dma(ate)} (que chegaram no Qive de {dma(desde)} a {dma(ate_qive)}) ==")
    pasta_xml = PASTA / "xml"
    pasta_xml.mkdir(parents=True, exist_ok=True)
    itens, fora, ilegiveis, total = [], 0, 0, 0
    for chave, conteudo in qive.recebidas(desde, ate_qive):
        total += 1
        try:
            n = ler_nfe(conteudo)
        except ET.ParseError:
            n = None
        if n is None:
            ilegiveis += 1
            continue
        emissao = para_data(n["emissao"])
        if not emissao or not (de <= emissao <= ate):
            fora += 1
            continue
        arq = pasta_xml / f"{digitos(n['chave']) or chave or nome_seguro(n['numero'])}.xml"
        arq.write_bytes(conteudo)
        itens.append({"nota": n, "xml": str(arq)})
        if total % 200 == 0:
            print(f"   {total} notas lidas...")
    print(f"   {total} nota(s) no Qive; {len(itens)} emitida(s) de {dma(de)} a {dma(ate)}"
          + (f"; {fora} fora do período" if fora else "") + (f"; {ilegiveis} sem XML de NF-e" if ilegiveis else ""))
    return itens


def carregar_registro():
    """Compromissos lançados por este script NO BANCO EM USO. Lançamentos de outro banco que
    estejam no arquivo antigo (único) são levados para o arquivo do banco deles."""
    antigo = PASTA / "qive_lancados.json"
    todos = ler_json(antigo, {}) or {}
    fora = {k: v for k, v in todos.items()
            if isinstance(v, dict) and T(v.get("banco")).lower() not in ("", BANCO_PADRAO)}
    if fora:
        por_banco = defaultdict(dict)
        for k, v in fora.items():
            por_banco[T(v["banco"]).lower()][k] = v
        for banco, itens in por_banco.items():
            arq = PASTA / f"qive_lancados_{nome_seguro(banco)}.json"
            atual = ler_json(arq, {}) or {}
            for k, v in itens.items():
                atual.setdefault(k, v)
            gravar_json(arq, atual)
        gravar_json(antigo, {k: v for k, v in todos.items() if k not in fora})
        print(f"   registro: {len(fora)} lançamento(s) de outro banco separados em arquivo próprio")
    return ler_json(arq_registro(), {}) or {}


def conferir_pendentes(smart, registro):
    """O lançamento é anotado no registro ANTES do commit (marcado 'pendente') e confirmado depois.
    Se o script caiu no meio, aqui se confere no Smart: existe -> confirma; não existe -> tira."""
    mudou = False
    for chave, v in list(registro.items()):
        if not isinstance(v, dict) or not v.get("pendente"):
            continue
        achou = False
        try:
            serie, num = (int(x) for x in str(v.get("compromisso")).split("."))
            r = smart.linhas("SELECT cpg_doc AS doc, cpg_cic_rg AS cic FROM cpg WHERE cpg_serie = ? AND cpg_num = ?",
                             serie, num)
            achou = bool(r) and doc_normal(r[0]["doc"]) == doc_normal(v.get("nf")) \
                and digitos(r[0]["cic"]) == digitos(v.get("cnpj"))
        except ValueError:
            pass
        if achou:
            v.pop("pendente", None)
            print(f"   registro: {v.get('compromisso')} (NF {v.get('nf')}) estava pendente e existe no Smart: confirmado")
        else:
            del registro[chave]
            print(f"   registro: NF {v.get('nf')} estava pendente e não foi gravada no Smart: retirada do registro")
        mudou = True
    if mudou:
        gravar_json(arq_registro(), registro)


def rodar(args):
    de, ate = para_data(args.de), para_data(args.ate)
    if not de or not ate or de > ate:
        sys.exit("Informe o período: --de dd/mm/aaaa --ate dd/mm/aaaa")
    gravar = not args.simular
    if not cnpj_valido(CONFIG.get("cnpj_hospital")):
        sys.exit("Ponha o CNPJ do hospital (\"cnpj_hospital\") no smart_qive.config.json.")
    PASTA.mkdir(parents=True, exist_ok=True)
    qive = Qive()
    itens = baixar_do_qive(qive, de, ate)
    registro = carregar_registro()
    smart = Smart(conectar())
    conferir_pendentes(smart, registro)
    print("\n== Preparando (lendo o padrão da tela no banco; não grava nada aqui) ==")
    ctx = Contexto(smart, args.usuario, registro, gravar)
    setor, conta, origem_sc = ctx.destino()
    print(f"   Id. {CONFIG['cartao_id']} = {ctx.fixos.get('cpg_cpi_cod')} | forma de pagamento {CONFIG['forma_pagamento']} = "
          f"{ctx.fixos.get('cpg_tpg_cod')} | Pag. {ctx.fixos.get('cpg_pagamento')} | conta {ctx.fixos.get('cpg_ccr_banco')}")
    print(f"   Classe {ctx.cfo} {ctx.cfos[ctx.cfo]['nome']} | setor {setor} conta {conta} ({origem_sc})")
    print(f"   Competência: {ctx.competencia} ({ctx.competencia_origem}) | auditoria: {ctx.auditoria.descricao}")
    print(f"   Anexo: {ctx.anexo.descricao}")
    if ctx.doc_zeros:
        print("   Documento: completado com zeros à esquerda até 15 caracteres (como a tela faz neste banco)")
    for a in ctx.modelo.avisos + ctx.padrao.avisos + ctx.auditoria.avisos + ctx.anexo.avisos:
        print("   aviso: " + a)
    smart.rollback()
    ml = notas_do_mercado_livre()
    print(f"\n== {'LANÇANDO' if gravar else 'SIMULAÇÃO (nada é gravado)'}: {len(itens)} nota(s) ==")
    vistas, relatorio, cont = set(), [], Counter()
    for item in sorted(itens, key=lambda i: (i["nota"]["emissao"], i["nota"]["numero"])):
        n = item["nota"]
        rot = f"NF {n['numero']} {n['emitente']['nome'][:35]} ({dma(para_data(n['emissao']))}, R$ {moeda(n['totais']['nota'])})"
        linha = {"chave": n.get("chave"), "nf": n["numero"], "emissao": dma(para_data(n["emissao"])),
                 "fornecedor": n["emitente"]["nome"], "cnpj": cnpj_formatado(n["emitente"]["cnpj"]),
                 "valor": f"{D(n['totais']['nota']):.2f}", "situacao": "", "compromisso": "", "parcelas": "", "motivo": ""}
        try:
            base = checar_nota(ctx, item, registro, vistas, ml)
            avisos = list(base["avisos"])
            sem_cadastro, rf, r = base["cred"] is None, None, None
            if sem_cadastro:
                if not CONFIG.get("cadastrar_fornecedor"):
                    raise Pular(f"fornecedor {cnpj_formatado(base['cnpj'])} não cadastrado no Smart")
                print(f"   {rot}: fornecedor não cadastrado, consultando o CNPJ...")
                rf = consultar_receita_ativa(base["cnpj"], n["emitente"]["nome"])
            else:
                r = retencao(ctx, base["cred"])
            cl = validar_classe(ctx, avisos)
            pdf = obter_pdf(qive, item)
            smart.rollback()            # daqui para baixo é uma transação só: fornecedor (se novo) + compromisso
            info_emp = None
            try:
                if sem_cadastro:
                    cod, desc, info_emp = cadastrar_fornecedor(ctx, base["cnpj"], rf, gravar)
                    avisos.append(f"fornecedor {'CADASTRADO' if gravar else 'seria cadastrado'} agora: emp_cod {cod} {desc}")
                    base["cred"] = ctx.credores.buscar(base["cnpj"]) or {"cod": cod, "cods": [cod], "razao": maiusculo_sem_acento(
                        n["emitente"]["nome"]), "fnes": [], "cct": None, "linha": {}}
                    base["cred"]["novo"] = True
                    r = retencao(ctx, base["cred"])
                if r:
                    avisos.append(r)
                agora = agora_seg()
                serie = agora.year - 1900 if ctx.modelo.serie_por_ano else ctx.modelo.serie
                refe = base["emissao"] if ctx.competencia == "E" else date.today()
                doc = base["doc"].zfill(15) if ctx.doc_zeros and base["doc"].isdigit() else base["doc"]
                novo = {"serie": serie, "num": None, "agora": agora, "emissao": base["emissao"], "emp_cod": base["cred"]["cod"],
                        "emp_cct": base["cred"].get("cct"), "cnpj": base["cnpj"], "credor": base["cred"]["razao"][:ctx.lim_credor],
                        "razao": base["cred"]["razao"], "doc": doc,
                        "competencia": competencia_de(refe, ctx.modelo.cpg.get("cpg_yymm_competencia")),
                        "obs": maiusculo_sem_acento(montar_obs(n["itens"]))[:255], "parcelas": base["parcelas"],
                        "total": base["total"], "classe": cl, "pdf": pdf, "chave": base["chave"]}
                linha["parcelas"] = "; ".join(f"{p['parc']}) {dma(p['venc'])} R$ {moeda(p['valor'])}" for p in base["parcelas"])
                lancar(ctx, novo, gravar)
                comp = f"{novo['serie']}.{novo['num']}"
                if gravar:
                    # anota ANTES do commit (pendente); se cair no meio, a próxima execução confere no Smart
                    registro[base["chave"]] = {"compromisso": comp, "nf": base["doc"], "cnpj": base["cnpj"],
                                               "fornecedor": base["cred"]["razao"], "emissao": base["emissao"].isoformat(),
                                               "valor": str(base["total"]), "parcelas": len(base["parcelas"]),
                                               "quando": agora.isoformat(), "usuario_smart": ctx.usuario,
                                               "banco": CONFIG["banco_permitido"], "pdf": pdf["origem"], "cancelado": None,
                                               "pendente": True}
                    gravar_json(arq_registro(), registro)
                    smart.commit()
                else:
                    smart.rollback()
            except Exception:
                smart.rollback()
                if sem_cadastro:
                    ctx.credores.por_cnpj.pop(digitos(base["cnpj"]), None)
                if registro.get(base["chave"], {}).get("pendente"):
                    del registro[base["chave"]]
                    gravar_json(arq_registro(), registro)
                raise
            if gravar:
                ctx.criados.add(comp)
                registro[base["chave"]].pop("pendente", None)
                gravar_json(arq_registro(), registro)
                if info_emp:
                    reg_emp = ler_json(arq_emp_criadas(), {}) or {}
                    reg_emp[digitos(base["cnpj"])] = info_emp
                    gravar_json(arq_emp_criadas(), reg_emp)
            if sem_cadastro:
                cont["fornecedor_cadastrado"] += 1
            linha.update(situacao="LANÇADA" if gravar else "SERIA LANÇADA", compromisso=comp if gravar else f"{serie}.(próximo)",
                         motivo="; ".join(avisos))
            cont["lancada" if gravar else "seria"] += 1
            print(f"   {'LANÇADA' if gravar else 'OK    '} {rot} -> {comp if gravar else 'compromisso ' + str(serie) + '.' + str(novo['num'])}"
                  f" | {len(base['parcelas'])} parcela(s) | {pdf['origem']}" + (f" | {'; '.join(avisos)}" if avisos else ""))
        except Conferir as e:
            smart.rollback()
            linha.update(situacao="CONFERIR", motivo=str(e))
            cont["conferir"] += 1
            print(f"   CONFERIR {rot}: {e}")
        except Pular as e:
            smart.rollback()
            linha.update(situacao="FORA", motivo=str(e))
            cont["fora"] += 1
            print(f"   fora    {rot}: {e}")
        except Erro as e:
            smart.rollback()
            linha.update(situacao="ERRO", motivo=str(e))
            cont["erro"] += 1
            print(f"   ERRO    {rot}: {e}")
        relatorio.append(linha)
    arq = PASTA / f"relatorio_qive_{datetime.now():%Y%m%d_%H%M%S}.csv"
    with open(arq, "w", newline="", encoding="utf-8-sig") as f:
        w = csv.DictWriter(f, fieldnames=list(relatorio[0].keys()) if relatorio else ["situacao"], delimiter=";")
        w.writeheader()
        w.writerows(relatorio)
    print(f"\nResumo: {len(itens)} nota(s) no período | " + (f"lançadas {cont['lancada']}" if gravar else f"seriam lançadas {cont['seria']}")
          + f" | CONFERIR (não lançadas) {cont['conferir']} | fora {cont['fora']} | erro {cont['erro']}"
          + (f" | fornecedores cadastrados {cont['fornecedor_cadastrado']}" if cont["fornecedor_cadastrado"] else ""))
    print(f"Relatório: {arq}")
    smart.con.close()


def validar_classe(ctx, avisos):
    """Classe 322 + setor/conta (a conta contábil da CFO pode fixar o setor)."""
    cfo = ctx.cfo
    info, m = ctx.cfos[cfo], ctx.modelo
    if m.regra_cct[0] == "cfo":
        cct = info["cct"]
    elif m.regra_cct[0] == "nulo":
        cct = None
    else:
        cct = m.regra_cct[1] if cfo == m.cfo else info["cct"]
    setor, conta, _ = ctx.destino()
    cc = ctx.cct(cct)
    if cc and T(cc.get("cct_str_cod")):
        fixo = T(cc["cct_str_cod"])
        if setor and setor.upper() != fixo.upper():
            avisos.append(f"setor trocado para {fixo}: a conta contábil {cct} da CFO {cfo} exige esse setor")
        setor = fixo
    s = ctx.setor(setor)
    if not s:
        raise Erro(f"setor {setor or '(vazio)'} não existe ou está inativo (CONFIG['setor'])")
    c = ctx.conta(conta)
    if not c:
        raise Erro(f"conta corrente {conta or '(vazia)'} não existe ou está inativa (CONFIG['conta'])")
    return {"cfo": cfo, "nome": info["nome"], "tipo": info["tipo"], "cct": cct, "setor": s[0], "setor_nome": s[1],
            "conta": c[0], "conta_nome": c[1]}


def listar(args):
    reg = carregar_registro()
    if not reg:
        print("Nenhum compromisso lançado por este script ainda.")
        return
    print(f"{'compromisso':<12} {'emissão':<10} {'NF':<10} {'valor':>12}  {'fornecedor':<35} situação")
    for chave, v in sorted(reg.items(), key=lambda kv: kv[1].get("compromisso", "")):
        print(f"{v.get('compromisso', ''):<12} {v.get('emissao', '')[:10]:<10} {v.get('nf', ''):<10} {v.get('valor', ''):>12}  "
              f"{S(v.get('fornecedor'))[:35]:<35} "
              f"{'CANCELADO ' + S(v['cancelado']) if v.get('cancelado') else 'pendente (confere na próxima execução)' if v.get('pendente') else 'registrado'}")


def main():
    for f in (sys.stdout, sys.stderr):
        try:
            f.reconfigure(errors="replace")
        except (AttributeError, ValueError):
            pass
    carregar_config()
    ap = argparse.ArgumentParser(description="Lança no Smart as NF-e recebidas que estão no Qive (compromissos temporários).")
    ap.add_argument("--de", help="emissão a partir de (dd/mm/aaaa)")
    ap.add_argument("--ate", help="emissão até (dd/mm/aaaa)")
    ap.add_argument("--usuario", help="login do Smart de quem lança (ex.: SEU_LOGIN)")
    ap.add_argument("--simular", action="store_true", help="não grava nada; só mostra o que faria")
    ap.add_argument("--cancelar", action="store_true", help="cancela os compromissos lançados por este script")
    ap.add_argument("--listar", action="store_true", help="lista os compromissos lançados por este script")
    ap.add_argument("--liberar-banco", metavar="NOME", help="permite rodar em outro banco (ex.: o de produção)")
    args = ap.parse_args()
    if args.liberar_banco:
        CONFIG["banco_permitido"] = args.liberar_banco.strip()
        print(f"ATENÇÃO: rodando no banco {CONFIG['banco_permitido']} (liberado na linha de comando).")
    try:
        if args.listar:
            listar(args)
        elif args.cancelar:
            if not args.usuario:
                sys.exit("Informe --usuario")
            cancelar(args)
        else:
            if not args.usuario:
                sys.exit("Informe --usuario (login do Smart de quem lança)")
            rodar(args)
    except Erro as e:
        sys.exit(f"\nPAROU: {e}")


if __name__ == "__main__":
    main()
