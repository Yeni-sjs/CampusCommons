using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using static CampusCommons.LiarGame.LiarGameTheme;

namespace CampusCommons.LiarGame
{
    /// <summary>
    /// Isolated 3D stage for six NPCs. Substitute prefab slots for real models.
    /// Runs only in Play mode; no shared scene or Player changes.
    /// </summary>
    public sealed class LiarGame3DStage : MonoBehaviour
    {
        internal const float PanelWidth = .38f;
        private const float DefaultCameraDistance = 14.5f;
        private const float RoomNpcScale = .60f;
        private const float SeatOffsetY = -.32f;
        private const float SeatHeight = .90f;
        private const float SeatThickness = .17f;

        [Header("Optional character prefabs, index 0..5")]
        [SerializeField] private GameObject[] npcPrefabs = new GameObject[6];
        [SerializeField] private float prefabYaw;
        [SerializeField] private bool roomLighting;
        [SerializeField] private TMP_FontAsset koreanFont;
        [SerializeField] private bool allowClickVoting = true;
        [SerializeField] private float npcSpacing = 2.05f;
        [SerializeField] private string[] defaultNames = { "지민", "서준", "하린", "도윤", "수아", "민재" };

        [Serializable]
        private sealed class NpcPlacement
        {
            public Vector3 position;
            public Vector3 rotation;
            [Min(.1f)] public float scale = 1f;
            [Min(1f)] public float speechHeight = 4.05f;
            [Tooltip("Relative path inside the instantiated character. Leave blank to look for a child named FaceTarget.")]
            public string faceTargetPath;
            [Tooltip("Fine adjustment of the face target, in the NPC's local space.")]
            public Vector3 faceOffset;
            [Tooltip("Rotate the close-up approach around the NPC to face the model's front.")]
            public float faceYaw;

            public NpcPlacement(float x, float z, float yaw)
            {
                position = new Vector3(x, -.12f, z);
                rotation = new Vector3(0, yaw, 0);
            }
        }

        [Header("Chair positions and NPC placement, in speaking order")]
        [SerializeField] private NpcPlacement[] npcPlacements = {
            new NpcPlacement(-6.15f, -.35f, 21f),
            new NpcPlacement(-3.85f, 2.35f, 10f),
            new NpcPlacement(-1.30f, 2.75f, 3f),
            new NpcPlacement(1.30f, 2.75f, -3f),
            new NpcPlacement(3.85f, 2.35f, -10f),
            new NpcPlacement(6.15f, -.35f, -21f)
        };

        private readonly Transform[] roots = new Transform[6];
        private readonly Transform[] chairs = new Transform[6];
        private readonly NpcPlacement[] resolvedPlacements = new NpcPlacement[6];
        private Transform selectionMarker;
        private Renderer selectionRenderer;
        private readonly List<Material> generatedMaterials = new List<Material>();
        private Camera stageCamera;
        private bool holdingRevealCamera;
        private Transform stageRoot;
        private Transform[] roomSeats;
        private bool InRoom => roomSeats != null;
        private bool setupLayout = true;
        internal TMP_FontAsset KoreanFont => koreanFont;
        internal float CinematicScale => InRoom ? RoomNpcScale : 1f;
        private Texture2D shadowTexture;
        private Material shadowMaterial;
        private float previousCameraAspect;
        private int selectedNpc = -1;
        private bool initialized;
        private static readonly Color[] Palette = {
            new Color(.36f,.75f,.95f), new Color(.94f,.67f,.42f),
            new Color(.78f,.54f,.96f), new Color(.42f,.85f,.63f),
            new Color(.97f,.57f,.70f), new Color(.95f,.84f,.46f)
        };

        internal void UseRoomSeats(Transform[] seats) => roomSeats = seats;

        public void Initialize(TMP_FontAsset font = null)
        {
            if (initialized) return;
            initialized = true;
            if (font != null) koreanFont = font;
            stageRoot = new GameObject("LiarGame 3D Stage (runtime)").transform;
            stageRoot.SetParent(transform, false);
            SetupCameraAndLights();
            if (!InRoom) CreatePreviewRoom();
            CreateChairShadowMaterial();
            for (int i = 0; i < 6; i++) CreateNpc(i);
            var marker = Part("Selected NPC marker", PrimitiveType.Cylinder, stageRoot,
                Vector3.zero, new Vector3(1.95f, .012f, 1.58f) * CinematicScale);
            Destroy(marker.GetComponent<Collider>());
            selectionMarker = marker.transform;
            selectionRenderer = Tint(marker, Gold);
            selectionMarker.gameObject.SetActive(false);
            FrameCamera();
        }

        private void SetupCameraAndLights()
        {
            var cameraObject = new GameObject("Liar Game 3D Camera", typeof(Camera), typeof(AudioListener));
            cameraObject.transform.SetParent(stageRoot, false);
            cameraObject.transform.localPosition = new Vector3(0, 4.2f, -DefaultCameraDistance);
            cameraObject.transform.LookAt(stageRoot.TransformPoint(new Vector3(0, 1.75f, 0)));
            stageCamera = cameraObject.GetComponent<Camera>();
            stageCamera.rect = new Rect(0, 0, 1, 1);
            stageCamera.fieldOfView = 55;
            stageCamera.nearClipPlane = InRoom ? .075f : .2f;
            stageCamera.farClipPlane = InRoom ? 40 : 60;
            stageCamera.clearFlags = CameraClearFlags.SolidColor;
            stageCamera.backgroundColor = Panel;
            stageCamera.depth = 20;
            var listener = cameraObject.GetComponent<AudioListener>();
            if (FindObjectsByType<AudioListener>().Length > 1)
                listener.enabled = false;

            if (InRoom) return;

            if (roomLighting)
            {
                var lightObject = new GameObject("Liar Game stage light", typeof(Light));
                lightObject.transform.SetParent(stageRoot, false);
                lightObject.transform.localPosition = new Vector3(0, 6, -8);
                lightObject.transform.LookAt(stageRoot.TransformPoint(Vector3.up));
                var light = lightObject.GetComponent<Light>();
                light.type = LightType.Spot;
                light.range = 24;
                light.spotAngle = 95;
                light.intensity = 4;
                light.color = new Color32(255, 241, 220, 255);
            }
            else if (FindAnyObjectByType<Light>() == null)
            {
                var lightObject = new GameObject("Liar Game Key Light", typeof(Light));
                lightObject.transform.SetParent(stageRoot, false);
                lightObject.transform.rotation = Quaternion.Euler(45, -35, 0);
                lightObject.GetComponent<Light>().type = LightType.Directional;
                lightObject.GetComponent<Light>().intensity = 1.4f;
            }
        }

        private void CreatePreviewRoom()
        {
            Tint(Part("Preview floor", PrimitiveType.Cube, stageRoot,
                new Vector3(0, -1.46f, -3), new Vector3(32, .20f, 32)), Panel);
            Tint(Part("Preview back wall", PrimitiveType.Cube, stageRoot,
                new Vector3(0, 4, 7), new Vector3(32, 12, .2f)), Accent);
        }

        private void FrameCamera()
        {
            if (!stageCamera || holdingRevealCamera) return;
            float aspect = stageCamera.aspect;
            if (aspect <= 0 || Mathf.Approximately(aspect, previousCameraAspect)) return;
            previousCameraAspect = aspect;

            if (InRoom)
            {
                stageCamera.fieldOfView = setupLayout ? 62 : 54;
                stageCamera.transform.localPosition = new Vector3(-.2f, 3.05f, -7.55f);
                float offset = setupLayout ? Mathf.Clamp(aspect * 1.43f, 1.25f, 3.05f) : 0;
                stageCamera.transform.LookAt(stageRoot.TransformPoint(new Vector3(-offset, 1.12f, 1.18f)));
            }
            else
            {
                float availableWidth = aspect * (setupLayout ? 1f - PanelWidth : 1f);
                float viewSlope = Mathf.Tan(stageCamera.fieldOfView * .5f * Mathf.Deg2Rad);
                float distance = Mathf.Max(DefaultCameraDistance, 7.5f / (viewSlope * availableWidth) + 1f);
                stageCamera.transform.localPosition = new Vector3(0, 4.2f, -distance);
                float offset = setupLayout ? distance * viewSlope * aspect * PanelWidth : 0;
                stageCamera.transform.LookAt(stageRoot.TransformPoint(new Vector3(-offset, 1.75f, 0)));
            }
        }

        private void CreateNpc(int index)
        {
            var root = new GameObject($"NPC {index} - {defaultNames[index]}").transform;
            root.SetParent(stageRoot, false);
            roots[index] = root;
            resolvedPlacements[index] = npcPlacements != null && index < npcPlacements.Length
                ? npcPlacements[index] : null;
            resolvedPlacements[index] ??= new NpcPlacement((index - 2.5f) * npcSpacing, 1.9f, 0);
            if (InRoom) PlaceContactShadow(root, Vector3.up * .008f, new Vector3(1.4f, 1.18f, 1));
            else CreateChair(index);
            var identity = root.gameObject.AddComponent<LiarNpcIdentity>();
            identity.Index = index;
            bool modelHasHitBox = false;

            GameObject prefab = npcPrefabs != null && index < npcPrefabs.Length ? npcPrefabs[index] : null;
            if (prefab != null)
            {
                var model = Instantiate(prefab, root);
                model.name = "Character Model";
                model.transform.localPosition = Vector3.zero;
                model.transform.localRotation = Quaternion.Euler(0, prefabYaw, 0);
                PrepareChairPose(model);
                if (InRoom) ApplyRoomTint(model);
                modelHasHitBox = FitNpcModel(model, root);
            }
            else
            {
                var body = Part("Body", PrimitiveType.Capsule, root, new Vector3(0, 1.04f, 0), new Vector3(.73f, 1.04f, .53f));
                Tint(body, Palette[index]);
                var head = Part("Head", PrimitiveType.Sphere, root, new Vector3(0, 2.28f, 0), Vector3.one * .68f);
                Tint(head, new Color(1, .82f, .69f));
                var hair = Part("Hair", PrimitiveType.Sphere, root, new Vector3(0, 2.53f, .035f), new Vector3(.72f, .30f, .70f));
                Tint(hair, new Color(.13f, .16f, .22f));
                var eyeA = Part("Eye L", PrimitiveType.Sphere, root, new Vector3(-.14f, 2.31f, -.31f), Vector3.one * .075f);
                var eyeB = Part("Eye R", PrimitiveType.Sphere, root, new Vector3(.14f, 2.31f, -.31f), Vector3.one * .075f);
                Tint(eyeA, Color.black); Tint(eyeB, Color.black);

                // The root trigger handles selection and camera clearance for this character.
                foreach (Collider part in root.GetComponentsInChildren<Collider>())
                {
                    part.enabled = false;
                    Destroy(part);
                }
            }

            if (!modelHasHitBox)
            {
                var trigger = root.gameObject.AddComponent<CapsuleCollider>();
                trigger.center = new Vector3(0, 1.40f, 0);
                trigger.height = 3.0f;
                trigger.radius = .55f;
                trigger.isTrigger = true;
            }

            ApplyPlacement(index);
        }

        private void CreateChairShadowMaterial()
        {
            const int size = 48;
            shadowTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Chair contact shadow",
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = 2f * x / (size - 1) - 1f;
                    float v = 2f * y / (size - 1) - 1f;
                    float fade = Mathf.Clamp01(1f - u * u - v * v);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(fade * fade * 215));
                }
            }
            shadowTexture.SetPixels32(pixels);
            shadowTexture.Apply(false, true);
            shadowMaterial = new Material(Shader.Find("Sprites/Default"))
            {
                mainTexture = shadowTexture,
                color = new Color32(58, 38, 26, 150)
            };
            generatedMaterials.Add(shadowMaterial);
        }

        private void CreateChair(int index)
        {
            var chair = new GameObject("Discussion chair " + (index + 1)).transform;
            chair.SetParent(stageRoot, false);
            chairs[index] = chair;
            var wood = new Color32(113, 79, 55, 255);
            var seatWood = new Color32(153, 112, 78, 255);
            float legHeight = SeatHeight - SeatThickness;
            Tint(Part("Chair seat", PrimitiveType.Cube, chair,
                new Vector3(0, SeatHeight - SeatThickness * .5f, 0),
                new Vector3(1.64f, SeatThickness, 1.28f)), seatWood);
            Tint(Part("Chair back", PrimitiveType.Cube, chair,
                new Vector3(0, SeatHeight + .56f, .54f), new Vector3(1.48f, .51f, .15f)), seatWood);
            foreach (int side in new[] { -1, 1 })
            {
                Tint(Part("Chair front leg", PrimitiveType.Cube, chair,
                    new Vector3(side * .65f, legHeight * .5f, -.48f), new Vector3(.17f, legHeight, .17f)), wood);
                float backHeight = SeatHeight + .77f;
                Tint(Part("Chair back post", PrimitiveType.Cube, chair,
                    new Vector3(side * .65f, backHeight * .5f, .53f), new Vector3(.17f, backHeight, .17f)), wood);
            }
            PlaceContactShadow(chair, new Vector3(0, .005f, 0), new Vector3(2.40f, 1.96f, 1));
        }

        private void PlaceContactShadow(Transform parent, Vector3 position, Vector3 size)
        {
            var shadow = Part("Chair contact shadow", PrimitiveType.Quad, parent, position, size);
            shadow.transform.localRotation = Quaternion.Euler(90, 0, 0);
            shadow.GetComponent<Renderer>().sharedMaterial = shadowMaterial;
            Destroy(shadow.GetComponent<Collider>());
        }

        private void ApplyPlacement(int index)
        {
            NpcPlacement placement = resolvedPlacements[index];
            Transform npc = roots[index];
            npc.localScale = Vector3.one * Mathf.Max(.1f, placement.scale) * CinematicScale;
            if (InRoom)
            {
                Transform seat = roomSeats[index];
                if (!seat) return;
                Vector3 back = Vector3.ProjectOnPlane(-seat.forward, Vector3.up);
                npc.SetPositionAndRotation(seat.position, Quaternion.LookRotation(back));
            }
            else
            {
                Vector3 seatPosition = placement.position + Vector3.up * SeatOffsetY;
                npc.localPosition = seatPosition;
                npc.localRotation = Quaternion.Euler(placement.rotation);
                chairs[index].localPosition = seatPosition - Vector3.up * SeatHeight;
                chairs[index].localRotation = Quaternion.Euler(0, placement.rotation.y, 0);
            }
        }

        private static void ApplyRoomTint(GameObject model)
        {
            int colorProperty = Shader.PropertyToID("_Color");
            var properties = new MaterialPropertyBlock();
            foreach (var renderer in model.GetComponentsInChildren<Renderer>())
            {
                if (renderer is not (MeshRenderer or SkinnedMeshRenderer)) continue;
                Material[] materials = renderer.sharedMaterials;
                for (int index = 0; index < materials.Length; index++)
                {
                    Material material = materials[index];
                    if (!material || !material.HasProperty(colorProperty)) continue;
                    Color color = material.GetColor(colorProperty);
                    renderer.GetPropertyBlock(properties, index);
                    properties.SetColor(colorProperty, new Color(color.r * .83f, color.g * .77f, color.b * .71f, color.a));
                    renderer.SetPropertyBlock(properties, index);
                }
            }
        }

        private static void PrepareChairPose(GameObject model)
        {
            var animator = model.GetComponentInChildren<Animator>();
            if (!animator || animator.runtimeAnimatorController == null) return;
            animator.applyRootMotion = false;

            foreach (string state in new[] { "sit", "Sit", "Sitting", "Sit Idle", "idle", "Idle", "flower_idle" })
            {
                for (int layer = 0; layer < animator.layerCount; layer++)
                {
                    int hash = Animator.StringToHash(animator.GetLayerName(layer) + "." + state);
                    if (!animator.HasState(layer, hash)) continue;
                    animator.Play(hash, layer, 0);
                    animator.Update(0);
                    return;
                }
            }
            animator.Update(0);
        }

        private bool FitNpcModel(GameObject model, Transform root)
        {
            Bounds? combined = null;
            var pose = new Mesh();
            foreach (var renderer in model.GetComponentsInChildren<Renderer>())
            {
                if (!renderer.enabled) continue;
                if (renderer is SkinnedMeshRenderer skin)
                {
                    skin.BakeMesh(pose);
                    Vector3[] vertices = pose.vertices;
                    if (vertices.Length == 0) continue;
                    var bounds = combined ?? new Bounds(skin.transform.TransformPoint(vertices[0]), Vector3.zero);
                    foreach (Vector3 vertex in vertices)
                        bounds.Encapsulate(skin.transform.TransformPoint(vertex));
                    combined = bounds;
                }
                else if (renderer is MeshRenderer)
                {
                    Bounds bounds = combined ?? renderer.bounds;
                    bounds.Encapsulate(renderer.bounds);
                    combined = bounds;
                }
            }
            Destroy(pose);
            if (!combined.HasValue) return false;

            Bounds modelBounds = combined.Value;
            Vector3 size = modelBounds.size;
            if (size.x <= Mathf.Epsilon || size.y <= Mathf.Epsilon) return false;

            float scale = Mathf.Min(npcSpacing * .78f / size.x, 2.65f / size.y);
            Vector3 groundCenter = new Vector3(modelBounds.center.x, modelBounds.min.y, modelBounds.center.z);
            model.transform.localScale *= scale;
            model.transform.position -= (groundCenter - root.position) * scale;

            size *= scale;
            var hitBox = root.gameObject.AddComponent<BoxCollider>();
            hitBox.center = new Vector3(0, size.y * .5f, 0);
            hitBox.size = size + Vector3.one * .12f;
            hitBox.isTrigger = true;
            return true;
        }

        private static GameObject Part(string name, PrimitiveType type, Transform parent, Vector3 pos, Vector3 scale)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            return go;
        }

        private Renderer Tint(GameObject go, Color color)
        {
            var renderer = go.GetComponent<Renderer>();
            if (renderer != null)
            {
                var material = new Material(Shader.Find("Sprites/Default")) { color = color };
                renderer.sharedMaterial = material;
                generatedMaterials.Add(material);
            }
            return renderer;
        }

        private void OnDestroy()
        {
            foreach (var material in generatedMaterials)
                Destroy(material);
            if (shadowTexture) Destroy(shadowTexture);
        }

        public void SetSetupLayout(bool setup)
        {
            if (!stageCamera) return;
            if (setupLayout != setup) previousCameraAspect = 0;
            setupLayout = setup;
            FrameCamera();
        }

        internal readonly struct RevealTarget
        {
            internal readonly Vector3 Focus;
            internal readonly Vector3 Front;
            internal readonly Vector3 Up;
            internal readonly Bounds Body;

            internal RevealTarget(Vector3 focus, Vector3 front, Vector3 up, Bounds body)
            {
                Focus = focus;
                Front = front;
                Up = up;
                Body = body;
            }
        }

        internal bool TryGetRevealTarget(int index, out Camera camera, out RevealTarget target)
        {
            camera = stageCamera;
            target = default;
            if (!camera || !camera.isActiveAndEnabled || index < 0 || index >= roots.Length || !roots[index])
                return false;

            Transform npc = roots[index];
            Transform model = npc.Find("Character Model") ?? npc;
            NpcPlacement placement = resolvedPlacements[index];
            Bounds? combined = null;
            foreach (var renderer in model.GetComponentsInChildren<Renderer>())
            {
                if (!renderer.enabled || renderer.bounds.size.y < .025f) continue;
                Bounds bounds = combined ?? renderer.bounds;
                bounds.Encapsulate(renderer.bounds);
                combined = bounds;
            }
            if (!combined.HasValue) return false;
            Bounds body = combined.Value;

            Transform face = null;
            if (!string.IsNullOrWhiteSpace(placement.faceTargetPath))
                face = model.Find(placement.faceTargetPath.Trim());
            if (!face)
            {
                foreach (Transform child in model.GetComponentsInChildren<Transform>(true))
                {
                    if (child.name != "FaceTarget") continue;
                    face = child;
                    break;
                }
            }
            Vector3 focus = face ? face.position : new Vector3(body.center.x,
                Mathf.Lerp(body.min.y, body.max.y, InRoom ? .86f : .64f), body.center.z);
            focus += npc.TransformVector(placement.faceOffset);

            Vector3 up = stageRoot.up;
            Vector3 front = Vector3.ProjectOnPlane(-npc.forward, up).normalized;
            if (front.sqrMagnitude < .01f) front = -stageRoot.forward;
            front = Quaternion.AngleAxis(placement.faceYaw, up) * front;
            target = new RevealTarget(focus, front, up, body);
            return true;
        }

        internal void SetRevealCameraControl(bool enabled) => holdingRevealCamera = enabled;

        internal bool IsRevealPathClear(Vector3 from, Vector3 to, float radius)
        {
            Vector3 delta = to - from;
            float distance = delta.magnitude;
            var ray = new Ray(from, distance > .001f ? delta / distance : Vector3.forward);
            foreach (Transform npc in roots)
            {
                if (!npc || !npc.TryGetComponent<Collider>(out var collider)) continue;
                Bounds safetyBounds = collider.bounds;
                safetyBounds.Expand(radius * 2);
                if (safetyBounds.Contains(to) || (distance > .001f
                    && safetyBounds.IntersectRay(ray, out float hit) && hit <= distance))
                    return false;
            }

            return !Physics.CheckSphere(to, radius, ~0, QueryTriggerInteraction.Ignore)
                && (distance <= .001f || !Physics.SphereCast(ray, radius, distance, ~0, QueryTriggerInteraction.Ignore));
        }

        internal bool IsRevealViewClear(Vector3 position, Vector3 focus, int targetIndex)
        {
            Vector3 delta = focus - position;
            float length = delta.magnitude;
            var ray = new Ray(position, delta.normalized);
            for (int index = 0; index < roots.Length; index++)
            {
                if (index == targetIndex || !roots[index]
                    || !roots[index].TryGetComponent<Collider>(out var collider)) continue;
                if (collider.bounds.IntersectRay(ray, out float distance) && distance < length)
                    return false;
            }
            if (!InRoom) return !Physics.Linecast(position, focus, ~0, QueryTriggerInteraction.Ignore);

            // The existing chair's box surrounds the seat and can overlap its occupant's face.
            Transform chair = roomSeats[targetIndex] ? roomSeats[targetIndex].parent : null;
            foreach (var hit in Physics.RaycastAll(ray, length, ~0, QueryTriggerInteraction.Ignore))
            {
                if (!chair || !hit.collider.transform.IsChildOf(chair)) return false;
            }
            return true;
        }

        internal Vector2 GetSpeechAnchor(int speaker)
        {
            if (!stageCamera || speaker < 0 || speaker >= roots.Length || !roots[speaker])
                return new Vector2(.5f, .65f);

            Vector3 position = roots[speaker].position + Vector3.up * (resolvedPlacements[speaker].speechHeight * CinematicScale);
            Vector3 viewport = stageCamera.WorldToViewportPoint(position);
            return viewport.z > 0 ? new Vector2(viewport.x, viewport.y) : new Vector2(.5f, .65f);
        }

        public void MarkNpc(int index, bool revealed = false)
        {
            selectedNpc = index;
            selectionMarker.gameObject.SetActive(index >= 0);
            if (index < 0) return;
            selectionRenderer.sharedMaterial.color = revealed ? Gold : Selected;
            PositionSelectionMarker();
        }

        private void PositionSelectionMarker()
        {
            Transform anchor = InRoom ? roots[selectedNpc] : chairs[selectedNpc];
            selectionMarker.localPosition = anchor.localPosition + Vector3.up * .02f;
        }

        public bool TryPickNpc(Vector2 pointer, out int index)
        {
            index = -1;
            if (!allowClickVoting || !stageCamera.pixelRect.Contains(pointer)) return false;
            Ray ray = stageCamera.ScreenPointToRay(pointer);
            float closest = float.PositiveInfinity;
            foreach (var hit in Physics.RaycastAll(ray, stageCamera.farClipPlane, ~0, QueryTriggerInteraction.Collide))
            {
                var npc = hit.collider.GetComponentInParent<LiarNpcIdentity>();
                if (!npc || npc.transform.parent != stageRoot || hit.distance >= closest) continue;
                closest = hit.distance;
                index = npc.Index;
            }
            return index >= 0;
        }

        private void Update()
        {
            if (!initialized) return;
            for (int index = 0; index < roots.Length; index++)
                ApplyPlacement(index);
            FrameCamera();
            if (selectedNpc >= 0) PositionSelectionMarker();
        }
    }

    // Runtime-only identifier added to the collider's NPC root.
    public sealed class LiarNpcIdentity : MonoBehaviour
    {
        public int Index;
    }
}
