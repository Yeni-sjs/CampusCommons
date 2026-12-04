#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using CampusCommons.TeamShop;

/// <summary>
/// One-click runtime-only NPC binder for teammates' shared scenes.
/// AddComponent happens in Play Mode and is discarded when Play ends.
/// For permanent setup the scene owner should attach StyleShopNpc in the prefab/scene.
/// </summary>
public static class StyleShopNpcTestBinder
{
    [MenuItem("CampusCommons/Shop/TEST - Bind Selected NPC (Play Only)")]
    private static void BindSelected()
    {
        GameObject target = Selection.activeGameObject;
        if (!EditorApplication.isPlaying || target == null || !target.scene.IsValid())
        {
            EditorUtility.DisplayDialog("Style SHOP", "Unity Play 중 Hierarchy에서 실제 상점 NPC를 선택하세요.", "OK");
            return;
        }
        if (!target.TryGetComponent<StyleShopNpc>(out _))
            target.AddComponent<StyleShopNpc>();
        Debug.Log("[Style SHOP] Runtime test binder attached to " + target.name +
            ". Changes vanish when Play stops. Stand next to the NPC and press F.");
        EditorGUIUtility.PingObject(target);
    }
}
#endif
