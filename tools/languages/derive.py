"""
Makes Modal's regional languages from their base language (src/Modal/Languages):

    es-ES -> es-US    Spanish (United States)
    fr-FR -> fr-CA    French (Canada)
    de-DE -> de-AT    German (Austria)
    de-DE -> de-CH    German (Switzerland)
    pt-BR -> pt-PT    Portuguese (Portugal)
    sv-SE -> sv-FI    Swedish (Finland)

Each derived file is the base file with the words that differ replaced (whole words, keeping capitals), a few texts
written out in full where a word swap isn't enough, and the region's own rules (Swiss German has no ß, Quebec French
has no space before ? ! ;, Portugal says "a instalar" where Brazil says "instalando"). The derived files are written
over: change the base file or the rules here, never the derived ones, and run this again:

    python -I tools/languages/derive.py
"""

import re
import sys
from pathlib import Path

LANGUAGES = Path(__file__).resolve().parents[2] / "src" / "Modal" / "Languages"


def words(pairs):
    """{word: replacement}, also with a capital first letter."""
    out = {}
    for a, b in pairs.items():
        out[a] = b
        out[a[:1].upper() + a[1:]] = b[:1].upper() + b[1:]
    return out


# ------------------------------------------------------------ Spanish (United States)
ES_US = {
    "words": words({
        "añadir": "agregar", "añade": "agrega", "añades": "agregas", "añadas": "agregues", "añadido": "agregado",
        "añadida": "agregada", "añadidos": "agregados", "añadidas": "agregadas", "añadirla": "agregarla",
        "añadirlo": "agregarlo", "añadiendo": "agregando",
        "pulsa": "presiona", "pulsas": "presionas", "pulsar": "presionar",
        "conseguir": "obtener", "conseguirla": "obtenerla", "consigue": "obtiene",
        "rellenar": "llenar", "rellena": "llena", "ratón": "mouse", "cortafuegos": "firewall",
        "patata": "papa", "vídeo": "video", "Ajustes": "Configuración",
        "ordenador": "computadora", "móvil": "celular", "coger": "tomar", "fichero": "archivo",
    }),
    "phrases": {
        "un ajuste": "una opción", "Ningún ajuste coincide": "Ninguna opción coincide",
        "centro educativo": "escuela", "Buscar un ajuste": "Buscar una opción",
        # The Americas say what happened in the simple past
        "No se ha podido": "No se pudo", "No se han podido": "No se pudieron", "ha fallado": "falló",
        "Se ha copiado": "Se copió", "Modal ha olvidado": "Modal olvidó",
    },
    "rules": [(r"(\d) %", r"\1%")],  # 130 %, as Spain writes it; 130% in the Americas
    "texts": {},
}

# ------------------------------------------------------------ French (Canada)
FR_CA = {
    "words": words({"box": "routeur", "uniquement": "seulement"}),
    "phrases": {"Open source": "Code source ouvert", "open source": "code source ouvert"},
    # Quebec: no space before ? ! ; (one before : stays)
    "rules": [(r" ([?!;])", r"\1")],
    "texts": {},
}

# ------------------------------------------------------------ German (Austria)
DE_AT = {
    "words": words({"Kartoffel": "Erdapfel", "Januar": "Jänner", "Tüte": "Sackerl", "Treppe": "Stiege"}),
    "phrases": {},
    "rules": [],
    "texts": {},
}

# ------------------------------------------------------------ German (Switzerland)
DE_CH = {
    "words": {},
    "phrases": {},
    "rules": [("ß", "ss"), ("„", "«"), ("“", "»")],
    "texts": {},
}

# ------------------------------------------------------------ Swedish (Finland)
# Finland's Swedish writes an app's words the way Sweden's does; its own words go here as they come up.
SV_FI = {
    "words": words({"semester": "ledighet", "mobil": "mobiltelefon", "dagis": "daghem"}),
    "phrases": {},
    "rules": [],
    "texts": {},
}

# ------------------------------------------------------------ Portuguese (Portugal)
# Words where Brazil's gerund-looking ending isn't a gerund
NOT_GERUNDS = {"quando", "comando", "comandos", "bando", "mando", "brando", "vindo", "bem-vindo", "lindo", "fundo",
               "segundo", "mundo", "entendo", "grande", "Quando", "Comando", "Bem-vindo"}

PT_PT = {
    "words": words({
        "arquivo": "ficheiro", "arquivos": "ficheiros", "tela": "ecrã", "telas": "ecrãs", "usuário": "utilizador",
        "usuários": "utilizadores", "baixar": "transferir", "baixe": "transfira", "baixado": "transferido",
        "baixados": "transferidos", "baixa": "transfere", "download": "transferência", "downloads": "transferências",
        "configurações": "definições", "configuração": "definição", "salvar": "guardar", "salve": "guarde",
        "salvo": "guardado", "salvos": "guardados", "salva": "guardada", "salvas": "guardadas", "salvando": "a guardar",
        "excluir": "eliminar", "exclui": "elimina", "excluída": "eliminada", "excluído": "eliminado",
        "registro": "registo", "registros": "registos", "registrar": "registar", "contato": "contacto",
        "equipe": "equipa", "mouse": "rato", "celular": "telemóvel", "fato": "facto", "time": "equipa",
        "ônibus": "autocarro", "gerenciar": "gerir", "gerencie": "gira", "gerenciador": "gestor",
        "esportes": "desportos", "trem": "comboio", "geladeira": "frigorífico", "café da manhã": "pequeno-almoço",
        "econômico": "económico", "gênero": "género", "acadêmico": "académico", "anônimo": "anónimo",
        "registrado": "registado", "tênis": "ténis", "planejar": "planear", "time": "equipa",
        "batata": "batata", "cardápio": "menu", "grama": "relva", "xícara": "chávena",
        "salvam": "guardam", "compartilhar": "partilhar", "compartilha": "partilha", "cinza": "cinzento",
    }),
    # Before the words: where a swap changes a noun's gender, its article changes with it ("a tela" -> "o ecrã")
    "phrases": {
        "Fazer login": "Iniciar sessão", "fazer login": "iniciar sessão", "Faça login": "Inicie sessão",
        "faça login": "inicie sessão", "Não conectado": "Sessão não iniciada",
        "a sua tela": "o seu ecrã", "esta tela": "este ecrã", "as telas": "os ecrãs", "quais telas são usadas": "que ecrãs são usados",
        "dos downloads": "das transferências", "um aplicativo": "uma aplicação", "em cinza": "a cinzento",
        "sem configuração": "sem configuração",
        "da tela cheia": "do ecrã inteiro", "Tela cheia": "Ecrã inteiro",
    },
    "rules": [],
    "texts": {
        "Sign out": "Terminar sessão",
        "Not signed in": "Sessão não iniciada",
        "Ready to use, no setup needed.": "Pronto a usar, sem configuração.",
        # Importing from Prism Launcher
        "Copies of the instances you have there":
            "Cópias das instâncias que lá tem",
        "Modal didn't find Prism Launcher's instances. If it's a portable copy or keeps them somewhere else, choose its folder.":
            "O Modal não encontrou as instâncias do Prism Launcher. Se for uma versão portátil ou se estiverem noutro sítio, escolha a pasta dele.",
        "Modal copies the ones you pick, with their worlds, mods and settings. Prism Launcher keeps its own. Its groups become categories.":
            "O Modal copia as que escolher, com os mundos, mods e definições delas. O Prism Launcher fica com as dele. Os grupos dele passam a categorias.",
        "Modal copies the ones you pick, with their worlds, mods and settings. Prism Launcher keeps its own.":
            "O Modal copia as que escolher, com os mundos, mods e definições delas. O Prism Launcher fica com as dele.",
        "Working out how much space they need":
            "A calcular o espaço necessário",
        "It needs {0}, and there's room for {1}. Free up some space first.":
            "Precisa de {0}, e há espaço para {1}. Liberte espaço primeiro.",
        "They need {0}, and there's room for {1}. Pick fewer, or free up some space first.":
            "Precisam de {0}, e há espaço para {1}. Escolha menos ou liberte espaço primeiro.",
        "It needs {0}, and the disk is full. Free up some space first.":
            "Precisa de {0}, e o disco está cheio. Liberte espaço primeiro.",
        "They need {0}, and the disk is full. Pick fewer, or free up some space first.":
            "Precisam de {0}, e o disco está cheio. Escolha menos ou liberte espaço primeiro.",
        "All of them need {0}, and there's room for {1}. Pick the ones you want.":
            "Todas juntas precisam de {0}, e há espaço para {1}. Escolha as que quer.",
        "All of them need {0}, and the disk is full. Pick the ones you want.":
            "Todas juntas precisam de {0}, e o disco está cheio. Escolha as que quer.",
        "The new copy is named {0}.":
            "A nova cópia chama-se {0}.",
        "It's named {0} in Modal.":
            "No Modal, chama-se {0}.",
        "changes to its version files":
            "alterações nos ficheiros de versão dela",
        "the linked folder {0}":
            "a pasta ligada {0}",
        "the linked file {0}":
            "o ficheiro ligado {0}",
        "{0:n} linked folders and files":
            "{0} pastas e ficheiros ligados",
        "{0:n} linked folders":
            "{0} pastas ligadas",
        "{0:n} linked files":
            "{0} ficheiros ligados",
        "the sign-ins in {0}":
            "os inícios de sessão em {0}",
        "{0:n} files with sign-ins":
            "{0} ficheiros com inícios de sessão",
        "Its game folder is a link to another place.":
            "A pasta do jogo dela é uma ligação para outro sítio.",
        "The copying goes on while you take the rest of the tour, and after it.":
            "A cópia continua durante o resto do tour, e depois dele.",
        "You'll find them on the Instances page after the tour. Prism Launcher still has its own.":
            "Depois do tour, encontra-as na página Instâncias. O Prism Launcher continua com as dele.",
        "Nothing was copied. You can try again now, or later from New on the Instances page.":
            "Nada foi copiado. Pode tentar de novo agora, ou depois em Novo na página Instâncias.",
        "Modal found {0:n} instances in Prism Launcher. It copies the ones you pick, with their worlds, mods and settings, and Prism Launcher keeps its own.":
            "O Modal encontrou {0} instâncias no Prism Launcher. Copia as que escolher, com os mundos, mods e definições delas, e o Prism Launcher fica com as dele.",
        "A world changed while it was being copied. Close the game, then try again.":
            "Um mundo mudou enquanto estava a ser copiado. Feche o jogo e tente de novo.",
        "{0} is still being copied. Try again when it's done.":
            "{0} ainda está a ser copiada. Tente de novo quando terminar.",
    },
}


def gerunds(text):
    """Brazil's "instalando" is Portugal's "a instalar"."""
    def swap(m):
        word = m.group(0)
        if word in NOT_GERUNDS or len(word) < 6:
            return word
        stem, ending = word[:-4], word[-4:].lower()
        verb = {"ando": "ar", "endo": "er", "indo": "ir"}.get(ending)
        if verb is None:
            return word
        if word[0].isupper():
            return "A " + stem[0].lower() + stem[1:] + verb
        return "a " + stem + verb
    return re.sub(r"[A-Za-zÀ-ÿ-]+(?:ando|endo|indo)\b", swap, text)


def possessives(text):
    """Brazil's "seu PC" is Portugal's "o seu PC" (after "do", "no"… it already has its article)."""
    articles = {"seu": "o", "sua": "a", "seus": "os", "suas": "as"}
    def swap(m):
        before, word = m.group(1), m.group(2)
        after = text[m.end():m.end() + 1]
        if after == "" or after in ".,;:!?)":  # after its noun ("uma chave sua"): no article
            return m.group(0)
        if re.search(r"\b(o|a|os|as|do|da|dos|das|no|na|nos|nas|ao|à|aos|às|pelo|pela|pelos|pelas|num|numa)\s+$", before, re.I):
            return m.group(0)
        article = articles[word.lower()]
        if word[0].isupper():
            return before + article.upper()[0] + article[1:] + " " + word.lower()
        return before + article + " " + word
    return re.sub(r"(^|.*?\s)(Seus|Suas|Seu|Sua|seus|suas|seu|sua)\b", swap, text)


def apply(text, rules, english):
    if english in rules["texts"]:
        return rules["texts"][english]
    for a, b in sorted(rules["phrases"].items(), key=lambda p: -len(p[0])):
        text = text.replace(a, b)
    if rules["words"]:
        pattern = r"(?<![\w-])(" + "|".join(sorted(map(re.escape, rules["words"]), key=len, reverse=True)) + r")(?![\w-])"
        text = re.sub(pattern, lambda m: rules["words"][m.group(1)], text)
    for a, b in rules["rules"]:
        text = re.sub(a, b, text)
    if rules is PT_PT:
        text = possessives(gerunds(text))
    return text


DERIVED = [
    ("es-ES", "es-US", "Spanish (United States)", ES_US),
    ("fr-FR", "fr-CA", "French (Canada)", FR_CA),
    ("de-DE", "de-AT", "German (Austria)", DE_AT),
    ("de-DE", "de-CH", "German (Switzerland)", DE_CH),
    ("pt-BR", "pt-PT", "Portuguese (Portugal)", PT_PT),
    ("sv-SE", "sv-FI", "Swedish (Finland)", SV_FI),
]


def main():
    for base, code, name, rules in DERIVED:
        source = LANGUAGES / f"{base}.tsv"
        if not source.exists():
            print(f"skipped {code}: no {source.name}")
            continue
        out = [f"# Modal's texts in {name}. MADE BY tools/languages/derive.py FROM {base}.tsv: change that file or the",
               "# script's rules, then run it again (python -I tools/languages/derive.py); changes here are written over."]
        changed = 0
        for line in source.read_text(encoding="utf-8").splitlines():
            if line.startswith("#") or "\t" not in line:
                if not line.startswith("# Modal's texts") and not line.startswith("# shows it") and not line.startswith("# Brand"):
                    out.append(line)
                continue
            english, text = line.split("\t", 1)
            derived = apply(text, rules, english)
            changed += derived != text
            out.append(f"{english}\t{derived}")
        (LANGUAGES / f"{code}.tsv").write_text("\n".join(out) + "\n", encoding="utf-8")
        print(f"{code}: {changed} of its texts differ from {base}")


if __name__ == "__main__":
    sys.exit(main())
