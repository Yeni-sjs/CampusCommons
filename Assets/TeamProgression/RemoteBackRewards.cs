using UnityEngine;

namespace CampusCommons.TeamProgression
{
    // One host per visible participant. Its geometry is independent of the viewer's inventory and camera.
    internal sealed class RemoteBackRewards : MonoBehaviour
    {
        LevelCosmeticVisuals main;
        CharacterCosmeticEvolution details;
        BackReward equipped;
        Transform capeAnchor;
        Vector3 standingPosition, standingScale;
        float seatBlend;
        bool seated;

        internal void Apply(int mask, bool sitting)
        {
            seated = sitting;
            var next = (BackReward)mask;
            if (next == equipped) return;
            equipped = next;
            if (!main) main = gameObject.AddComponent<LevelCosmeticVisuals>();
            if (!details) details = gameObject.AddComponent<CharacterCosmeticEvolution>();

            bool cape = (next & BackReward.Cape) != 0;
            bool final = (next & BackReward.FinalWings) != 0;
            main.ShowRemote(cape, final);
            details.ShowRemote(cape && (next & BackReward.Emblem) != 0,
                !final && (next & BackReward.SmallWings) != 0, final);
            if (!capeAnchor && main.CapeAnchor)
            {
                capeAnchor = main.CapeAnchor;
                standingPosition = capeAnchor.localPosition;
                standingScale = capeAnchor.localScale;
            }
            enabled = next != 0;
        }

        void LateUpdate()
        {
            main.AnimateEffects();
            details.AnimateCrown(Time.time);
            if (capeAnchor && (equipped & BackReward.Cape) != 0)
                CapeSeatClearance.ApplyRemotePose(capeAnchor, standingPosition, standingScale, ref seatBlend, seated);
        }
    }
}
