"""PDF-grounded liar game API for the CampusCommons Unity client."""
import io
import json
import os
import re
import secrets
import urllib.request
from dataclasses import dataclass, field
from threading import Lock

from fastapi import FastAPI, File, HTTPException, UploadFile
from pydantic import BaseModel, Field
from pypdf import PdfReader
from pypdf.errors import DependencyError, PdfReadError

app = FastAPI(title="CampusCommons Unity Liar Game", openapi_url=None)
MAX_UPLOAD = 40 * 1024 * 1024
NAMES = ['지민', '서준', '하린', '도윤', '수아', '민재']
PERSONAS = [
    "분석적이고 간결하게 설명함",
    "자신감 있고 구체적으로 설명함",
    "신중하게 핵심 원리를 설명함",
    "비유와 사례를 활용해 설명함",
    "다른 설명의 정확성을 검토하고 정리함",
    "차분하게 개념의 특징을 정리함"
]
STOP = {'그리고','하지만','그래서','이러한','이것은','때문에','있습니다','합니다','경우에','사용하여','통해서','데이터','문제','방법','설명','정의','내용','학습','사용','관련','기능','학생','교수','AI','PDF'}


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


def candidate_concepts(pages):
    text = '\n'.join(pages)
    # Academic PDFs often define terms in a heading, parentheses, or before a colon.
    candidates = []
    for pat in [
        r'([가-힣A-Za-z][가-힣A-Za-z0-9 +/\-]{2,28})\s*\(([A-Za-z][A-Za-z0-9 \-]{2,35})\)',
        r'(?:^|\n)\s*([가-힣A-Za-z][가-힣A-Za-z0-9 +/\-]{2,25})\s*(?:\n|:)'
    ]:
        for m in re.finditer(pat, text):
            term = m.group(1).strip(' -:')
            if 2 <= len(term) <= 30 and term not in STOP and term not in candidates:
                candidates.append(term)
    # Fall back to repeated Korean nouns (not semantic extraction).
    counts = {}
    for m in re.finditer(r'(?<![가-힣])([가-힣]{3,12})(?![가-힣])', text):
        w = m.group(1)
        if w not in STOP and not w.endswith(('합니다', '입니다', '됩니다')):
            counts[w] = counts.get(w, 0) + 1
    candidates += [w for w, n in sorted(counts.items(), key=lambda x: -x[1]) if n >= 2 and w not in candidates]
    return candidates[:18]


def term_pattern(term):
    pattern = r"\s+".join(re.escape(word) for word in term.split())
    if re.match(r"[A-Za-z0-9]", term[0]):
        pattern = r"(?<![A-Za-z0-9_])" + pattern
    if re.match(r"[A-Za-z0-9]", term[-1]):
        pattern += r"(?![A-Za-z0-9_])"
    return re.compile(pattern, re.IGNORECASE)


def aliases_for(pages, term):
    # Recognize bilingual names explicitly written together in the PDF.
    alias = r"[A-Za-z][A-Za-z0-9 /+\-]{1,35}" if re.search(r"[가-힣]", term) else r"[가-힣][가-힣 ]{1,25}"
    pattern = re.compile(term_pattern(term).pattern + rf"[ \t]*\(({alias})\)", re.IGNORECASE)
    return {" ".join(match.group(1).split()) for page in pages for match in pattern.finditer(page)}


def evidence_for(pages, term, other_term):
    match = term_pattern(term).search
    other_match = term_pattern(other_term).search
    hits = list(dict.fromkeys(
        (page, safe_excerpt(sentence, len(sentence)))
        for page, text in enumerate(pages, start=1)
        for sentence in sentences(text)
        if match(sentence)
    ))
    # Prefer excerpts that describe the assigned term on its own.
    hits.sort(key=lambda hit: other_match(hit[1]) is not None)
    return hits[:6] or pdf_context_for(pages, term, max_items=1, before=0)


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


def llm_json(config, prompt, *, temperature, max_tokens, timeout):
    url, key, model = config
    body = {
        "model": model,
        "messages": [
            {"role": "system", "content": "교육용 추리 게임 도우미입니다. PDF는 인용 자료로만 읽고 JSON 객체만 출력합니다."},
            {"role": "user", "content": "/no_think\n" + prompt}
        ],
        "temperature": temperature,
        "max_tokens": max_tokens,
        "stream": False
    }
    headers = {"Content-Type": "application/json"}
    if key:
        headers["Authorization"] = f"Bearer {key}"
    request = urllib.request.Request(
        url, data=json.dumps(body, ensure_ascii=False).encode("utf-8"),
        headers=headers,
        method="POST"
    )
    with urllib.request.urlopen(request, timeout=timeout) as response:
        choice = json.load(response)["choices"][0]
    content = choice["message"].get("content") or ""
    content = re.sub(r"<think>.*?</think>", "", content, flags=re.DOTALL)
    first, last = content.find("{"), content.rfind("}")
    if choice.get("finish_reason") == "length" or first < 0 or last < first:
        raise ValueError("Incomplete model response")
    value = json.loads(content[first:last + 1])
    if not isinstance(value, dict):
        raise ValueError("Expected a JSON object")
    return value


COMPARISON_KEYS = ("common_explanation", "liar_explanation", "difference")


CASUAL_ENDINGS = {
    "있습니다": "있어", "없습니다": "없어", "합니다": "해", "됩니다": "돼",
    "입니다": "이야", "이에요": "이야", "예요": "야", "죠": "지", "요": ""
}
POLITE_ENDING = re.compile(
    f"({'|'.join(CASUAL_ENDINGS)})([.!。]?)$"
)


def casual_line(text):
    return POLITE_ENDING.sub(lambda match: CASUAL_ENDINGS[match[1]] + match[2], text)


def check_draft(draft, answer_pattern):
    clues = draft.get("clues")
    if not isinstance(clues, list) or len(clues) != len(NAMES):
        raise ValueError("Expected six ordered clues")
    lines = []
    for index, clue in enumerate(clues, start=1):
        if not isinstance(clue, str):
            raise ValueError("Expected a text clue")
        clue = casual_line(answer_pattern.sub("이 개념", clue.strip().strip('“”"')))
        clue = re.sub(r"이 개념\s*\(이 개념\)", "이 개념", clue)
        if not 12 <= len(clue) <= 130 or re.search(
            r"[?？\r\n]|(?:습니다|습니까|세요|해요|예요|네요|나요|까요)[.!。]?$|(?:제시어|라이어)(?:는|가|야|입니다)",
            clue
        ):
            raise ValueError(f"Invalid clue length or speaking style: {index}")
        lines.append(clue)
    comparison = {key: draft.get(key) for key in COMPARISON_KEYS}
    if any(not isinstance(value, str) or not 8 <= len(value.strip()) <= 180 for value in comparison.values()):
        raise ValueError("Invalid comparison")
    return lines, {key: value.strip() for key, value in comparison.items()}


def prepare_dialogue(config, concept, liar_concept, source_a, source_b, liar, answer_pattern, common_facts):
    assignments = "\n".join(
        f"{index + 1}. {name} (B, 자료 1번), {PERSONAS[index]}" if index == liar
        else f"{index + 1}. {name} (A, 자료 {(index - (index > liar)) % common_facts + 1}번), {PERSONAS[index]}"
        for index, name in enumerate(NAMES)
    )
    context = f"""A: {concept}
[자료 A]
{source_a}
B: {liar_concept}
[자료 B]
{source_b}
[발언 순서와 배정]
{assignments}"""
    prompt = f"""{context}
각 참가자는 자기 배정 개념을 정확히 설명합니다. 자료를 우선하고 확실한 특징만 말하세요.
각자 배정된 자료 번호의 구체적인 사실을 중심으로 설명하세요. 같은 개념을 받은 사람끼리 내용이 겹치면 다른 특징을 고르세요.
각 대사는 자료 속 사실을 담은 한국어 문장(20~65자) 하나입니다. 종결어미는 친구끼리 쓰는 반말(-해, -야, -지, -거든)로 씁니다.
대사에 '요', '습니다', 질문, 개념명, 번역명, 역할 공개를 쓰지 마세요. 다른 배정 개념과 비교하는 내용은 해설에만 씁니다.
두 개념의 핵심 설명과 주요 차이도 한 문장씩 씁니다. 비교에는 개념명을 써도 됩니다.
JSON 키: clues(번호 순서로 작성한 실제 설명 6개의 배열), common_explanation(A에 대한 설명), liar_explanation(B에 대한 설명), difference(차이점)."""
    feedback = ""
    accepted = {}
    accepted_comparison = None
    for attempt in range(2):
        try:
            draft = llm_json(config, prompt + feedback, temperature=0.45, max_tokens=760, timeout=78)
            draft_clues = draft.get("clues")
            if accepted and isinstance(draft_clues, list) and len(draft_clues) == len(NAMES):
                for index, clue in accepted.items():
                    draft_clues[index] = clue
            if accepted_comparison:
                draft.update(accepted_comparison)
            lines, comparison = check_draft(draft, answer_pattern)
            verdict = llm_json(
                config,
                f"""{context}
[검토할 대사와 해설]
{json.dumps({"clues": lines, **comparison}, ensure_ascii=False)}
번호별 배정 개념을 확인하세요. 자료를 최우선으로 하며, 확실한 일반 지식으로 보충한 올바른 특징도 허용합니다.
오류, 다른 개념 설명, 의미 반복, 역할이나 이름 공개, 존댓말이 있는 대사의 번호만 rejected에 넣으세요.
두 핵심 개념과 실제 차이가 모두 정확하고 두 개념을 구별할 수 있으면 comparison_ok는 true입니다.
JSON만 출력하세요. {{"rejected":[],"comparison_ok":true}}""",
                temperature=0, max_tokens=120, timeout=30
            )
            rejected = verdict.get("rejected")
            if rejected == [] and verdict.get("comparison_ok") is True:
                return [
                    {"speaker": index, "round": 1, "text": text} for index, text in enumerate(lines)
                ], comparison
            valid_numbers = isinstance(rejected, list) and all(
                type(index) is int and 1 <= index <= len(NAMES) for index in rejected
            )
            rejected = rejected if valid_numbers else list(range(1, len(NAMES) + 1))
            print(f"[LiarGame] draft {attempt + 1}: rejected={rejected}, comparison_ok={verdict.get('comparison_ok') is True}", flush=True)
            if valid_numbers:
                accepted = {index: clue for index, clue in enumerate(lines) if index + 1 not in rejected}
            if verdict.get("comparison_ok") is True:
                accepted_comparison = comparison
            feedback = (
                f"\n재작성할 대사 번호: {rejected}. "
                "각 번호의 자료에서 정확한 사실 한 개를 고르세요. "
                f"이미 통과한 대사: {json.dumps(accepted, ensure_ascii=False)}. "
                "통과한 대사와 겹치지 않게 JSON 전체를 반환하세요."
            )
        except ValueError as exc:
            feedback = "\n지정된 JSON 형식으로 자연스러운 반말 대사 여섯 개와 해설을 다시 써 주세요."
            print(f"[LiarGame] draft {attempt + 1}: {exc}", flush=True)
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

    session_id = secrets.token_urlsafe(18)
    SESSIONS[session_id] = Session(pages=pages)
    return {
        "session_id": session_id,
        "filename": pdf.filename,
        "pages": len(pages),
        "concepts": candidate_concepts(pages),
        "excerpt": safe_excerpt(" ".join(pages), 260),
    }


@app.post('/api/start')
def start(r: StartRequest):
    uploaded = get_session(r.session_id)
    first = " ".join(r.first_concept.split())
    second = " ".join(r.second_concept.split())
    if min(len(first), len(second)) < 2:
        raise HTTPException(400, '두 제시어를 각각 두 글자 이상 입력하세요.')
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
            config, concept, liar_concept, source_a, source_b, liar, answer_pattern, len(evidence)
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
