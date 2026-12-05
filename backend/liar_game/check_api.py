"""Contract checks for PR #84 using synthetic PDFs and controlled model outputs."""
import io
import os
import unittest
from concurrent.futures import ThreadPoolExecutor
from threading import Event
from unittest.mock import patch

from fastapi.testclient import TestClient
from pypdf import PdfWriter
from pypdf.generic import DecodedStreamObject, DictionaryObject, NameObject

from . import app as service


def study_pdf() -> bytes:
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
    sentences = (
        "Stack:",
        "A Stack removes the last item added first. A Stack is useful for undo operations.",
        "Queue:",
        "A Queue removes the first item added first. A Queue preserves arrival order.",
    )
    stream = DecodedStreamObject()
    stream.set_data(
        ("BT /F1 12 Tf 40 800 Td " + " ".join(f"({line}) Tj 0 -20 Td" for line in sentences) + " ET").encode()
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
        with patch.object(service, "llm_json", side_effect=ValueError("incomplete model response")) as model:
            failed = self.client.post("/api/start", json=body)
            self.assertEqual(failed.status_code, 502)
            self.assertEqual(model.call_count, 2)
        self.assertIsNone(service.SESSIONS[token].game)
        self.assertFalse(service.SESSIONS[token].preparing)
        with patch.object(service, "prepare_dialogue", return_value=generated_round()):
            self.assertEqual(self.client.post("/api/start", json=body).status_code, 200)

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