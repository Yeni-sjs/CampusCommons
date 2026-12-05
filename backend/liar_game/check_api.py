"""Contract checks for PR #84 using synthetic PDFs and controlled model outputs."""
import io
import os
import re
import unittest
from concurrent.futures import ThreadPoolExecutor
from threading import Event
from unittest.mock import patch

from fastapi.testclient import TestClient
from pypdf import PdfWriter
from pypdf.generic import DecodedStreamObject, DictionaryObject, NameObject

from . import app as service


def study_pdf(lines=None) -> bytes:
    writer = PdfWriter()
    page = writer.add_blank_page(595, 842)
    page[NameObject("/Resources")] = DictionaryObject({
        NameObject("/Font"): DictionaryObject({
            NameObject("/F1"): DictionaryObject({
                NameObject("/Type"): NameObject("/Font"),
                NameObject("/Subtype"): NameObject("/Type1"),
                NameObject("/BaseFont"): NameObject("/Helvetica"),
            }),
        }),
    })
    lines = lines or (
        "Stack:",
        "A Stack removes the last item added first. A Stack is useful for undo operations.",
        "Queue:",
        "A Queue removes the first item added first. A Queue preserves arrival order.",
    )
    stream = DecodedStreamObject()
    stream.set_data(
        ("BT /F1 12 Tf 40 800 Td " + " ".join(f"({line}) Tj 0 -20 Td" for line in lines) + " ET").encode()
    )
    page.replace_contents(stream)
    with io.BytesIO() as output:
        writer.write(output)
        return output.getvalue()


def generated_round():
    return [{"speaker": i, "round": 1, "text": f"먼저 들어온 항목의 순서를 기억해 {i + 1}"} for i in range(6)], {
        "common_explanation": "먼저 넣은 항목이 가장 먼저 나가.",
        "liar_explanation": "가장 최근에 넣은 항목이 먼저 나가.",
        "difference": "들어온 항목을 꺼내는 순서가 달라.",
    }


def sample_comparison():
    return {
        "common_explanation": "마지막에 넣은 항목을 먼저 꺼내.",
        "liar_explanation": "먼저 넣은 항목을 먼저 꺼내.",
        "difference": "꺼내는 순서가 서로 반대야.",
    }


def sample_clues():
    return dict(zip(map(str, range(1, 7)), [
        "가장 최근에 넣은 것부터 먼저 꺼내는 거야.",
        "값을 넣는 쪽이랑 꺼내는 쪽이 같거든.",
        "새 항목이 생기면 맨 위에 올려 두지.",
        "꺼낼 때는 맨 위에 있는 것부터 빼면 돼.",
        "실행 취소할 땐 최근에 한 일부터 되돌리잖아.",
        "줄 서 있는 사람 중 먼저 온 사람이 먼저 들어가지.",
    ]))



class UnityApiChecks(unittest.TestCase):
    def setUp(self):
        service.SESSIONS.clear()
        self.client = TestClient(service.app)
        self.addCleanup(self.client.close)
        self.addCleanup(service.SESSIONS.clear)
        self.enterContext(patch.dict(os.environ, {
            "LIAR_LLM_API_URL": "http://model.invalid/v1/chat/completions",
            "LIAR_LLM_MODEL": "test-model",
            "LIAR_LLM_API_KEY": "",
        }))
        self.pdf = study_pdf()

    def upload(self):
        result = self.client.post("/api/upload", files={"pdf": ("study.pdf", self.pdf, "application/pdf")})
        self.assertEqual(result.status_code, 200, result.text)
        document = result.json()
        self.assertEqual(document["concepts"][:2], ["Stack", "Queue"])
        return document["session_id"]

    def test_only_unity_api_is_exposed(self):
        self.assertEqual(set(service.app.openapi()["paths"]), {"/api/upload", "/api/start", "/api/next", "/api/vote"})
        self.assertEqual(self.client.get("/").status_code, 404)
        self.assertEqual(self.client.post("/api/example").status_code, 404)
        self.assertEqual(self.client.post("/unity/api/start").status_code, 404)

    def test_upload_keeps_pdf_limits_and_rejects_malformed_input(self):
        for filename, payload in (("study.txt", self.pdf), ("study.pdf", b"not a PDF")):
            result = self.client.post("/api/upload", files={"pdf": (filename, payload)})
            self.assertEqual(result.status_code, 400)
        with patch.object(service, "MAX_UPLOAD", 10):
            result = self.client.post("/api/upload", files={"pdf": ("study.pdf", self.pdf)})
        self.assertEqual(result.status_code, 413)
        self.assertFalse(service.SESSIONS)
        self.assertTrue(self.upload())

    def test_ranks_explanations_before_limit_and_filters_generic_headings(self):
        topics = [f"Minor Topic {index}" for index in range(22)]
        early = [f"{name}: This label appears in a short definition." for name in topics]
        pages = ["\n".join(early + [
            "사용 방법",
            "개념 설명",
            "핵심 차이 비교",
            "정렬 조건",
            "아래에 나타난 예제를 한 번 더 확인하세요.",
            "밀도",
            "밀도는 물체의 질량을 부피로 나눈 물리량이다.",
            "힘은 물체의 속도나 운동 방향을 바꿀 수 있는 물리량이다.",
            "과거의 기록은 오래된 일의 순서를 정리한 문서다.",
        ]), "밀도는 같은 부피에서 질량을 비교하는 데 쓰인다."]
        concepts = [item.name for item in service.candidate_concepts(pages)]
        self.assertEqual(len(concepts), 18)
        self.assertEqual(concepts[:2], ["밀도", "힘"])
        self.assertTrue({"사용 방법", "개념 설명", "핵심 차이 비교", "정렬 조건"}.isdisjoint(concepts))

    def test_deduplicates_an_explicit_alias(self):
        pages = [
            "확산 (Diffusion)\n"
            "확산이란 입자가 농도가 높은 곳에서 낮은 곳으로 퍼지는 현상이다.\n"
            "Diffusion is a movement of particles down a concentration gradient.\n"
            "대류는 유체가 이동하면서 열을 전달하는 과정이다."
        ]
        self.assertEqual([item.name for item in service.candidate_concepts(pages)], ["확산", "대류"])

    def test_combines_wrapped_definitions_and_recognizes_comparison_heading(self):
        pages = [
            "관성\n관성이란 외부의 힘이 작용하지 않을 때\n"
            "물체가 현재의 운동 상태를 그대로 유지하는 성질이다.\n"
            "운동량은 물체의 질량과 속도를 곱한 물리량이다.\n"
            "관성과 운동량의 차이"
        ]
        items = {item.name: item for item in service.candidate_concepts(pages)}
        self.assertEqual(set(items), {"관성", "운동량"})
        self.assertEqual(items["관성"].compared_with, {"운동량"})
        self.assertTrue(any("작용하지 않을 때 물체가" in line for line in items["관성"].evidence))

    def test_upload_distinguishes_pdf_text_failure_from_insufficient_concepts(self):
        blank = io.BytesIO()
        writer = PdfWriter()
        writer.add_blank_page(595, 842)
        writer.write(blank)
        no_text = self.client.post("/api/upload", files={"pdf": ("blank.pdf", blank.getvalue())})
        no_concepts = self.client.post("/api/upload", files={"pdf": (
            "guide.pdf", study_pdf(("Usage Guide:", "Please select two labels before you continue.")),
        )})
        self.assertEqual(no_text.status_code, 400)
        self.assertIn("OCR", no_text.json()["detail"])
        self.assertEqual(no_concepts.status_code, 422)
        self.assertIn("두 개 찾지 못했어요", no_concepts.json()["detail"])
        self.assertFalse(service.SESSIONS)

    def test_short_korean_label_maps_to_grounded_concept_through_vote(self):
        pages = [
            "스택 (Stack)\n스택은 방금 넣은 항목을 가장 먼저 꺼내는 자료구조다.\n"
            "큐 (Queue)\n큐는 먼저 입력한 항목을 가장 먼저 꺼내는 자료구조다."
        ]
        with patch.object(service, "PdfReader") as read:
            read.return_value.is_encrypted = False
            read.return_value.pages = [unittest.mock.MagicMock(extract_text=lambda: pages[0])]
            response = self.client.post("/api/upload", files={"pdf": ("study.pdf", self.pdf)})
        self.assertEqual(response.status_code, 200, response.text)
        menu = response.json()
        self.assertCountEqual(menu["concepts"], ["스택", "큐 (Queue)"])
        request = {"session_id": menu["session_id"], "first_concept": "큐 (Queue)"}
        self.assertEqual(self.client.post("/api/start", json={**request, "second_concept": "Queue"}).status_code, 400)
        with (
            patch.object(service.secrets, "randbelow", side_effect=[0, 5]),
            patch.object(service, "prepare_dialogue", return_value=generated_round()) as generate,
        ):
            start = self.client.post("/api/start", json={**request, "second_concept": "스택"})
            self.assertEqual(start.status_code, 200, start.text)
            self.assertEqual(generate.call_args.args[1:3], ("큐", "스택"))
        ids = {"session_id": menu["session_id"], "round_id": start.json()["round_id"]}
        for progress in range(2, 8):
            self.assertEqual(self.client.post("/api/next", json={**ids, "progress": progress}).status_code, 200)
        result = self.client.post("/api/vote", json={**ids, "candidate": 5})
        self.assertEqual(result.status_code, 200, result.text)
        self.assertTrue(result.json()["correct"])
        self.assertEqual(result.json()["concept"], "큐")

    def test_requires_two_distinct_pdf_concepts(self):
        token = self.upload()
        for first, second in (("Stack", " stack "), ("Stack", "Graph")):
            result = self.client.post("/api/start", json={
                "session_id": token, "first_concept": first, "second_concept": second
            })
            self.assertEqual(result.status_code, 400)
        self.assertEqual(self.client.post("/api/start", json={"session_id": token, "concept": "Stack"}).status_code, 422)
        self.assertIsNone(service.SESSIONS[token].game)

    def test_round_keeps_roles_private_and_only_generates_once(self):
        session = self.upload()
        roles = []
        for common_index, liar_index in [(0, 0), (1, 5)]:
            with patch.object(service.secrets, "randbelow", side_effect=[common_index, liar_index]) as draw,                     patch.object(service, "prepare_dialogue", side_effect=lambda *args: generated_round()) as generate:
                start = self.client.post("/api/start", json={
                    "session_id": session, "first_concept": "Stack", "second_concept": "Queue",
                })
                self.assertEqual(start.status_code, 200, start.text)
                draw.assert_has_calls([unittest.mock.call(2), unittest.mock.call(6)])
                intro = start.json()
                self.assertEqual(set(intro), {"round_id", "names", "total_turns", "progress", "lines"})
                self.assertEqual(intro["progress"], 1)
                self.assertEqual(intro["total_turns"], 6)
                self.assertEqual([line["speaker"] for line in intro["lines"]], list(range(6)))
                self.assertTrue(all(set(line) == {"speaker", "round", "text"} and line["round"] == 1
                                    for line in intro["lines"]))
                round_id = intro["round_id"]
                roles.append(round_id)
                ids = {"session_id": session, "round_id": round_id}
                if len(roles) > 1:
                    stale = {**ids, "round_id": roles[0]}
                    self.assertEqual(self.client.post("/api/next", json={**stale, "progress": 2}).status_code, 409)
                    self.assertEqual(self.client.post("/api/vote", json={**stale, "candidate": liar_index}).status_code, 409)
                self.assertEqual(self.client.post("/api/vote", json={**ids, "candidate": liar_index}).status_code, 409)
                self.assertEqual(self.client.post("/api/next", json={**ids, "progress": 3}).status_code, 409)
                self.assertEqual(self.client.post("/api/next", json={"session_id": session, "progress": 2}).status_code, 422)
                for progress in range(2, 8):
                    reply = self.client.post("/api/next", json={**ids, "progress": progress})
                    self.assertEqual(reply.status_code, 200, reply.text)
                    self.assertEqual(reply.json(), {"progress": progress, "done": progress == 7})
                    self.assertEqual(self.client.post("/api/next", json={**ids, "progress": progress}).json(), reply.json())
                chosen = liar_index if common_index == 0 else 0
                vote = self.client.post("/api/vote", json={**ids, "candidate": chosen})
                self.assertEqual(vote.status_code, 200)
                result = vote.json()
                self.assertEqual(result["correct"], chosen == liar_index)
                self.assertEqual((result["chosen"], result["liar"]), (chosen, liar_index))
                self.assertEqual((result["chosen_name"], result["liar_name"]), (service.NAMES[chosen], service.NAMES[liar_index]))
                self.assertEqual(
                    (result["concept"], result["liar_concept"]),
                    ("Stack", "Queue") if common_index == 0 else ("Queue", "Stack"),
                )
                self.assertTrue(result["difference"])
                self.assertEqual(self.client.post("/api/vote", json={**ids, "candidate": chosen}).json(), result)
                self.assertEqual(self.client.post("/api/vote", json={**ids, "candidate": 1}).status_code, 409)
                generate.assert_called_once()
        self.assertNotEqual(roles[0], roles[1])

    def test_model_failure_does_not_publish_unverified_speech(self):
        token = self.upload()
        body = {"session_id": token, "first_concept": "Stack", "second_concept": "Queue"}
        with patch.object(service, "llm_json", side_effect=service.ModelResponseError("json_format")) as model:
            failed = self.client.post("/api/start", json=body)
            self.assertEqual(failed.status_code, 502)
            self.assertEqual(model.call_count, 3)
        self.assertIsNone(service.SESSIONS[token].game)
        self.assertFalse(service.SESSIONS[token].preparing)
        with patch.object(service, "prepare_dialogue", return_value=generated_round()):
            self.assertEqual(self.client.post("/api/start", json=body).status_code, 200)

    def test_clue_tone_checks_sentence_endings_without_rewriting(self):
        pattern = re.compile(r"Stack|Queue", re.IGNORECASE)
        for line in (
            "이건 먼저 넣은 것부터 차례대로 꺼내는 구조야.",
            "마지막에 넣은 것을 먼저 꺼내. -지",
            "왜 그런 거야? 마지막에 넣은 것부터 먼저 꺼내거든.",
            "최근에 저장한 값을 가장 먼저 꺼낸다.",
            "최근에 들어온 항목이 먼저 나가는 구조이다.",
            "값을 꺼내면 가장 가까운 항목부터 처리된다",
            "빠른 검색을 위해 위치를 따로 저장하는 것이다.",
            "사용한 위치를 따로 기억하는 구조입니다.",
            "시간이 지나면 이전 값부터 없어져요.",
            "최근 값을 먼저 꺼낸다. 먼저 넣은 값은 맨 밑에 있거든.",
            "가장자리에서 값을 꺼낼 수 있음.",
        ):
            with self.subTest(line=line):
                self.assertIsNotNone(service.clue_issue(line, pattern))
        for line in (
            "제일 늦게 넣은 것부터 차례대로 꺼내는 구조야.",
            "새 항목은 맨 뒤로 간다고 보면 돼.",
            "마지막으로 한 일이 맨 위에 남는 셈이지.",
            "먼저 들어온 항목을 찾으려면 처음부터 다 확인해야 하잖아.",
        ):
            with self.subTest(line=line):
                self.assertIsNone(service.clue_issue(line, pattern))

    def test_overused_closing_only_flags_later_repetitions(self):
        pattern = re.compile(r"Stack|Queue", re.IGNORECASE)
        lines = [
            "변경 내역을 거꾸로 살펴보는 방식이야.",
            "열려 있는 가장 최근의 작업을 찾는 방식이야.",
            "새 기록을 가장 위쪽에 올려놓는 방식이야.",
            "오래된 기록보다 최근 기록을 먼저 쓰는 방식이야.",
            "무엇을 먼저 빼야 할지 시간을 기준으로 결정하는 방식이야.",
            "한 번에 전부 끄집어내지 않아서 편하거든.",
        ]
        issues = service.find_clue_issues(dict(enumerate(lines, start=1)), pattern)
        self.assertEqual(set(issues), {5})
        self.assertIn("'방식이야'", issues[5][1])

    def test_retries_tone_leaks_and_fact_errors_preserving_verified_lines(self):
        session = self.upload()
        comparison = sample_comparison()
        first = sample_clues() | {
            "1": "가장 최근에 추가한 원소부터 제거한다.",
            "2": "같은 끝에서 값을 넣고 꺼냅니다.",
            "3": "Stack은 맨 위에 새 항목을 올려 두잖아.",
            "4": "먼저 넣은 항목을 먼저 꺼내는 구조야.",
        }
        retry = {
            "1": "가장 최근에 넣은 것부터 먼저 꺼내는 거야.",
            "2": "값을 넣는 쪽이랑 꺼내는 쪽이 같거든.",
            "3": "새 항목이 생기면 맨 위에 올려 두지.",
            "4": "꺼낼 때는 맨 위에 있는 것부터 빼면 돼.",
        }
        expected = list((first | retry).values())
        responses = [first | comparison, dict.fromkeys(first | comparison, True) | {"4": False},
                     retry, dict.fromkeys(retry, True)]
        with (
            patch.object(service.secrets, "randbelow", side_effect=[0, 5]),
            patch.object(service, "llm_json", side_effect=responses) as model,
            self.assertLogs("uvicorn.error", level="INFO") as logs,
        ):
            response = self.client.post("/api/start", json={
                "session_id": session, "first_concept": "Stack", "second_concept": "Queue",
            })
        self.assertEqual(response.status_code, 200, response.text)
        self.assertEqual([line["text"] for line in response.json()["lines"]], expected)
        self.assertEqual(service.SESSIONS[session].game.comparison, comparison)
        self.assertEqual(model.call_count, 4)
        generation, review, rewrite, final_review = model.call_args_list
        self.assertIn("이건 매 순간 가장 좋아 보이는 선택을 하는 방식이야.", generation.args[1])
        self.assertIn("이건 먼저 넣은 것부터 차례대로 꺼내는 구조야.", generation.args[1])
        self.assertNotRegex(generation.args[1], r"Stack|Queue")
        self.assertIn("Queue", review.args[1])
        clue_schema = generation.kwargs["schema"]["properties"]["1"]
        self.assertRegex("먼저 넣은 걸 먼저 꺼내는 구조야.", clue_schema["pattern"])
        self.assertNotRegex("먼저 넣은 걸 먼저 꺼내는 구조입니다.", clue_schema["pattern"])
        self.assertIsNotNone(service.clue_issue("들어온 값을 먼저 꺼내는 구조이죠.", re.compile("Queue")))
        self.assertIn("말끝, 개념 이름 사용은 이 사실 판정에서 평가하지 마", review.args[1])
        self.assertIn(first["1"], rewrite.args[1])
        self.assertNotIn(first["3"], rewrite.args[1])
        self.assertNotIn(first["4"], rewrite.args[1])
        self.assertIn("이 개념은 맨 위에 새 항목을 올려 두잖아.", rewrite.args[1])
        self.assertIn(expected[0], final_review.args[1])
        for call in (rewrite, final_review):
            self.assertEqual(call.kwargs["schema"]["required"], ["1", "2", "3", "4"])
        for reason in ("tone", "term_leak", "accuracy"):
            self.assertTrue(any(f"reason={reason} " in message for message in logs.output))

    def test_conflicting_multi_sentence_clue_is_not_reused_even_if_model_approves_it(self):
        malformed = "먼저 넣은 데이터부터 꺼내는 구조야. 처음에 넣은 데이터가 마지막에 나가."
        draft = sample_clues() | sample_comparison() | {"6": malformed}
        replacement = {"6": sample_clues()["6"]}
        with patch.object(service, "llm_json", side_effect=[
            draft, dict.fromkeys(draft, True), replacement, {"6": True},
        ]) as model:
            session = self.upload()
            result = self.client.post("/api/start", json={
                "session_id": session, "first_concept": "Stack", "second_concept": "Queue",
            })
        self.assertEqual(result.status_code, 200, result.text)
        self.assertEqual(result.json()["lines"][5]["text"], replacement["6"])
        self.assertNotIn(malformed, model.call_args_list[2].args[1])
        pattern = model.call_args_list[0].kwargs["schema"]["properties"]["6"]["pattern"]
        self.assertNotRegex(malformed, pattern)

    def test_retries_only_comparison_and_keeps_confirmed_speech(self):
        draft = sample_clues() | sample_comparison()
        review = dict.fromkeys(draft, True) | {"difference": False}
        different = {"difference": "마지막에 넣은 쪽과 먼저 넣은 쪽 중 무엇을 꺼내는지가 달라."}
        with (
            patch.object(service.secrets, "randbelow", side_effect=[0, 5]),
            patch.object(service, "llm_json", side_effect=[draft, review, different, {"difference": True}]) as model,
            self.assertLogs("uvicorn.error", level="INFO") as logs,
        ):
            session = self.upload()
            response = self.client.post("/api/start", json={
                "session_id": session, "first_concept": "Stack", "second_concept": "Queue",
            })
        self.assertEqual(response.status_code, 200, response.text)
        self.assertEqual([line["text"] for line in response.json()["lines"]], list(sample_clues().values()))
        self.assertEqual(service.SESSIONS[session].game.comparison, sample_comparison() | different)
        for call in model.call_args_list[2:]:
            self.assertEqual(call.kwargs["schema"]["required"], ["difference"])
        self.assertTrue(any("reason=comparison_validation fields=difference" in message for message in logs.output))

    def test_retries_malformed_review_without_regenerating_any_clues(self):
        draft = sample_clues() | sample_comparison()
        verdict = dict.fromkeys(draft, True)
        with (
            patch.object(service, "llm_json", side_effect=[
                draft, service.ModelResponseError("response_length"), verdict | {"2": "true"}, {"2": True},
            ]) as model,
            self.assertLogs("uvicorn.error", level="INFO") as logs,
        ):
            session = self.upload()
            response = self.client.post("/api/start", json={
                "session_id": session, "first_concept": "Stack", "second_concept": "Queue",
            })
        self.assertEqual(response.status_code, 200, response.text)
        self.assertEqual(model.call_count, 4)
        for call in model.call_args_list[1:]:
            self.assertEqual(call.kwargs["schema"]["properties"]["2"]["type"], "boolean")
        self.assertEqual(model.call_args.kwargs["schema"]["required"], ["2"])
        self.assertTrue(any("phase=review reason=response_length " in message for message in logs.output))
        self.assertTrue(any("reason=json_format fields=2" in message for message in logs.output))

    def test_unresolved_formal_speech_is_never_published(self):
        session = self.upload()
        clues = dict.fromkeys(sample_clues(), "나중에 들어온 값을 먼저 반환한다.")
        draft = clues | sample_comparison()
        with (
            patch.object(service, "llm_json", side_effect=[
                draft, dict.fromkeys(draft, True), clues, dict.fromkeys(clues, True), clues, dict.fromkeys(clues, True),
            ]) as model,
            self.assertLogs("uvicorn.error", level="INFO"),
        ):
            response = self.client.post("/api/start", json={
                "session_id": session, "first_concept": "Stack", "second_concept": "Queue",
            })
        self.assertEqual(response.status_code, 502, response.text)
        self.assertEqual(model.call_count, 6)
        self.assertIsNone(service.SESSIONS[session].game)
        self.assertFalse(service.SESSIONS[session].preparing)

    def test_pdf_reference_followed_by_a_korean_particle_is_not_a_clue(self):
        line = "PDF에서는 두 개념이 차이를 시험하기 좋은 조합이라고 말해."
        issue = service.clue_issue(line, re.compile("동적 계획법|Queue"))
        self.assertEqual(issue[0], "clue_format")

    def test_definition_is_kept_when_the_next_wrapped_sentence_is_an_instruction(self):
        pages = [
            "동적 계획법 ↔ 그리디 알고리즘 : 차이를 시험하기 좋은 조합입니다.",
            "동적 계획법은 이미 계산한 부분 문제의 답을 저장해 반복 계산을 줄이는 방식이다. 적용할 때는\n"
            "문제를 상태와 점화식으로 나타낼 수 있는지 확인해야 한다.",
        ]
        evidence = service.evidence_for(pages, "동적 계획법", "큐")
        self.assertEqual(evidence, [
            (2, "동적 계획법은 이미 계산한 부분 문제의 답을 저장해 반복 계산을 줄이는 방식이다.")
        ])
        proof = service.pdf_reference_text(pages, "동적 계획법", "큐", evidence)
        self.assertNotIn("시험하기 좋은 조합", proof)

    def test_prefers_a_wrapped_definition_to_boilerplate_and_unrelated_mentions(self):
        pages = [
            "제시어 후보: 큐 / 스택\n너비 우선 탐색에서는 큐(Queue)를 사용한다.",
            "큐\n큐는 먼저 입력한 항목을 가장 먼저 꺼내는 자료구조다. 입력과 출력 위치를\n"
            "구분하는 것이 일반적이다.\n핵심 차이 비교\n스택은 나중에 들어온 값을 먼저 꺼낸다.",
        ]
        evidence = service.evidence_for(pages, "큐", "스택")
        self.assertEqual(evidence, [
            (2, "큐는 먼저 입력한 항목을 가장 먼저 꺼내는 자료구조다. 입력과 출력 위치를 구분하는 것이 일반적이다.")
        ])
        proof = service.pdf_reference_text(pages, "큐", "스택", evidence)
        self.assertNotIn("제시어 후보", proof)
        self.assertNotIn("너비 우선 탐색", proof)

    def test_model_parser_separates_truncation_from_invalid_json(self):
        for content, finish, expected in (
            ('{"1":"valid"}', "length", "response_length"),
            ('{"1":', "stop", "json_format"),
            ('["value"]', "stop", "json_format"),
            (None, "stop", "json_format"),
        ):
            with self.subTest(content=content, finish=finish):
                with self.assertRaises(service.ModelResponseError) as error:
                    service.parse_model_response({"choices": [{"finish_reason": finish, "message": {"content": content}}]})
                self.assertEqual(error.exception.reason, expected)
        valid = {"choices": [{"finish_reason": "stop", "message": {"content": '{"1":true}'}}]}
        self.assertEqual(service.parse_model_response(valid), {"1": True})


    def test_parallel_start_is_rejected_during_generation(self):
        token = self.upload()
        body = {"session_id": token, "first_concept": "Stack", "second_concept": "Queue"}
        preparing, release = Event(), Event()

        def slow_model(*args):
            preparing.set()
            if not release.wait(timeout=5):
                raise TimeoutError("test did not release the generation")
            return generated_round()

        def request_start():
            with TestClient(service.app) as client:
                return client.post("/api/start", json=body)

        with patch.object(service, "prepare_dialogue", side_effect=slow_model):
            with ThreadPoolExecutor(max_workers=1) as worker:
                start = worker.submit(request_start)
                try:
                    self.assertTrue(preparing.wait(timeout=5))
                    self.assertEqual(self.client.post("/api/start", json=body).status_code, 409)
                    self.assertIsNone(service.SESSIONS[token].game)
                finally:
                    release.set()
                self.assertEqual(start.result(timeout=5).status_code, 200)