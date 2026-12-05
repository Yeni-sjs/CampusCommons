using System;
using System.Collections.Generic;
using UnityEngine;

namespace CampusCommons.LiarGame
{
    [DisallowMultipleComponent]
    public sealed class LiarGameResultCinematic : MonoBehaviour
    {
        [Serializable]
        private struct Shot
        {
            public float yaw;
            [Min(.1f)] public float distance;
            public float height;
            internal Shot(float yaw, float distance, float height)
            {
                this.yaw = yaw;
                this.distance = distance;
                this.height = height;
            }
        }

        private enum Beat { Idle, LowAngle, Left, Right, Rear, AwaitingResult }

        [Header("Camera shots relative to the selected NPC")]
        [SerializeField] private Shot lowAngle = new(0, 2.9f, -.48f);
        [SerializeField] private Shot left = new(85, 3.35f, .5f);
        [SerializeField] private Shot right = new(-85, 3.35f, .5f);
        [SerializeField] private Shot rear = new(170, 3.25f, 1.1f);
        [SerializeField] private Shot finalFront = new(0, 2.85f, .10f);
        [SerializeField, Min(.05f)] private float lowAngleMoveSeconds = 3f;
        [SerializeField, Min(.05f)] private float leftHoldSeconds = 1.5f;
        [SerializeField, Min(.05f)] private float rightHoldSeconds = 1.5f;
        [SerializeField, Min(.05f)] private float rearHoldSeconds = 1.5f;
        [SerializeField, Range(35, 55)] private float closeUpFieldOfView = 41f;

        [Header("Optional audio clips")]
        [SerializeField] private AudioSource musicSource;
        [SerializeField] private AudioSource effectSource;
        [SerializeField] private AudioClip tensionMusic;
        [SerializeField] private AudioClip arrivalSound;
        [SerializeField] private AudioClip correctSound;
        [SerializeField] private AudioClip incorrectSound;
        [SerializeField, Range(0, 1)] private float musicVolume = .34f;
        [SerializeField, Range(0, 1)] private float effectVolume = .62f;
        [SerializeField, Range(0, 1)] private float sharedMusicGain = .30f;

        private readonly List<(AudioSource source, float original, float lowered)> duckedMusic = new();
        private LiarGame3DStage stage;
        private Camera shotCamera;
        private Pose originalPose;
        private Pose openingPose;
        private float originalFieldOfView;
        private float cameraClearance;
        private LiarGame3DStage.RevealTarget target;
        private readonly Pose[] poses = new Pose[5];
        private Beat beat;
        private double beatStartedAt;
        private int npcIndex;
        private bool correct;
        private Action<string> setSubtitle;
        private Action onResultReady;
        private AudioSource playingMusic;
        private AudioSource playingEffects;

        internal void Begin(LiarGame3DStage stage, int index, bool correct,
            Action<string> onSubtitle, Action onReady)
        {
            if (beat != Beat.Idle) return;
            beat = Beat.LowAngle;
            npcIndex = index;
            this.correct = correct;
            this.stage = stage;
            setSubtitle = onSubtitle;
            onResultReady = onReady;

            try
            {
                if (!isActiveAndEnabled || !stage
                    || !stage.TryGetRevealTarget(index, out var camera, out target))
                {
                    PrepareResultFallback();
                    return;
                }

                originalPose = new Pose(camera.transform.position, camera.transform.rotation);
                originalFieldOfView = camera.fieldOfView;
                cameraClearance = camera.nearClipPlane + .14f * stage.CinematicScale;
                Physics.SyncTransforms();
                if (!TryPlaceShot(camera, lowAngle, out poses[0], approach: true)
                    || !TryPlaceShot(camera, left, out poses[1])
                    || !TryPlaceShot(camera, right, out poses[2])
                    || !TryPlaceShot(camera, rear, out poses[3])
                    || !TryPlaceShot(camera, finalFront, out poses[4]))
                {
                    PrepareResultFallback();
                    return;
                }

                shotCamera = camera;
                stage.SetRevealCameraControl(true);
                camera.transform.SetPositionAndRotation(openingPose.position, openingPose.rotation);
                beatStartedAt = Time.unscaledTimeAsDouble;
                setSubtitle?.Invoke("나는…");
                StartTensionMusic();
            }
            catch (Exception error)
            {
                Recover(error);
            }
        }

        private bool TryPlaceShot(Camera camera, Shot shot, out Pose pose, bool approach = false)
        {
            float scale = stage.CinematicScale;
            bool room = scale < 1f;
            int attempts = approach ? 9 : room ? 18 : 6;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                // Offset the opening approach to either side when another NPC obscures it.
                int lift = approach ? attempt : attempt % 6;
                int angle = approach ? attempt : attempt / 6;
                float yaw = shot.yaw + ((angle + 1) / 2) * (angle % 2 == 0 ? -14f : 14f);
                float height = shot.height * scale;
                if (!approach) height += lift * .40f * scale;
                else if (room && height < -.025f) height = Mathf.Min(-.025f, height + lift * .05f);
                pose = FrameShot(camera, yaw, shot.distance * scale, height);
                Pose start = pose;
                if (approach)
                {
                    Vector3 outward = Vector3.ProjectOnPlane(pose.position - target.Focus, target.Up).normalized;
                    Vector3 position = pose.position + outward * (3.4f * scale);
                    start = new Pose(position, Quaternion.LookRotation(target.Focus - position, target.Up));
                    if (!stage.IsRevealPathClear(position, position, cameraClearance)
                        || !stage.IsRevealViewClear(position, target.Focus, npcIndex))
                        continue;
                }

                if (!stage.IsRevealPathClear(start.position, pose.position, cameraClearance)
                    || !stage.IsRevealViewClear(pose.position, target.Focus, npcIndex))
                    continue;

                if (approach) openingPose = start;
                return true;
            }
            pose = default;
            return false;
        }

        private Pose FrameShot(Camera camera, float yaw, float distance, float height)
        {
            Vector3 direction = Quaternion.AngleAxis(yaw, target.Up) * target.Front;
            var axis = new Vector3(Mathf.Abs(direction.x), Mathf.Abs(direction.y), Mathf.Abs(direction.z));
            float clearance = Vector3.Dot(target.Body.center - target.Focus, direction)
                + Vector3.Dot(target.Body.extents, axis) + camera.nearClipPlane + .40f * stage.CinematicScale;
            float slope = Mathf.Tan(closeUpFieldOfView * .5f * Mathf.Deg2Rad);
            float apparentSize = Mathf.Max(target.Body.size.y * .86f,
                target.Body.size.x * .78f / Mathf.Max(.35f, camera.aspect));
            Vector3 position = target.Focus + direction * Mathf.Max(distance, clearance, apparentSize / (2 * slope))
                + target.Up * height;
            return new Pose(position, Quaternion.LookRotation(target.Focus - position, target.Up));
        }

        private void Update()
        {
            if (beat is Beat.Idle or Beat.AwaitingResult) return;

            try
            {
                if (!shotCamera || !shotCamera.isActiveAndEnabled || !stage)
                {
                    PrepareResultFallback();
                    return;
                }

                double duration = Mathf.Max(.05f, beat switch
                {
                    Beat.LowAngle => lowAngleMoveSeconds,
                    Beat.Left => leftHoldSeconds,
                    Beat.Right => rightHoldSeconds,
                    _ => rearHoldSeconds
                });
                double elapsed = Time.unscaledTimeAsDouble - beatStartedAt;
                if (beat == Beat.LowAngle)
                {
                    float progress = Mathf.Clamp01((float)(elapsed / duration));
                    float blend = Mathf.SmoothStep(0, 1, progress);
                    Pose goal = poses[0];
                    Vector3 position = Vector3.Lerp(openingPose.position, goal.position, blend);
                    if (!stage.IsRevealPathClear(shotCamera.transform.position, position, cameraClearance))
                    {
                        PrepareResultFallback();
                        return;
                    }
                    shotCamera.transform.SetPositionAndRotation(position,
                        Quaternion.Slerp(openingPose.rotation, goal.rotation, blend));
                    shotCamera.fieldOfView = Mathf.Lerp(originalFieldOfView, closeUpFieldOfView, blend);
                }

                if (elapsed < duration) return;
                // Base each cut on its scheduled time so frame rounding does not accumulate.
                double cutTime = beatStartedAt + duration;
                switch (beat)
                {
                    case Beat.LowAngle:
                        PlayEffect(arrivalSound);
                        CutTo(Beat.Left, 1, "라이어가…", cutTime);
                        break;
                    case Beat.Left: CutTo(Beat.Right, 2, "라이어가…", cutTime); break;
                    case Beat.Right: CutTo(Beat.Rear, 3, "라이어가…", cutTime); break;
                    case Beat.Rear: CutTo(Beat.AwaitingResult, 4, Verdict, cutTime); break;
                }
            }
            catch (Exception error)
            {
                Recover(error);
            }
        }

        private string Verdict => correct
            ? "맞아!!!"
            : "아니야!!!";

        private void CutTo(Beat next, int index, string text, double cutTime)
        {
            Pose pose = poses[index];
            if (!stage.IsRevealPathClear(pose.position, pose.position, cameraClearance)
                || !stage.IsRevealViewClear(pose.position, target.Focus, npcIndex))
            {
                PrepareResultFallback();
                return;
            }

            shotCamera.transform.SetPositionAndRotation(pose.position, pose.rotation);
            shotCamera.fieldOfView = closeUpFieldOfView;
            beat = next;
            beatStartedAt = cutTime;
            if (next == Beat.AwaitingResult)
            {
                EnterResultHold();
                return;
            }
            setSubtitle?.Invoke(text);
        }

        private void EnterResultHold()
        {
            beat = Beat.AwaitingResult;
            StopTensionMusic();
            try
            {
                PlayEffect(correct ? correctSound : incorrectSound);
            }
            catch (Exception error)
            {
                Debug.LogWarning($"[LiarGame] 결과 효과음을 재생하지 못했습니다. {error.Message}", this);
            }

            Action ready = onResultReady;
            onResultReady = null;
            setSubtitle?.Invoke(Verdict);
            ready?.Invoke();
        }

        private void Recover(Exception error)
        {
            Debug.LogWarning($"[LiarGame] 결과 연출을 진행할 수 없어 결과 확인으로 이동합니다. {error.Message}", this);
            PrepareResultFallback();
        }

        private void PrepareResultFallback()
        {
            RestoreCamera();
            EnterResultHold();
        }

        internal bool ConfirmResult()
        {
            if (beat != Beat.AwaitingResult) return false;
            ResetCinematic();
            return true;
        }

        private void OnDisable()
        {
            if (gameObject.activeInHierarchy && beat != Beat.Idle)
            {
                if (beat == Beat.AwaitingResult) RestoreCamera();
                else PrepareResultFallback();
            }
            else ResetCinematic();

            if (playingEffects) playingEffects.Stop();
        }

        private void ResetCinematic()
        {
            beat = Beat.Idle;
            setSubtitle = null;
            onResultReady = null;
            RestoreCamera();
            StopTensionMusic();
        }

        private void RestoreCamera()
        {
            if (shotCamera)
            {
                shotCamera.transform.SetPositionAndRotation(originalPose.position, originalPose.rotation);
                shotCamera.fieldOfView = originalFieldOfView;
            }
            shotCamera = null;
            if (stage) stage.SetRevealCameraControl(false);
            stage = null;
        }

        private void StopTensionMusic()
        {
            if (playingMusic) playingMusic.Stop();
            foreach (var (source, original, lowered) in duckedMusic)
            {
                if (source && Mathf.Approximately(source.volume, lowered)) source.volume = original;
            }
            duckedMusic.Clear();
        }

        private void StartTensionMusic()
        {
            if (!tensionMusic || musicVolume <= 0) return;
            if (!playingMusic) playingMusic = GetLocalSource(musicSource, "Liar cinematic music", playingEffects);
            foreach (var source in FindObjectsByType<AudioSource>())
            {
                if (source == playingMusic || source == playingEffects || !source.isPlaying
                    || !source.loop || source.spatialBlend > .1f || source.mute) continue;
                float lowered = source.volume * sharedMusicGain;
                duckedMusic.Add((source, source.volume, lowered));
                source.volume = lowered;
            }

            playingMusic.clip = tensionMusic;
            playingMusic.volume = musicVolume;
            playingMusic.loop = true;
            playingMusic.Play();
        }

        private void PlayEffect(AudioClip clip)
        {
            if (!clip || effectVolume <= 0) return;
            if (!playingEffects) playingEffects = GetLocalSource(effectSource, "Liar cinematic effects", playingMusic);
            playingEffects.PlayOneShot(clip, effectVolume);
        }

        private AudioSource GetLocalSource(AudioSource configured, string objectName, AudioSource other)
        {
            if (configured && configured != other && configured.isActiveAndEnabled
                && configured.transform.IsChildOf(transform) && !configured.isPlaying)
                return configured;

            var child = new GameObject(objectName);
            child.transform.SetParent(transform, false);
            var source = child.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0;
            return source;
        }
    }
}
