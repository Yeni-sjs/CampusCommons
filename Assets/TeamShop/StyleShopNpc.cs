using UnityEngine;

namespace CampusCommons.TeamShop
{
    /// <summary>
    /// Put this component on the teammate-created Style SHOP NPC (or its parent).
    /// No collider, trigger, tag or shared Player.cs edits are required.
    /// </summary>
    public sealed class StyleShopNpc : MonoBehaviour
    {
        [Header("NPC 상호작용 위치 (없으면 이 오브젝트 위치 사용)")]
        public Transform interactionPoint;

        [Range(1.3f, 5f)] public float interactionRadius = 3.2f;

        public Vector3 Position => interactionPoint ? interactionPoint.position : transform.position;
    }
}
