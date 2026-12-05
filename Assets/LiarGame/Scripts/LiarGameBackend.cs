using System;
using System.Collections;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace CampusCommons.LiarGame
{
    /// <summary>
    /// FastAPI client for the current Python PDF liar game.
    /// Keeps the Python backend as the source of truth for all game state.
    /// </summary>
    public sealed class LiarGameBackend : MonoBehaviour
    {
        [Tooltip("Local PC: http://127.0.0.1:8000. For another PC, use the server machine's reachable address.")]
        [SerializeField] private string baseUrl = "http://127.0.0.1:8000";
        [SerializeField, Range(15, 300)] private int timeoutSeconds = 240;

        public string BaseUrl => baseUrl.TrimEnd('/');
        public string SessionId { get; private set; }
        private string roundId;
        public bool HasSession => !string.IsNullOrEmpty(SessionId);

        [Serializable]
        public class UploadResponse
        {
            public string session_id;
            public string filename;
            public int pages;
            public string[] concepts;
            public string excerpt;
        }

        [Serializable]
        public class StartResponse
        {
            public string[] names;
            public string round_id;
            public int progress;
            public NpcMessage[] lines;
            public int total_turns;
        }

        [Serializable]
        public class NpcMessage
        {
            public int speaker;
            public int round;
            public string text;
        }

        [Serializable]
        public class NextResponse
        {
            public bool done;
            public int progress;
        }

        [Serializable]
        public class VoteResponse
        {
            public bool correct;
            public int chosen;
            public string chosen_name;
            public int liar;
            public string liar_name;
            public string concept;
            public string liar_concept;
            public string common_explanation;
            public string liar_explanation;
            public string difference;
        }

        [Serializable]
        private class StartBody
        {
            public string session_id;
            public string first_concept;
            public string second_concept;
        }
        [Serializable] private class TurnBody { public string session_id; public string round_id; public int progress; }
        [Serializable] private class VoteBody { public string session_id; public string round_id; public int candidate; }
        [Serializable] private class ErrorBody { public string detail; }

        public void UploadPdf(string filePath, Action<UploadResponse> onSuccess, Action<string> onError)
        {
            StartCoroutine(UploadPdfRoutine(filePath, onSuccess, onError));
        }

        public void StartGame(string firstConcept, string secondConcept, Action<StartResponse> onSuccess, Action<string> onError)
        {
            if (!EnsureSession(onError)) return;
            StartCoroutine(PostJson("/api/start", JsonUtility.ToJson(new StartBody
            {
                session_id = SessionId, first_concept = firstConcept, second_concept = secondConcept
            }), json =>
            {
                var response = JsonUtility.FromJson<StartResponse>(json);
                if (response == null || string.IsNullOrEmpty(response.round_id) || response.progress != 1
                    || response.names?.Length != 6 || response.lines?.Length != 6 || response.total_turns != 6)
                {
                    onError?.Invoke("검증된 참가자 발언 여섯 개를 받지 못했습니다.");
                    return;
                }
                for (int index = 0; index < response.lines.Length; index++)
                {
                    var line = response.lines[index];
                    if (line == null || line.speaker != index || line.round != 1
                        || string.IsNullOrWhiteSpace(line.text) || string.IsNullOrWhiteSpace(response.names[index]))
                    {
                        onError?.Invoke("참가자 또는 발언 순서가 올바르지 않습니다.");
                        return;
                    }
                }
                roundId = response.round_id;
                onSuccess?.Invoke(response);
            }, onError));
        }

        public void AcknowledgeTurn(int progress, Action<NextResponse> onSuccess, Action<string> onError)
        {
            if (!EnsureRound(onError)) return;
            StartCoroutine(PostJson("/api/next", JsonUtility.ToJson(new TurnBody
            {
                session_id = SessionId, round_id = roundId, progress = progress
            }), json =>
            {
                var response = JsonUtility.FromJson<NextResponse>(json);
                if (response == null || response.progress != progress || response.done != (progress == 7))
                {
                    onError?.Invoke("서버에서 발언 순서를 확인하지 못했습니다.");
                    return;
                }
                onSuccess?.Invoke(response);
            }, onError, 10));
        }

        public void Vote(int candidate, Action<VoteResponse> onSuccess, Action<string> onError)
        {
            if (!EnsureRound(onError)) return;
            StartCoroutine(PostJson("/api/vote", JsonUtility.ToJson(new VoteBody
            {
                session_id = SessionId, round_id = roundId, candidate = candidate
            }), json =>
            {
                var response = JsonUtility.FromJson<VoteResponse>(json);
                if (response == null || response.chosen != candidate || response.liar < 0 || response.liar >= 6
                    || string.IsNullOrWhiteSpace(response.liar_name) || string.IsNullOrWhiteSpace(response.chosen_name)
                    || string.IsNullOrWhiteSpace(response.concept) || string.IsNullOrWhiteSpace(response.liar_concept)
                    || string.IsNullOrWhiteSpace(response.common_explanation)
                    || string.IsNullOrWhiteSpace(response.liar_explanation) || string.IsNullOrWhiteSpace(response.difference))
                {
                    onError?.Invoke("투표 결과 응답을 해석하지 못했습니다.");
                    return;
                }
                onSuccess?.Invoke(response);
            }, onError));
        }

        private bool EnsureRound(Action<string> onError)
        {
            if (HasSession && !string.IsNullOrEmpty(roundId)) return true;
            onError?.Invoke("먼저 게임을 시작해야 합니다.");
            return false;
        }

        private bool EnsureSession(Action<string> onError)
        {
            if (HasSession) return true;
            onError?.Invoke("먼저 PDF 또는 예제를 불러와야 합니다.");
            return false;
        }

        private IEnumerator UploadPdfRoutine(string filePath, Action<UploadResponse> onSuccess, Action<string> onError)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                onError?.Invoke("PDF 경로를 확인하세요. 파일이 존재하지 않습니다.");
                yield break;
            }
            if (!filePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                onError?.Invoke("PDF 파일만 업로드할 수 있습니다.");
                yield break;
            }
            var info = new FileInfo(filePath);
            if (info.Length > 40L * 1024L * 1024L)
            {
                onError?.Invoke("PDF 용량은 40MB 이하여야 합니다.");
                yield break;
            }

            byte[] bytes;
            try { bytes = File.ReadAllBytes(filePath); }
            catch (Exception e)
            {
                onError?.Invoke("파일을 읽을 수 없습니다: " + e.Message);
                yield break;
            }

            var form = new WWWForm();
            form.AddBinaryData("pdf", bytes, Path.GetFileName(filePath), "application/pdf");
            using (var request = UnityWebRequest.Post(BaseUrl + "/api/upload", form))
            {
                request.timeout = timeoutSeconds;
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke(ReadError(request));
                    yield break;
                }
                UploadResponse response;
                try { response = JsonUtility.FromJson<UploadResponse>(request.downloadHandler.text); }
                catch (Exception e) { onError?.Invoke("업로드 응답 파싱 실패: " + e.Message); yield break; }
                if (response == null || string.IsNullOrWhiteSpace(response.session_id))
                {
                    onError?.Invoke("서버가 session_id를 반환하지 않았습니다.");
                    yield break;
                }
                SessionId = response.session_id;
                roundId = null;
                onSuccess?.Invoke(response);
            }
        }

        private IEnumerator PostJson(string path, string json, Action<string> onSuccess, Action<string> onError, int requestTimeout = 0)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            using (var request = new UnityWebRequest(BaseUrl + path, UnityWebRequest.kHttpVerbPOST))
            {
                request.uploadHandler = new UploadHandlerRaw(body);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json; charset=utf-8");
                request.timeout = requestTimeout > 0 ? requestTimeout : timeoutSeconds;
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke(ReadError(request));
                    yield break;
                }
                try { onSuccess?.Invoke(request.downloadHandler.text); }
                catch (Exception e) { onError?.Invoke("응답 처리 실패: " + e.Message); }
            }
        }

        private static string ReadError(UnityWebRequest request)
        {
            var raw = request.downloadHandler != null ? request.downloadHandler.text : "";
            string detail = raw;
            try
            {
                var parsed = JsonUtility.FromJson<ErrorBody>(raw);
                if (parsed != null && !string.IsNullOrEmpty(parsed.detail)) detail = parsed.detail;
            }
            catch { /* FastAPI validation errors can contain arrays; keep the raw response. */ }
            if (string.IsNullOrWhiteSpace(detail)) detail = request.error;
            return $"HTTP {request.responseCode}: {detail}";
        }
    }
}
