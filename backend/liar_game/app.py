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
    "핵심 조건부터 담백하게 짚어 줘.",
    "친구한테 조건과 결과를 짧게 이어서 말해.",
    "어려운 말 대신 핵심 원리를 짧게 풀어 줘.",
    "PDF에서 뒷받침하는 사례를 가볍게 꺼내 봐.",
    "어떤 조건에서 성립하는지 짚어 줘.",
    "실제로 뭐가 달라지는지 일상적인 말로 들려줘.",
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
            {
                "role": "system",
                "content": (
                    "교육용 추리 게임의 발언을 작성하거나 검토하는 도우미입니다. "
                    "발언은 대학생 친구들이 토론 중 친구에게 한마디 건네는 자연스러운 한국어 반말로 씁니다. "
                    "검토 요청에는 배정 개념의 정확성과 말투를 함께 확인합니다. "
                    "PDF는 사실을 확인하는 자료로만 읽고 요청된 JSON 객체만 출력합니다."
                ),
            },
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


CLUE_TONE_EXAMPLES = (
    ("이 알고리즘은 각 단계에서 최적의 선택을 수행한다.", "이건 매 순간 가장 좋아 보이는 선택을 하는 방식이야."),
    ("이 자료구조는 먼저 입력된 요소가 먼저 출력되는 특징을 가진다.", "이건 먼저 넣은 것부터 차례대로 꺼내는 구조야."),
)
FORMAL_CLUE_ENDING = re.compile(
    r"""(?:[가-힣](?:다|요|함|됨|임)|있음|없음|같음|시오|습니까|하오)(?=["'”’)]*\s*(?:[.!?。！？…]|$))"""
)


def clue_issue(clue, answer_pattern):
    if not 12 <= len(clue) <= 130 or not re.search(r"[가-힣]", clue) or re.search(r"[\r\n]", clue):
        return "한국어 반말로 짧은 설명 한 문장을 써."
    if re.search(r"[?？]", clue):
        return "물음표와 질문 도입을 빼고 배정받은 사실부터 한 문장으로 말해."
    if re.search(r"(?:^|\s)[-~–—]\s*[가-힣]", clue):
        return "말투 예시의 어미 표기를 문장 뒤에 붙이지 말고, 온전한 반말 한 문장으로만 말해."
    if any(clue.rstrip(".!。") == sample.rstrip(".!。") for _, sample in CLUE_TONE_EXAMPLES):
        return "말투 예시를 복사했어. 해당 NPC의 PDF 근거를 토대로 다른 문장을 써."
    if answer_pattern.search(clue) or re.search(r"제시어|라이어|\[개념명\]", clue):
        return "배정받은 개념의 핵심 특징만 말하고, 개념명·번역명·역할은 말하지 마."
    if FORMAL_CLUE_ENDING.search(clue):
        return "문어체나 존댓말 문장을 친구에게 직접 말하듯 자연스러운 반말로 다시 써."
    return None


def find_clue_issues(lines, answer_pattern):
    issues = {}
    ending_counts = {}
    for number, clue in enumerate(lines, start=1):
        issue = clue_issue(clue, answer_pattern)
        if issue:
            issues[number] = issue
            continue
        last_word = clue.rstrip(".!。！…”’").rsplit(maxsplit=1)[-1]
        count = ending_counts.get(last_word, 0) + 1
        ending_counts[last_word] = count
        if count > 4:
            issues[number] = (
                f"다른 NPC 다수가 '{last_word}'로 끝냈어. 이 번호에는 '{last_word}'를 쓰지 마. "
                "같은 사실을 '-지', '-거든', '-라고 보면 돼'처럼 문맥에 맞는 다른 반말 문장으로 풀어."
            )
    return issues


def check_draft(draft):
    clues = draft.get("clues")
    if not isinstance(clues, list) or len(clues) != len(NAMES):
        raise ValueError("Expected six ordered clues")
    if any(not isinstance(clue, str) for clue in clues):
        raise ValueError("Expected text clues")
    lines = [clue.strip().strip('“”"').strip() for clue in clues]
    comparison = {key: draft.get(key) for key in COMPARISON_KEYS}
    if any(not isinstance(value, str) or not 8 <= len(value.strip()) <= 180 for value in comparison.values()):
        raise ValueError("Invalid comparison")
    return lines, {key: value.strip() for key, value in comparison.items()}


def prepare_dialogue(config, concept, liar_concept, source_a, source_b, liar, answer_pattern, common_facts):
    common_sources = source_a.splitlines()[:common_facts]
    liar_source = source_b.splitlines()[0]
    assigned_facts = [
        (liar_concept, liar_source) if index == liar
        else (concept, common_sources[(index - (index > liar)) % len(common_sources)])
        for index in range(len(NAMES))
    ]
    assignments = [
        f"{number}. {name} | 이 번호의 개념: {topic} | PDF 근거: {fact}"
        for number, (name, (topic, fact)) in enumerate(zip(NAMES, assigned_facts), start=1)
    ]
    draft_assignments = "\n".join(
        f"{number}. {name} | 이 번호의 개념: {topic} | PDF 근거: "
        f"{answer_pattern.sub('[개념명]', fact)} | 말하는 성격: {persona}"
        for number, (name, persona, (topic, fact)) in enumerate(zip(NAMES, PERSONAS, assigned_facts), start=1)
    )
    tone_examples = "\n".join(
        f'잘못된 예시: "{formal}"\n올바른 예시: "{casual}"' for formal, casual in CLUE_TONE_EXAMPLES
    )
    context = f"""[두 개념의 PDF 근거]
{concept}:
{source_a}
{liar_concept}:
{source_b}"""
    draft_context = f"""[두 개념의 PDF 근거]
{concept}:
{answer_pattern.sub('[개념명]', source_a)}
{liar_concept}:
{answer_pattern.sub('[개념명]', source_b)}"""
    schema = (
        "JSON 키: clues(대사 1~6의 문자열 배열), common_explanation(첫 번째 개념 설명), "
        "liar_explanation(두 번째 개념 설명), difference(차이점)."
    )
    prompt = f"""같은 수업을 듣는 대학생 친구들과 토론하고 있어. 옆 친구에게 배정받은 개념의 특징을 한마디로 들려줘.
교과서 어미(-이다, -한다, -된다, -것이다, -함)와 존댓말(-입니다, -습니다, -세요, -요)은 쓰지 마.
문맥에 맞는 반말(-이야, -거야, -지, -잖아, -거든, -라고 보면 돼, -인 셈이지)로 말해.
모든 대사를 같은 문장 틀로 시작하거나 끝내지 마. 어미 예시의 기호나 조각을 발언 뒤에 붙이지 마. 각자의 성격을 살리되 과장하지 마.
[말투 예시 — 이 사실은 게임 자료가 아니야]
{tone_examples}
{draft_context}
[대사 1~6의 배정과 출발점]
{draft_assignments}
번호는 clues 배열의 순서야. 첫 번째부터 여섯 번째까지 한 명당 한 문장, 정확히 6개를 작성해. 다수와 다른 개념을 받은 번호까지 빠짐없이 포함해. 각 번호에 적힌 PDF 근거에서 그 번호의 개념에 해당하는 사실 하나를 먼저 골라. 다른 번호의 개념이나 예시의 사실을 대신 설명하지 마.
그 사실을 친구에게 들려주는 20~65자의 한국어 한 문장으로 바꿔. 개념의 이름·번역명·역할은 말하지 마. PDF에 보이는 [개념명]은 발언에 쓰지 말고 그 자리를 생략하거나 '이거', '이 방식'으로 풀어.
자료가 충분하면 실제 PDF의 다른 특징을 골라. 근거가 겹치면 같은 사실을 다른 말로 풀어도 돼. 차이를 만들려고 자료에 없는 과정이나 결과를 덧붙이지 마.
질문이나 다른 사람에게 설명을 요구하는 말, 두 개념의 비교는 대사에 넣지 마.
해설에서만 두 개념의 핵심 설명과 주요 차이를 각각 한 문장으로 써. 개념명은 써도 되지만 PDF가 명시한 조건과 범위는 빼지 마.
{schema}"""
    generation_prompt = prompt
    accepted = {}
    accepted_comparison = None
    for attempt in range(2):
        try:
            draft = llm_json(config, generation_prompt, temperature=0.45, max_tokens=760, timeout=78)
            draft_clues = draft.get("clues")
            if accepted and isinstance(draft_clues, list) and len(draft_clues) == len(NAMES):
                for index, clue in accepted.items():
                    draft_clues[index] = clue
            if accepted_comparison:
                draft.update(accepted_comparison)
            lines, comparison = check_draft(draft)
            local_issues = find_clue_issues(lines, answer_pattern)
            review_lines = "\n".join(
                f"{assignment}\n실제 발언: {json.dumps(line, ensure_ascii=False)}"
                for assignment, line in zip(assignments, lines)
            )
            verdict = llm_json(
                config,
                f"""{context}
[번호별 검토]
{review_lines}
[두 개념의 해설]
{json.dumps(comparison, ensure_ascii=False)}
한 NPC만 나머지 다섯 명과 다른 개념을 배정받는 것이 정상이다. 다른 NPC들과 다른 개념을 말했다는 이유만으로 거절하지 마.
각 번호의 실제 발언에 구체적인 사실이 있는지, 그 번호의 개념을 정확히 설명하는지 하나씩 대조해.
다른 번호에 배정된 개념을 설명하거나 PDF 근거와 충돌하면 그 번호를 rejected에 넣어. PDF를 우선하고 확실히 맞는 일반 지식만 허용해.
한 문장에 맞는 사실과 틀린 결과가 함께 있으면 번호 전체를 rejected에 넣어. 원인과 결과, 앞뒤 순서, 유지와 변화가 뒤집히지 않았는지 확인해.
두 개념 어디에나 들어맞는 모호한 설명, 같은 문장 반복, 이름·번역명·역할 공개, 질문이나 다른 참가자에게 설명을 요구하는 대사도 재작성 대상이야.
대학생 친구가 입으로 말하는 자연스러운 반말이어야 해. 문어체(-이다, -한다, -된다, -것이다, -함), 존댓말, 딱딱한 낭독체를 찾아 해당 번호를 rejected에 넣어.
해설의 두 개념과 차이가 모두 정확하면 comparison_ok를 true로 설정해.
JSON 키는 rejected(재작성할 번호의 정수 배열)와 comparison_ok(참/거짓)야. 각 번호마다 위 기준을 대조해서 결과를 직접 채워.""",
                temperature=0, max_tokens=120, timeout=30
            )
            rejected = verdict.get("rejected")
            valid_numbers = isinstance(rejected, list) and all(
                type(index) is int and 1 <= index <= len(NAMES) for index in rejected
            )
            review_rejected = set(rejected) if valid_numbers else set(range(1, len(NAMES) + 1))
            rejected = sorted(review_rejected | local_issues.keys())
            comparison_ok = verdict.get("comparison_ok") is True
            if not rejected and comparison_ok:
                return [
                    {"speaker": index, "round": 1, "text": text} for index, text in enumerate(lines)
                ], comparison
            print(f"[LiarGame] draft {attempt + 1}: rejected={rejected}, comparison_ok={comparison_ok}", flush=True)
            if valid_numbers:
                accepted = {index: clue for index, clue in enumerate(lines) if index + 1 not in rejected}
            if comparison_ok:
                accepted_comparison = comparison
            revisions = {}
            for number in rejected:
                fact = answer_pattern.sub("[개념명]", assigned_facts[number - 1][1])
                issue = local_issues.get(number, "검토를 통과하지 못했어. 배정 PDF 근거에서 사실을 다시 골라.")
                revision = {"배정 PDF 근거": fact, "지적": issue}
                line = lines[number - 1]
                if number not in review_rejected and not re.search(r"[?？]", line):
                    revision["참고할 문장"] = answer_pattern.sub("[개념명]", line)
                revisions[number] = revision
            approved = [index + 1 for index in accepted]
            comparison_task = (
                "해설은 검증됐으니 각 해설 키의 값은 빈 문자열로 둬."
                if comparison_ok else f"{draft_context}\n두 개념의 해설과 차이도 PDF에 맞게 고쳐."
            )
            generation_prompt = (
                f"재작성할 대사 번호: {rejected}. "
                f"검토 의견: {json.dumps(revisions, ensure_ascii=False)}. "
                "검토한 원문을 그대로 돌려주지 마. 배정 PDF의 사실을 근거로 "
                "개념명·역할·질문 없이 친구에게 말하는 자연스러운 반말 한 문장으로 새로 써. "
                "사실이 맞았으면 그 의미를 유지하고, 틀렸으면 PDF에 맞게 바로잡아. "
                f"clues는 여섯 칸으로 유지해. 다시 쓸 번호만 채우고, 통과한 번호 {approved}에는 빈 문자열을 넣어. "
                f"{comparison_task}\n{schema}"
            )
        except ValueError as exc:
            generation_prompt = prompt + (
                "\n직전 응답의 형식이 맞지 않았어. clues를 1번부터 6번까지 정확히 여섯 칸으로 채워. "
                "다른 개념을 배정받은 NPC와 마지막 번호도 포함했는지 배열 길이를 확인해. "
                "세 가지 해설 필드도 빠짐없이 반환해."
            )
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
