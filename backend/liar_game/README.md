# Unity 라이어 게임 API

마피아 룸 Unity 클라이언트가 업로드한 PDF에서 제시어 후보를 찾습니다. 서버가 서로 다른 두 제시어의 역할을 무작위로 배정하고 Qwen으로 검증한 대사 6개를 세션에 저장합니다. Unity가 발언 표시, 투표 UI와 시네마틱을 담당합니다.

## 실행

저장소 루트에서 라이어 게임 전용 Python 환경을 사용합니다. 아래는 PowerShell 예시입니다.

    python -m pip install -r backend/liar_game/requirements.txt
    $env:LIAR_LLM_API_URL = 'http://127.0.0.1:9931/v1/chat/completions'
    $env:LIAR_LLM_MODEL = '<로컬 서버의 모델 ID>'
    python -m uvicorn backend.liar_game.app:app --host 127.0.0.1 --port 8000 --workers 1

인증을 요구하는 모델 서버에서는 LIAR_LLM_API_KEY를 실행 환경에서 설정합니다. 키를 설정하면 Bearer 헤더로 보냅니다.

PR #84의 MafiaSession 프리팹에서 LiarGameBackend의 Base Url은 API 접두사 없이 서비스 주소를 사용합니다. 로컬 기본값은 http://127.0.0.1:8000입니다. 팀 API가 8000을 점유한 환경에서는 다른 포트로 실행하고 Base Url도 그 포트에 맞춥니다.

## 요청과 응답

| POST 경로 | 요청 | 성공 응답 |
|---|---|---|
| /api/upload | multipart 파일 필드 pdf | session_id, filename, pages, concepts, excerpt |
| /api/start | session_id, first_concept, second_concept | round_id, names, total_turns, progress=1, lines |
| /api/next | session_id, round_id, progress | progress, done |
| /api/vote | session_id, round_id, candidate | correct, chosen, chosen_name, liar, liar_name, concept, liar_concept, common_explanation, liar_explanation, difference |

- PDF는 최대 40MB·100페이지입니다. 추출 가능한 텍스트가 있어야 제시어의 근거를 찾을 수 있습니다.
- /api/start 응답의 lines에는 speaker, round, text만 들어갑니다. 이름 배열과 배열 순서는 Unity의 NPC 6명과 일치합니다. 제시어 역할과 라이어 이름은 성공한 투표 응답에서 처음 공개합니다.
- progress는 2부터 7까지 순서대로 보내며, 7에서 대화가 끝납니다. 저장된 진행만 확인하므로 추가 AI 생성 요청은 발생하지 않습니다.
- 이전 round_id, 턴 건너뛰기, 대화 종료 전 투표에는 409가 반환됩니다. 같은 선택의 투표를 재시도하면 같은 결과를 반환합니다. Qwen 연결 설정이 없거나 대사·해설 검증에 실패하면 라운드를 생성하지 않습니다.
- 세션과 라운드는 한 서버 프로세스의 메모리에 저장합니다. 서버 재시작 후에는 PDF를 다시 업로드해야 합니다. 다중 워커나 공용 서버 배포에 필요한 세션 공유 및 접근 정책은 별도 적용 대상입니다.

## 발언 생성 진단

- 게임 시작 시 PDF 정의와 설명을 근거로 대사와 해설을 생성합니다. 모델 서버의 OpenAI 호환 채팅 경로는 JSON Schema 응답 제한을 지원해야 합니다. 대사는 반말 종결을 지정하고, 사실·말투 검증을 통과한 항목은 보존합니다.
- 서버 로그에서 같은 dialogue 식별자의 phase, reason, fields를 확인합니다. 숫자 키는 NPC 발언, 이름이 있는 키는 개념 해설 항목입니다.
- reason 값은 accuracy(사실), tone(말투), term_leak(제시어 또는 역할 노출), json_format(응답 형식), comparison_validation(해설의 사실), response_length(모델 응답 잘림), field_length(개별 항목 길이)로 구분합니다. PDF 본문과 발언 원문은 진단 로그에 남기지 않습니다.

## 계약 검사

    python -m pip install -r backend/liar_game/requirements-test.txt
    python -m unittest backend.liar_game.check_api -v

검사는 합성 PDF와 제어한 모델 응답으로 네 경로와 라운드 상태를 확인합니다. 실행한 Unity·Qwen 검증 범위는 작업 문서에서 확인할 수 있습니다. [CC-85 검증 기록](../../docs/tasks/cc-85.md)