using CampusCommons.GrandLibrary;
using UnityEngine;

namespace CampusCommons.TeamProgression
{
    /// <summary>
    /// Seat-only visual clearance for the Lv.10 cape (also used with Lv.11 glow).
    /// Does not change Player.cs, Sunbox assets, inventory, or saved equipment.
    /// Works with the dynamically generated cape in LevelCosmeticVisuals.
    /// </summary>
    [DefaultExecutionOrder(20000)]
    public sealed class CapeSeatClearance : MonoBehaviour
    {
        private const string CapeAnchorPath =
            "CC Level Cosmetics/Lv10 - Royal cape/Cape shoulder anchor";

        [Header("착석 시 망토 보정 (실행 중 Inspector에서 조절 가능)")]
        [Tooltip("망토가 의자 등받이 뒤로 빠지는 거리 (미터)")]
        [Range(0f, 0.65f)] public float seatedBackward = 0.16f;

        [Tooltip("망토를 위로 살짝 올리는 거리 (미터)")]
        [Range(-0.10f, 0.3f)] public float seatedLift = -0.1f;

        [Tooltip("착석 중 망토 길이 비율. 작을수록 의자와 덜 겹칩니다")]
        [Range(0.35f, 1f)] public float seatedLength = 0.62f;

        [Tooltip("망토 아랫단을 의자 뒤쪽으로 향하게 하는 회전값 (도)")]
        [Range(-15f, 45f)] public float seatedTilt = 10f;

        [Tooltip("착석/기립 자세 전환 속도")]
        [Range(2f, 30f)] public float blendSpeed = 12f;

        private static CapeSeatClearance instance;
        private Player player;
        private Transform model;
        private Transform capeAnchor;
        private Vector3 standingPosition;
        private Vector3 standingScale;
        private Seat[] seats;
        private float seatedBlend;
        private float retryAt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic() => instance = null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (instance != null) return;
            var host = new GameObject("CC cape seat clearance");
            DontDestroyOnLoad(host);
            instance = host.AddComponent<CapeSeatClearance>();
        }

        private void LateUpdate()
        {
            // The cape is built dynamically after the player logs in.
            // Keep this script independent of the Sunbox scripting define.
            if (!player || !model || !capeAnchor)
            {
                if (Time.unscaledTime < retryAt) return;
                retryAt = Time.unscaledTime + 0.35f;
                FindCape();
                if (!capeAnchor) return;
            }

            // New login, scene replacement, or player replacement:
            // stop controlling the old cape before binding a new avatar.
            if (!player.isActiveAndEnabled || !model || !capeAnchor ||
                model != player.transform.Find("Student character"))
            {
                RestoreStandingShape();
                ClearBinding();
                return;
            }

            // Seat.occupant is set by Player.TrySit/Stand. No shared code edits.
            bool sitting = false;
            if (seats != null)
            {
                foreach (var seat in seats)
                {
                    if (seat && seat.occupant == player)
                    {
                        sitting = true;
                        break;
                    }
                }
            }

            ApplyPose(capeAnchor, standingPosition, standingScale, ref seatedBlend, sitting);
        }

        internal static void ApplyRemotePose(Transform anchor, Vector3 position, Vector3 scale, ref float blend, bool sitting)
        {
            if (instance) instance.ApplyPose(anchor, position, scale, ref blend, sitting);
        }

        private void ApplyPose(Transform anchor, Vector3 position, Vector3 scale, ref float blend, bool sitting)
        {
            float step = Mathf.Max(0.001f, blendSpeed) * Time.unscaledDeltaTime;
            blend = Mathf.MoveTowards(blend, sitting ? 1f : 0f, step);

            Vector3 targetPosition = position +
                new Vector3(0f, seatedLift, -seatedBackward) * blend;
            anchor.localPosition = targetPosition;
            anchor.localScale = new Vector3(
                scale.x,
                scale.y * Mathf.Lerp(1f, seatedLength, blend),
                scale.z);

            // Runs after LevelCosmeticVisuals.LateUpdate (execution order -28000).
            // Preserve the original 2-degree idle cape sway when standing.
            float sway = Mathf.Sin(Time.time * 1.8f) * 2f;
            anchor.localRotation = Quaternion.Euler(
                sway + seatedTilt * blend, 0f, 0f);
        }

        private void FindCape()
        {
            var currentPlayer = FindAnyObjectByType<Player>();
            if (!currentPlayer || !currentPlayer.isActiveAndEnabled) return;
            var currentModel = currentPlayer.transform.Find("Student character");
            if (!currentModel) return;
            var anchor = currentModel.Find(CapeAnchorPath);
            if (!anchor) return;

            if (capeAnchor && capeAnchor != anchor) RestoreStandingShape();
            player = currentPlayer;
            model = currentModel;
            capeAnchor = anchor;
            standingPosition = anchor.localPosition;
            standingScale = anchor.localScale;
            seatedBlend = 0f;
            seats = FindObjectsByType<Seat>(FindObjectsSortMode.None);
        }

        private void RestoreStandingShape()
        {
            if (!capeAnchor) return;
            capeAnchor.localPosition = standingPosition;
            capeAnchor.localScale = standingScale;
            capeAnchor.localRotation = Quaternion.identity;
        }

        private void ClearBinding()
        {
            capeAnchor = null;
            model = null;
            player = null;
            seats = null;
            seatedBlend = 0f;
            retryAt = 0f;
        }

        private void OnDestroy()
        {
            RestoreStandingShape();
            if (instance == this) instance = null;
        }
    }
}
