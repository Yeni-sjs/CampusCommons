"""PDF-grounded liar game API for the CampusCommons Unity client."""
import io
import json
import logging
import os
import re
import secrets
import unicodedata
import urllib.error
import urllib.request
from dataclasses import dataclass, field
from threading import Lock
from time import perf_counter

from fastapi import FastAPI, File, HTTPException, UploadFile
from pydantic import BaseModel, Field
from pypdf import PdfReader
from pypdf.errors import DependencyError, PdfReadError

app = FastAPI(title="CampusCommons Unity Liar Game", openapi_url=None)
MAX_UPLOAD = 40 * 1024 * 1024
MAX_CONCEPTS = 18
NAMES = ['지민', '서준', '하린', '도윤', '수아', '민재']
PERSONAS = [
    "핵심 조건부터 담백하게 짚어 줘.",
    "친구한테 조건과 결과를 짧게 이어서 말해.",
    "어려운 말 대신 핵심 원리를 짧게 풀어 줘.",
    "PDF에서 뒷받침하는 사례를 가볍게 꺼내 봐.",
    "어떤 조건에서 성립하는지 짚어 줘.",
    "실제로 뭐가 달라지는지 일상적인 말로 들려줘.",
]
# These are document functions, not subject-area vocabulary. A multiword topic is
# excluded only if every word is editorial (e.g. "핵심 원리" but not "불확정성 원리").
EDITORIAL_WORDS = frozenset("""
    개념 설명 정의 내용 개요 정리 요약 참고 심화 안내 주의 주의할 점 비교 차이 원리 표 항목
    핵심 주요 대표 기본 일반적 일반 필요 필수 권장 추천 제시어 후보 조합 선택 방법 사용 설치
    입력 출력 삽입 삭제 위치 설계 방식 처리 순서 사례 예시 예제 시험 테스트 자료 기준 확인
    검증 요구 조건 단계 과정 목표 목차 차례 소개 추가 결론 풀이 실습 연습 문제 한글 문서
    특징 최악의 최선의 평균의 경우 결과 관찰 작성 준비 절차 체크 요구사항 있습니다 합니다
    됩니다 해당 그것 이 그 본 모든 각 단순 주로 일반적으로 AI NPC PDF
    overview introduction summary glossary guide notes chapter section description definition
    key core basic overview main concepts concept comparison compare differences difference
    example examples instructions procedure method usage how to use requirements condition
    conditions worst best case expected result reference references page sample test exercises
    input output insert delete setup conclusion analysis note contents and or the a an
""".casefold().split())
HEADING_PREFIX = re.compile(r"^(?:[•●▪◆■‣#]+\s*|\d{1,3}(?:\.\d{1,3})*[.)]\s+)")
HEADING_PAIR = re.compile(r"\s*(?:↔|⇔|/)\s*|\s+(?:vs\.?|versus)\s+", re.IGNORECASE)
KOREAN_HEADING_PAIR = re.compile(r"^(.+?)(?:와|과)\s+(.+?)(?:의)?\s+(?:비교|차이|차이점)$")
CONCEPT_LABEL = re.compile(r"[가-힣A-Za-z][가-힣A-Za-z0-9 +·\-–]{0,59}")
KOREAN_SUBJECT = re.compile(
    r"^(?P<label>[가-힣A-Za-z][가-힣A-Za-z0-9 +·\-–]{0,59}?(?:\s*\([^()]{1,60}\))?)"
    r"(?P<marker>이란|란|은|는)\s+(?P<body>.+)$"
)
ENGLISH_SUBJECT = re.compile(
    r"^(?:(?:the|a|an)\s+)?"
    r"(?P<label>[A-Za-z][A-Za-z0-9 +\-–]{0,59}?(?:\s*\([^()]{1,60}\))?)"
    r"\s+(?P<marker>is defined as|refers to|is a|is an|is the|means|is|are|"
    r"describes?|defines?|represents?|uses?|includes?|involves?|removes?|preserves?)\s+(?P<body>.+)$",
    re.IGNORECASE,
)
DEFINITION_MARKER = re.compile(
    r"이란|란|is defined as|refers to|means|is a|is an|is the", re.IGNORECASE
)
KOREAN_DEFINITION = re.compile(
    r"(?:이다|말한다|뜻한다|일컫는다|(?:개념|방식|구조|현상|과정|제도|원리|이론|관계|상태)다)[.。!?]?\s*$"
)
DOCUMENT_PARTICLE = re.compile(r"^(?:이|그|본|해당|다음|아래|위|모든|각|주로|일반적으로|단순)\s")
NON_CONCEPT_ENDING = re.compile(r"(?:입니다|합니다|습니다|한다|된다|있다|없다|하|되|하는|되는|할지|될지|하지만|그리고)$")
INSTRUCTION = re.compile(
    r"(?:하세요|하십시오|하시오|누릅니다|업로드합니다|선택합니다|입력합니다|해야 합니다|해야 한다)[.。!?]?$"
    r"|^(?:please|click|select|upload|enter|step\s+\d+)\b",
    re.IGNORECASE,
)
PARENS = re.compile(r"\(([^()\n]{1,60})\)")
KOREAN_PARTICLES = (
    "으로부터", "에게서", "에서부터", "이라는", "이라고", "에서는", "에서도", "으로는",
    "로부터", "에게", "에는", "에도", "에서", "으로", "까지", "부터", "보다", "처럼",
    "하고", "이란", "이며", "이라", "이고", "이나", "와는", "과는", "은", "는", "이",
    "가", "을", "를", "의", "에", "도", "만", "와", "과", "로", "나", "란", "뿐",
)


@dataclass
class Round:
    id: str
    concept: str
    liar_concept: str
    liar: int
    lines: list[dict]
    comparison: dict
    progress: int = 1
    chosen: int | None = None


@dataclass
class Session:
    pages: list[str] = field(default_factory=list)
    concept_labels: dict[str, str] = field(default_factory=dict)
    game: Round | None = None
    preparing: bool = False
    lock: Lock = field(default_factory=Lock, repr=False)


SESSIONS: dict[str, Session] = {}


class StartRequest(BaseModel):
    session_id: str
    first_concept: str = Field(min_length=2, max_length=100)
    second_concept: str = Field(min_length=2, max_length=100)


class RoundRequest(BaseModel):
    session_id: str
    round_id: str


class TurnRequest(RoundRequest):
    progress: int = Field(ge=2, le=len(NAMES) + 1)


class VoteRequest(RoundRequest):
    candidate: int = Field(ge=0, lt=len(NAMES))


def get_session(sid: str) -> Session:
    item = SESSIONS.get(sid)
    if not item:
        raise HTTPException(404, '세션을 찾을 수 없습니다. 페이지를 새로고침하고 다시 시작하세요.')
    return item


def safe_excerpt(s, maxlen=330):
    s = re.sub(r'\s+', ' ', s).strip()
    return s[:maxlen].strip()


def sentences(text):
    return [x.strip() for x in re.split(r'(?<=[.!?。])\s+|\n+', text) if len(x.strip()) > 12]


@dataclass
class ConceptCandidate:
    name: str
    headings: set[int] = field(default_factory=set)
    evidence: dict[str, int] = field(default_factory=dict)
    aliases: set[str] = field(default_factory=set)
    compared_with: set[str] = field(default_factory=set)
    heading_context: set[str] = field(default_factory=set)


def concept_key(name: str) -> str:
    return "".join(name.casefold().split())


def concept_title(text: str) -> str:
    name = safe_excerpt(text.strip(" \t:：-–·"), 61)
    words = name.casefold().split()
    if (
        not CONCEPT_LABEL.fullmatch(name)
        or not 1 <= len(words) <= 7
        or (len(name) < 2 and name.isascii())
        or all(word in EDITORIAL_WORDS for word in words)
        or DOCUMENT_PARTICLE.search(name)
        or NON_CONCEPT_ENDING.search(name)
    ):
        return ""
    return name


def label_and_aliases(text: str) -> tuple[str, set[str]]:
    base, opening, suffix = text.partition("(")
    name = concept_title(base)
    aliases = set()
    if name and opening and suffix.rstrip().endswith(")"):
        for part in suffix.rstrip()[:-1].split(","):
            alias = concept_title(part)
            if alias and bilingual_or_acronym(name, alias):
                aliases.add(alias)
    return name, aliases


def bilingual_or_acronym(name: str, alias: str) -> bool:
    return bool(re.search(r"[가-힣]", name)) != bool(re.search(r"[가-힣]", alias)) or bool(
        re.fullmatch(r"[A-Z][A-Z0-9-]{1,11}", name) or re.fullmatch(r"[A-Z][A-Z0-9-]{1,11}", alias)
    )


def explanatory_statement(text: str) -> bool:
    if len("".join(text.split())) < 16 or INSTRUCTION.search(text) or text.endswith(("?", "？")):
        return False
    if re.search(r"[가-힣]", text):
        return bool(re.search(r"(?:다|요|해|있어|돼|이야)[.。!]?$", text))
    return len(text.split()) >= 5 and text.endswith((".", "!"))


def concept_lines(text: str):
    lines = unicodedata.normalize("NFKC", text).splitlines()
    pending = ""
    for raw in lines:
        line = " ".join(HEADING_PREFIX.sub("", raw.strip()).split())
        subject = KOREAN_SUBJECT.match(line) or ENGLISH_SUBJECT.match(line)
        has_subject = subject is not None and bool(concept_title(subject["label"].partition("(")[0]))
        if pending:
            # A complete continuation can finish a wrapped definition.
            if line and not has_subject and explanatory_statement(line) and not HEADING_PREFIX.match(raw.strip()):
                yield f"{pending} {line}"
                pending = ""
                continue
            yield pending
            pending = ""
        if has_subject and not line.endswith((".", "。", "!", "?")) and len(subject["body"].split()) >= 3:
            pending = line
        elif line:
            yield line
    if pending:
        yield pending


def candidate_concepts(pages: list[str]) -> list[ConceptCandidate]:
    pool: dict[str, ConceptCandidate] = {}
    normalized_pages = [list(concept_lines(text)) for text in pages]

    def remember(label):
        name, aliases = label_and_aliases(label)
        if not name:
            return None
        candidate = pool.setdefault(concept_key(name), ConceptCandidate(name))
        candidate.aliases.update(aliases)
        return candidate

    for number, lines in enumerate(normalized_pages, start=1):
        pending_heading = None
        for line in filter(None, lines):
            heading, colon, description = re.split(r"([:：])", line, maxsplit=1) if re.search(r"[:：]", line) else (line, "", "")
            pair_title = description if colon and not concept_title(heading) else heading
            korean_pair = KOREAN_HEADING_PAIR.fullmatch(pair_title)
            pair = korean_pair.groups() if korean_pair else HEADING_PAIR.split(pair_title)
            if len(pair) == 2:
                left, right = (remember(item) for item in pair)
                if left and right and left is not right:
                    left.compared_with.add(concept_key(right.name))
                    right.compared_with.add(concept_key(left.name))

            statements = [part for part in re.split(r"(?<=[.!?。])\s+", line) if explanatory_statement(part)]
            labelled = remember(heading) if len(pair) == 1 and (colon or not statements) else None
            if labelled:
                labelled.headings.add(number)
                pending_heading = labelled
                if colon and explanatory_statement(description):
                    labelled.evidence[description] = 2
                    pending_heading = None
                continue
            if not statements:
                pending_heading = None
                continue

            for statement in statements:
                match = KOREAN_SUBJECT.match(statement) or ENGLISH_SUBJECT.match(statement)
                subject = remember(match["label"]) if match and explanatory_statement(match["body"]) else None
                if subject:
                    marker = match["marker"]
                    explicit = DEFINITION_MARKER.fullmatch(marker) or KOREAN_DEFINITION.search(match["body"])
                    subject.evidence[statement] = 3 if explicit else 2
                elif pending_heading:
                    pending_heading.heading_context.add(statement)
            pending_heading = None

    # Bare headings also appear as table labels. Require a named explanation,
    # or more than one independent explanatory sentence under the heading.
    subjects = [item for item in pool.values() if item.evidence]
    subject_patterns = [term_pattern(item.name, whole_korean=True) for item in subjects]
    supported = {}
    for key, item in pool.items():
        if not item.evidence and item.heading_context:
            context = {
                sentence for sentence in item.heading_context
                if not any(pattern.search(sentence) for pattern in subject_patterns)
            }
            if len(context) >= 2:
                item.evidence.update(dict.fromkeys(context, 1))
        strong_evidence = any(weight == 3 for weight in item.evidence.values())
        if item.evidence and (strong_evidence or item.headings or item.compared_with or len(item.evidence) >= 2):
            supported[key] = item
    if not supported:
        return []

    # Resolve aliases in references such as "큐(Queue)를 사용한다" only against names
    # that already have explanatory evidence, so nearby prose cannot become an alias.
    for line in (line for page in normalized_pages for line in page if "(" in line):
        for match in PARENS.finditer(line):
            words = line[:match.start()].split()[-7:]
            alias = concept_title(match[1])
            if not alias:
                continue
            for offset in range(len(words)):
                topic = supported.get(concept_key(" ".join(words[offset:])))
                if topic and bilingual_or_acronym(topic.name, alias):
                    topic.aliases.add(alias)
                    break

    def priority(item):
        mentions = term_pattern(item.name, whole_korean=True).finditer
        counts = [sum(1 for _ in mentions(page)) for page in pages]
        return (
            max(item.evidence.values()),
            bool(item.headings),
            sum(item.evidence.values()),
            sum(count > 0 for count in counts),
            sum(counts),
            len(item.compared_with & supported.keys()),
        )

    ranked = sorted(supported.values(), key=priority, reverse=True)
    aliases_to_keys = {}
    for item in ranked:
        for alias in item.aliases:
            aliases_to_keys.setdefault(concept_key(alias), set()).add(concept_key(item.name))
    used = set()
    selected = []
    for item in ranked:
        key = concept_key(item.name)
        aliases = {
            alias for alias in item.aliases
            if len(aliases_to_keys[concept_key(alias)]) == 1
        }
        keys = {key, *(concept_key(alias) for alias in aliases)}
        if keys & used:
            continue
        item.aliases = aliases
        selected.append(item)
        used.update(keys)
        if len(selected) == MAX_CONCEPTS:
            break
    return selected


def term_pattern(term, *, whole_korean=False):
    pattern = r"\s+".join(re.escape(word) for word in term.split())
    if re.match(r"[A-Za-z0-9]", term[0]):
        pattern = r"(?<![A-Za-z0-9_])" + pattern
    elif whole_korean or len(term) == 1:
        pattern = r"(?<![가-힣A-Za-z0-9_])" + pattern
    if re.match(r"[A-Za-z0-9]", term[-1]):
        pattern += r"(?![A-Za-z0-9_])"
    elif whole_korean or len(term) == 1:
        particles = "|".join(KOREAN_PARTICLES)
        pattern += rf"(?=(?:{particles})?(?![가-힣A-Za-z0-9_]))"
    return re.compile(pattern, re.IGNORECASE)


def aliases_for(pages, term):
    # Recognize bilingual names explicitly written together in the PDF.
    alias = r"[A-Za-z][A-Za-z0-9 /+\-]{1,35}" if re.search(r"[가-힣]", term) else r"[가-힣][가-힣 ]{1,25}"
    pattern = re.compile(term_pattern(term).pattern + rf"[ \t]*\(({alias})\)", re.IGNORECASE)
    return {" ".join(match.group(1).split()) for page in pages for match in pattern.finditer(page)}


def is_named_explanation(text, term):
    subject = KOREAN_SUBJECT.match(text) or ENGLISH_SUBJECT.match(text)
    if not subject:
        return False
    name, aliases = label_and_aliases(subject["label"])
    return concept_key(term) in {concept_key(label) for label in (name, *aliases)}


def evidence_for(pages, term, other_term):
    match = term_pattern(term).search
    other_match = term_pattern(other_term).search
    named = []
    mentions = []
    for page, text in enumerate(pages, start=1):
        rows = text.splitlines()
        for offset, row in enumerate(rows):
            line = safe_excerpt(row, 390)
            if not is_named_explanation(line, term):
                continue
            # pypdf may split the definition paragraph at a visual line break.
            for continuation in rows[offset + 1:offset + 3]:
                if not continuation.strip() or line.endswith((".", "。", "!", "?")):
                    break
                line = safe_excerpt(f"{line} {continuation}", 390)
            statements = [sentence for sentence in sentences(line) if explanatory_statement(sentence)]
            if statements and is_named_explanation(statements[0], term):
                named.append((page, " ".join(statements)))
        mentions.extend(
            (page, safe_excerpt(sentence, 390)) for sentence in sentences(text)
            if match(sentence) and explanatory_statement(sentence)
        )
    # Prefer full paragraphs whose subject is the assigned concept. For example,
    # a different algorithm mentioning a data structure is weaker evidence.
    direct = list(dict.fromkeys(hit for hit in named if not other_match(hit[1])))
    if direct:
        return direct[:4]
    merged = list(dict.fromkeys([*named, *mentions]))
    merged.sort(key=lambda hit: other_match(hit[1]) is not None)
    return merged[:4] or pdf_context_for(pages, term, max_items=1, before=0)



def pdf_context_for(pages, term, max_items=6, before=180):
    """Return page-labelled source excerpts including context around a term."""
    matches = []
    seen = set()
    pattern = term_pattern(term)
    for page_number, page_text in enumerate(pages, start=1):
        for match in list(pattern.finditer(page_text))[:3]:
            start = max(0, match.start() - before)
            end = min(len(page_text), match.end() + 850)
            excerpt = safe_excerpt(page_text[start:end], 1050)
            key = re.sub(r"\s+", "", excerpt).lower()
            if len(key) < 15 or key in seen:
                continue
            seen.add(key)
            matches.append((page_number, excerpt))
            if len(matches) >= max_items:
                return matches
    return matches


def pdf_reference_text(pages, term, other_term, evidence):
    if any(is_named_explanation(text, term) for _, text in evidence):
        return "\n".join(f"(PDF {page}쪽) {text}" for page, text in evidence)
    other_match = term_pattern(other_term).search
    nearby = [
        (page, excerpt)
        for page, excerpt in pdf_context_for(pages, term, max_items=3)
        if not other_match(excerpt) and sum(sentence in excerpt for _, sentence in evidence) < 2
    ]
    references = dict.fromkeys([*evidence, *nearby])
    return "\n".join(
        f"{index}. (PDF {page}쪽) {safe_excerpt(text, 390)}"
        for index, (page, text) in enumerate(references, start=1)
    )[:1800]


class ModelResponseError(ValueError):
    """The model replied, but the caller cannot use the response."""

    def __init__(self, reason: str):
        super().__init__(reason)
        self.reason = reason


def parse_model_response(envelope):
    try:
        choice = envelope["choices"][0]
        if choice.get("finish_reason") == "length":
            raise ModelResponseError("response_length")
        content = choice["message"]["content"]
        content = re.sub(r"<think>.*?</think>", "", content, flags=re.DOTALL).strip()
        fence = re.fullmatch(r"\x60{3}(?:json)?\s*(.*?)\s*\x60{3}", content, re.DOTALL | re.IGNORECASE)
        value = json.loads(fence[1] if fence else content)
    except (KeyError, IndexError, TypeError, AttributeError, json.JSONDecodeError) as error:
        raise ModelResponseError("json_format") from error
    if not isinstance(value, dict):
        raise ModelResponseError("json_format")
    return value


def llm_json(config, prompt, *, schema, temperature, max_tokens, timeout):
    url, key, model = config
    body = {
        "model": model,
        "messages": [
            {
                "role": "system",
                "content": (
                    "한국어 교육용 추리 게임의 발언과 해설을 작성하거나 PDF 근거로 검토해. "
                    "제공된 PDF에서 확인할 수 있는 내용만 사용하고, 요청된 JSON 객체만 출력해."
                ),
            },
            {"role": "user", "content": "/no_think\n" + prompt},
        ],
        "chat_template_kwargs": {"enable_thinking": False},
        "response_format": {"type": "json_schema", "json_schema": {"name": "liar_game", "strict": True, "schema": schema}},
        "temperature": temperature,
        "max_tokens": max_tokens,
        "stream": False,
    }
    headers = {"Content-Type": "application/json"}
    if key:
        headers["Authorization"] = f"Bearer {key}"
    request = urllib.request.Request(
        url, data=json.dumps(body, ensure_ascii=False).encode("utf-8"), headers=headers, method="POST"
    )
    with urllib.request.urlopen(request, timeout=timeout) as response:
        try:
            envelope = json.load(response)
        except (json.JSONDecodeError, UnicodeError) as error:
            raise ModelResponseError("json_format") from error
    return parse_model_response(envelope)


COMPARISON_KEYS = ("common_explanation", "liar_explanation", "difference")
COMPARISON_TASKS = {
    "common_explanation": "A의 핵심 개념을 설명해.",
    "liar_explanation": "B의 핵심 개념을 설명해.",
    "difference": "PDF에 나온 A와 B의 목적이나 작동 방식의 실제 차이 하나를 설명해.",
}
CLUE_TONE_EXAMPLES = (
    ("이 알고리즘은 각 단계에서 최적의 선택을 수행한다.", "이건 매 순간 가장 좋아 보이는 선택을 하는 방식이야."),
    ("이 자료구조는 먼저 입력된 요소가 먼저 출력되는 특징을 가진다.", "이건 먼저 넣은 것부터 차례대로 꺼내는 구조야."),
)
FORMAL_CLUE_ENDING = re.compile(
    r"""(?:[가-힣](?:다|요|죠|함|됨|임)|있음|없음|같음|시오|습니까|하오)(?=["'”’)]*\s*(?:[.!?。！？…]|$))"""
)
CASUAL_CLUE_PATTERN = r'^[^"\\\r\n.!?。！？…]{8,72}(거야|야|거든|지|잖아|돼|해|했어|있어|없어|나와|같아|달라|써|줘|봐|넣어|꺼내|줄여|남아|찾아)[.!。！]?$'
LOGGER = logging.getLogger("uvicorn.error")
MAX_DIALOGUE_ATTEMPTS = 3
DIALOGUE_BUDGET_SECONDS = 165


def clue_issue(clue, answer_pattern):
    if not 12 <= len(clue) <= 130:
        return "field_length", "12~130자 안에서 한 문장으로 설명해."
    if (
        not re.search(r"[가-힣]", clue)
        or re.search(r"[\r\n?？]|(?<![A-Za-z0-9_])PDF(?![A-Za-z0-9_])", clue, re.IGNORECASE)
        or re.search(r"[.!。！…]", clue.rstrip(".!。！…”’"))
    ):
        return "clue_format", "PDF에서 뒷받침하는 사실 하나를 한국어 한 문장으로 써."
    if answer_pattern.search(clue) or re.search(r"제시어|라이어|\[개념명\]", clue):
        return "term_leak", "개념명, 번역명, 역할을 전부 빼고 특징만 말해."
    if re.search(r"(?:^|\s)[-~–—]\s*[가-힣]", clue) or FORMAL_CLUE_ENDING.search(clue):
        return "tone", "뜻을 바꾸지 말고 어미를 문맥에 맞는 자연스러운 반말로 다시 써."
    if any(clue.rstrip(".!。") == sample.rstrip(".!。") for _, sample in CLUE_TONE_EXAMPLES):
        return "clue_format", "예문의 내용을 복사하지 말고 배정된 PDF 근거를 다시 읽어."
    return None


def find_clue_issues(lines, answer_pattern, *, preserved=()):
    issues = {}
    ending_counts = {}
    for text in preserved:
        last_word = text.rstrip(".!。！…”’").rsplit(maxsplit=1)[-1]
        ending_counts[last_word] = ending_counts.get(last_word, 0) + 1
    for number, clue in lines.items():
        issue = clue_issue(clue, answer_pattern)
        if issue:
            issues[number] = issue
            continue
        last_word = clue.rstrip(".!。！…”’").rsplit(maxsplit=1)[-1]
        count = ending_counts.get(last_word, 0) + 1
        ending_counts[last_word] = count
        if count > 4:
            issues[number] = ("tone", f"다른 NPC들이 '{last_word}'로 끝냈어. 의미를 유지하고 다른 반말 표현을 써.")
    return issues


def dialogue_model_call(config, prompt, keys, *, review, retry, timeout):
    properties = {}
    for key in keys:
        field_schema = {"type": "boolean" if review else "string"}
        if not review:
            if key.isdigit():
                field_schema["pattern"] = CASUAL_CLUE_PATTERN
            else:
                field_schema["maxLength"] = 125
        properties[key] = field_schema
    schema = {
        "type": "object",
        "properties": properties,
        "required": list(keys),
        "additionalProperties": False,
    }
    return llm_json(
        config, prompt, schema=schema, temperature=0 if review else (0.4 if retry else 0.2),
        max_tokens=128 if review else max(180, len(keys) * 78),
        timeout=timeout,
    )


def dialogue_prompt(keys, tasks, sources, *, candidates=None, feedback=None):
    instructions = "\n".join(f"{key}: {tasks[key]}" for key in keys)
    context = f"[A의 PDF 근거]\n{sources[0]}\n[B의 PDF 근거]\n{sources[1]}"
    if candidates is not None:
        submitted = json.dumps(candidates, ensure_ascii=False)
        return f"""{context}
[검토할 항목별 배정]
{instructions}
[검토할 문장]
{submitted}
각 키의 내용을 배정된 PDF 근거로 확인하고 독립적으로 판정해. PDF가 명시하거나 직접 뒷받침하는 사실만 true야.
처리 순서, 방향, 조건을 특히 확인해. 주장이 여러 개면 전부 맞아야 해. 근거가 없거나 반대인 사실이 하나라도 있으면 해당 키만 false야.
문서 사용 안내와 제시어 추천은 개념에 대한 사실로 인정하지 마. 두 개념의 차이는 양쪽 근거를 대조해. 문장의 높임말, 말끝, 개념 이름 사용은 이 사실 판정에서 평가하지 마.
요청된 키와 true/false만 있는 JSON 객체를 반환해."""
    retry = ""
    if feedback:
        notes = []
        for key, detail in feedback.items():
            if isinstance(detail, tuple):
                instruction, approved_text = detail
                notes.append(f"{key}번 · {instruction}\n검증된 원문: {approved_text}")
            else:
                notes.append(f"{key}번 · {detail}")
        retry = "\n[해당 키만 다시 작성]\n" + "\n".join(notes)
        retry += "\n사실 검증을 통과한 문장은 뜻을 그대로 유지해. 숫자 키의 마지막은 '거야.', '거든.', '지.', '잖아.'처럼 실제 대화 말끝으로 써."
        if all(isinstance(feedback.get(key), tuple) for key in keys):
            return (
                "다음은 PDF 사실 검증을 통과한 친구들의 발언이야. 원문과 같은 사실을 문맥에 맞는 반말로 편집해. "
                "새 내용을 덧붙이거나 개념명, 역할, [개념명]을 적지 마. "
                "말투 예: '차례대로 기록한다.' → '차례대로 기록하는 거야.' "
                "숫자 키에는 '거야.', '거든.', '지.', '잖아.'처럼 자연스러운 반말로 끝난 완전한 문장 하나만 넣어. "
                "요청된 키와 문자열만 있는 JSON 객체를 반환해."
                + retry
            )
    examples = ""
    if not retry and any(key.isdigit() for key in keys):
        examples = "\n[말투 예시. 예문의 사실을 사용하지 마.]\n" + "\n".join(
            f"{formal} → {casual}" for formal, casual in CLUE_TONE_EXAMPLES
        )
    return f"""{context}
[작성할 키와 배정]
{instructions}
숫자 키는 대학생 친구에게 말하는 자연스러운 반말 한 문장(20~55자)이야.
배정된 근거의 구체적인 사실 하나만 말해. 개념 이름, 번역명, [개념명], 역할, 질문을 말하지 마.
쪽수나 PDF를 인용하지 말고 내용만 말해. 같은 사실을 근거 안에서 다른 문장으로 말해도 돼. 교과서체(-이다, -한다, -된다)와 존댓말을 피하고 '-거든', '-지', '-이야' 같은 자연스러운 말끝을 써.
해설 키는 근거의 조건을 지키며 각각 짧은 한 문장으로 설명해. 차이는 A와 B라는 기호 없이 실제 특징을 나란히 설명해.
요청된 키와 문자열만 있는 JSON 객체를 반환해.{examples}{retry}"""


def prepare_dialogue(config, concept, liar_concept, source_a, source_b, liar, answer_pattern):
    clue_keys = tuple(str(number) for number in range(1, len(NAMES) + 1))
    tasks = {
        key: f"{'B' if index == liar else 'A'}에 배정된 개념의 사실을 말해. {PERSONAS[index]}"
        for index, key in enumerate(clue_keys)
    }
    tasks.update(COMPARISON_TASKS)
    sources = (f"{concept}\n{source_a}", f"{liar_concept}\n{source_b}")
    draft_sources = tuple(answer_pattern.sub("이 개념", source) for source in (source_a, source_b))
    confirmed = {}
    pending_review = {}
    feedback = {}
    request = secrets.token_hex(4)
    started = perf_counter()
    last_issue = {}

    def report(stage, reason, keys):
        LOGGER.warning(
            "[LiarGame] dialogue=%s phase=%s reason=%s fields=%s", request, stage, reason, ",".join(keys)
        )

    def ask(keys, *, candidates=None, retry=None):
        review = candidates is not None
        stage = "review" if review else "generate"
        remaining = DIALOGUE_BUDGET_SECONDS - (perf_counter() - started)
        if remaining <= 0:
            report(stage, "deadline", keys)
            return None
        prompt = dialogue_prompt(
            keys, tasks, sources if review else draft_sources, candidates=candidates, feedback=retry
        )
        before = perf_counter()
        try:
            reply = dialogue_model_call(
                config, prompt, keys, review=review, retry=bool(retry), timeout=min(remaining, 35 if review else 60)
            )
        except ModelResponseError as error:
            report(stage, error.reason, keys)
            return None
        except urllib.error.HTTPError as error:
            report(stage, f"model_http_{error.code}", keys)
            raise
        except OSError as error:
            report(stage, "timeout" if isinstance(error, TimeoutError) else "model_connection", keys)
            raise
        LOGGER.info("[LiarGame] dialogue=%s phase=%s elapsed=%.2fs fields=%s", request, stage,
                    perf_counter() - before, ",".join(keys))
        return reply

    for _ in range(MAX_DIALOGUE_ATTEMPTS):
        if perf_counter() - started >= DIALOGUE_BUDGET_SECONDS:
            break
        missing = [key for key in tasks if key not in confirmed and key not in pending_review]
        if missing:
            draft = ask(missing, retry={key: feedback[key] for key in missing if key in feedback})
            if draft is not None:
                for key in missing:
                    entry = draft.get(key)
                    text = entry.strip().strip('“”"').strip() if isinstance(entry, str) else ""
                    if not text:
                        report("generate", "json_format", [key])
                    elif len(text) > (130 if key in clue_keys else 180):
                        report("generate", "field_length", [key])
                    elif key in COMPARISON_KEYS and len(text) < 8:
                        report("generate", "field_length", [key])
                    else:
                        pending_review[key] = text

        if pending_review:
            issues = find_clue_issues(
                {key: text for key, text in pending_review.items() if key in clue_keys},
                answer_pattern, preserved=[confirmed[key] for key in clue_keys if key in confirmed],
            )
            for key, (reason, _) in issues.items():
                if last_issue.get(key) != (pending_review[key], reason):
                    report("clue", reason, [key])
                    last_issue[key] = (pending_review[key], reason)
            verdict = ask(list(pending_review), candidates=pending_review)
            if verdict is not None:
                for key, text in list(pending_review.items()):
                    approved = verdict.get(key)
                    if type(approved) is not bool:
                        report("review", "json_format", [key])
                        continue
                    del pending_review[key]
                    if not approved:
                        report("review", "comparison_validation" if key in COMPARISON_KEYS else "accuracy", [key])
                        feedback[key] = "이전 문장을 사용하지 마. 배정된 PDF 근거에서 직접 뒷받침하는 사실만 골라."
                    elif key in issues:
                        reason, instruction = issues[key]
                        if reason in {"tone", "term_leak"}:
                            feedback[key] = (instruction, answer_pattern.sub("이 개념", text))
                        else:
                            feedback[key] = instruction
                    else:
                        confirmed[key] = text

        if len(confirmed) == len(tasks):
            LOGGER.info("[LiarGame] dialogue=%s outcome=ready elapsed=%.2fs", request, perf_counter() - started)
            return [{"speaker": i, "round": 1, "text": confirmed[key]} for i, key in enumerate(clue_keys)], {
                key: confirmed[key] for key in COMPARISON_KEYS
            }

    unconfirmed = [key for key in tasks if key not in confirmed]
    report("round", "validation_exhausted", unconfirmed)
    raise HTTPException(502, "여섯 발언과 개념 해설을 검증하지 못했어요. PDF에 근거가 충분한 두 제시어로 다시 시도해 주세요.")



@app.post("/api/upload")
def upload(pdf: UploadFile = File(...)):
    if not pdf.filename or not pdf.filename.lower().endswith(".pdf"):
        raise HTTPException(400, "PDF 파일만 업로드할 수 있습니다.")
    raw = pdf.file.read(MAX_UPLOAD + 1)
    if len(raw) > MAX_UPLOAD:
        raise HTTPException(413, "파일 크기 제한은 40MB입니다.")

    try:
        with io.BytesIO(raw) as stream:
            reader = PdfReader(stream)
            if reader.is_encrypted and not reader.decrypt(""):
                raise HTTPException(400, "암호가 걸리지 않은 PDF를 사용하세요.")
            if len(reader.pages) > 100:
                raise HTTPException(400, "100페이지 이하 PDF를 사용하세요.")
            pages = [(page.extract_text() or "")[:15000] for page in reader.pages]
    except (DependencyError, PdfReadError, ValueError) as error:
        raise HTTPException(400, "PDF 텍스트를 읽지 못했습니다. 텍스트 PDF를 사용하세요.") from error

    if len("".join(pages).strip()) < 30:
        raise HTTPException(400, "추출 가능한 텍스트가 부족합니다. 스캔 PDF는 OCR이 필요합니다.")

    analysis_started = perf_counter()
    try:
        candidates = candidate_concepts(pages)
    except (ValueError, re.error) as error:
        raise HTTPException(
            422, "PDF 텍스트는 읽었지만 제시어를 분석하지 못했어요. 다른 자료로 다시 시도해 주세요."
        ) from error
    finally:
        elapsed_ms = (perf_counter() - analysis_started) * 1000
        print(f"[LiarGame] concept analysis: {len(pages)} pages, {elapsed_ms:.1f} ms", flush=True)
    if len(candidates) < 2:
        raise HTTPException(
            422, "PDF에서 설명 근거가 있는 서로 다른 제시어를 두 개 찾지 못했어요. 개념 설명이 더 많은 PDF로 다시 시도해 주세요."
        )

    # One-syllable terms need a display label long enough for the current Unity input.
    labels = {}
    for candidate in candidates:
        label = candidate.name
        if len(label) == 1:
            alias = min(candidate.aliases, key=lambda text: (len(text), text.casefold()), default="")
            label = f"{label} ({alias})" if alias else f"‘{label}’"
        labels[label] = candidate.name
    session_id = secrets.token_urlsafe(18)
    SESSIONS[session_id] = Session(pages=pages, concept_labels=labels)
    return {
        "session_id": session_id,
        "filename": pdf.filename,
        "pages": len(pages),
        "concepts": list(labels),
        "excerpt": safe_excerpt(" ".join(pages), 260),
    }


@app.post('/api/start')
def start(r: StartRequest):
    uploaded = get_session(r.session_id)
    first = " ".join(r.first_concept.split())
    second = " ".join(r.second_concept.split())
    if min(len(first), len(second)) < 2:
        raise HTTPException(400, '두 제시어를 각각 두 글자 이상 입력하세요.')
    first = uploaded.concept_labels.get(first, first)
    second = uploaded.concept_labels.get(second, second)
    first_names = {first, *aliases_for(uploaded.pages, first)}
    second_names = {second, *aliases_for(uploaded.pages, second)}
    if {name.casefold() for name in first_names} & {name.casefold() for name in second_names}:
        raise HTTPException(400, '서로 다른 두 제시어를 입력하세요.')

    first_evidence = evidence_for(uploaded.pages, first, second)
    second_evidence = evidence_for(uploaded.pages, second, first)
    if not first_evidence or not second_evidence:
        raise HTTPException(400, '두 제시어 모두 PDF에서 설명 근거를 찾을 수 있어야 합니다.')
    config = tuple(os.getenv(key, '').strip() for key in [
        'LIAR_LLM_API_URL', 'LIAR_LLM_API_KEY', 'LIAR_LLM_MODEL'
    ])
    if not config[0] or not config[2]:
        raise HTTPException(503, 'Qwen 연결 설정이 필요합니다. LLM을 연결한 게임 서버를 실행하세요.')

    answer_pattern = re.compile("|".join(
        term_pattern(term).pattern for term in sorted(first_names | second_names, key=len, reverse=True)
    ), re.IGNORECASE)
    topics = ((first, first_evidence), (second, second_evidence))
    common_index = secrets.randbelow(len(topics))
    concept, evidence = topics[common_index]
    liar_concept, liar_evidence = topics[1 - common_index]
    liar = secrets.randbelow(len(NAMES))
    source_a = pdf_reference_text(uploaded.pages, concept, liar_concept, evidence)
    source_b = pdf_reference_text(uploaded.pages, liar_concept, concept, liar_evidence)
    with uploaded.lock:
        if uploaded.preparing:
            raise HTTPException(409, '발언을 생성 중입니다.')
        uploaded.preparing = True

    try:
        lines, comparison = prepare_dialogue(
            config, concept, liar_concept, source_a, source_b, liar, answer_pattern
        )
        game = Round(secrets.token_urlsafe(18), concept, liar_concept, liar, lines, comparison)
        with uploaded.lock:
            uploaded.game = game
    except (OSError, KeyError, TypeError, IndexError) as exc:
        print(f"[LiarGame] model connection failed: {type(exc).__name__}", flush=True)
        raise HTTPException(502, 'Qwen에서 응답을 받지 못했어요. 모델 서버를 확인하고 다시 시도해 주세요.') from exc
    finally:
        with uploaded.lock:
            uploaded.preparing = False

    return {
        'round_id': game.id, 'names': NAMES,
        'total_turns': len(NAMES), 'progress': game.progress, 'lines': game.lines
    }


def active_round(session: Session, round_id: str) -> Round:
    if session.preparing:
        raise HTTPException(409, '발언을 생성 중입니다.')
    if session.game is None or session.game.id != round_id:
        raise HTTPException(409, '현재 게임과 일치하지 않습니다. 게임을 다시 시작하세요.')
    return session.game


@app.post('/api/next')
def next_turn(r: TurnRequest):
    s = get_session(r.session_id)
    with s.lock:
        game = active_round(s, r.round_id)
        if game.chosen is not None:
            raise HTTPException(409, '이미 투표가 끝났습니다.')
        if r.progress > game.progress + 1:
            raise HTTPException(409, '발언 순서가 맞지 않습니다.')
        game.progress = max(game.progress, r.progress)
        finished = game.progress > len(game.lines)
        return {'progress': game.progress, 'done': finished}


@app.post('/api/vote')
def vote(r: VoteRequest):
    s = get_session(r.session_id)
    with s.lock:
        game = active_round(s, r.round_id)
        if game.progress != len(game.lines) + 1:
            raise HTTPException(409, '대화를 마친 뒤에 투표할 수 있습니다.')
        if game.chosen is not None and game.chosen != r.candidate:
            raise HTTPException(409, '이미 투표가 끝났습니다.')
        game.chosen = r.candidate
        return {
            "correct": game.chosen == game.liar,
            "chosen": game.chosen,
            "chosen_name": NAMES[game.chosen],
            "liar": game.liar,
            "liar_name": NAMES[game.liar],
            "concept": game.concept,
            "liar_concept": game.liar_concept,
            **game.comparison
        }
